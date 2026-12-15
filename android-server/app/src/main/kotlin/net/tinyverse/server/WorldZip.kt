package net.tinyverse.server

import java.io.File
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.util.zip.ZipEntry
import java.util.zip.ZipInputStream
import java.util.zip.ZipOutputStream

/**
 * World export and import as `.zip` (SPEC_ANDROID_SERVER section 6). No Android types, so it is unit tested.
 *
 * Format: ONE folder named after the world holds the world directory's files, as `zip -r town.zip town` run
 * in a Linux `worlds/` directory makes:
 *
 *     town/world.toml  town/world.db  town/cert.pem  town/key.pem  town/owner.token  town/template.txt ...
 *
 * - Export writes that layout, every regular file of the directory (any extra files too). `world.db-wal` and
 *   `world.db-shm` are left out when empty or absent (after a stop they normally are) and included otherwise.
 *   Unzipping the file gives a directory that `tinyverse-server run` accepts.
 * - Import accepts that layout, or the same files at the top level of the zip (then the name comes from the
 *   zip's file name). It needs `world.toml` and `world.db`.
 * - Safeguards: entries are extracted into a staging directory (never straight into `worlds/`); an entry with
 *   an absolute path, a `..` segment, a backslash or a drive colon is refused; a link entry cannot become a link
 *   because every entry is written as a plain file (a Linux symlink entry only yields a small file holding the
 *   link text); the real decompressed bytes are counted against [MAX_BYTES] and the entries against
 *   [MAX_FILES]; and the final path of every file is checked to lie inside the staging directory. On any
 *   failure the staging directory is removed and nothing is added to `worlds/`.
 */
object WorldZip {
    const val MAX_BYTES = 1L shl 30
    const val MAX_FILES = 1000
    const val MAX_NAME_CHARS = 64

    class ImportException(message: String) : IOException(message)

    /** The files an export holds, relative to the world directory, sorted. */
    fun exportFiles(worldDir: File): List<String> {
        val out = ArrayList<String>()
        fun walk(dir: File, prefix: String) {
            for (f in dir.listFiles().orEmpty().sortedBy { it.name }) {
                val rel = prefix + f.name
                if (f.isDirectory) {
                    walk(f, "$rel/")
                } else if (f.isFile) {
                    val journal = f.name.endsWith("-wal") || f.name.endsWith("-shm")
                    if (journal && f.length() == 0L) continue
                    out.add(rel)
                }
            }
        }
        walk(worldDir, "")
        return out
    }

    /** Writes the world directory as a zip with one folder named `worldDir.name`. Returns the file count. */
    fun export(worldDir: File, out: OutputStream): Int {
        val files = exportFiles(worldDir)
        val zip = ZipOutputStream(out)
        for (rel in files) {
            zip.putNextEntry(ZipEntry("${worldDir.name}/$rel"))
            File(worldDir, rel).inputStream().use { it.copyTo(zip) }
            zip.closeEntry()
        }
        zip.finish()
        return files.size
    }

    /**
     * Imports a zip as a new world under `worldsDir`. `fallbackName` (the zip's file name) names the world when
     * the zip has no folder. Returns the world's name, made unique among `worldsDir`'s entries.
     */
    fun import(
        input: InputStream,
        worldsDir: File,
        stagingParent: File,
        fallbackName: String,
        maxBytes: Long = MAX_BYTES,
        maxFiles: Int = MAX_FILES,
    ): String {
        stagingParent.mkdirs()
        val staging = File(stagingParent, "import-${System.nanoTime()}")
        if (!staging.mkdirs()) throw ImportException("cannot create a staging directory")
        try {
            extract(input, staging, maxBytes, maxFiles)
            val (root, folderName) = findRoot(staging)
            for (required in listOf("world.toml", "world.db")) {
                if (!File(root, required).isFile) throw ImportException("This zip is not a world: $required is missing.")
            }
            worldsDir.mkdirs()
            val name = uniqueName(cleanName(folderName ?: fallbackName), worldsDir.list().orEmpty().toSet())
            val target = File(worldsDir, name)
            if (!root.renameTo(target)) throw ImportException("cannot move the world into place")
            return name
        } finally {
            staging.deleteRecursively()
        }
    }

    private fun extract(input: InputStream, staging: File, maxBytes: Long, maxFiles: Int) {
        val base = staging.canonicalFile
        val zip = ZipInputStream(input)
        var files = 0
        var total = 0L
        val buf = ByteArray(64 * 1024)
        while (true) {
            val entry = zip.nextEntry ?: break
            checkEntryName(entry.name)
            val rel = entry.name.trimEnd('/')
            val dest = File(base, rel).canonicalFile
            if (dest != base && !dest.path.startsWith(base.path + File.separator)) {
                throw ImportException("Unsafe path in the zip: ${entry.name}")
            }
            if (entry.isDirectory) {
                if (!dest.isDirectory && !dest.mkdirs()) throw ImportException("cannot create ${entry.name}")
                continue
            }
            if (++files > maxFiles) throw ImportException("The zip has too many files (more than $maxFiles).")
            dest.parentFile?.let { if (!it.isDirectory && !it.mkdirs()) throw ImportException("cannot create ${entry.name}") }
            if (dest.exists()) throw ImportException("The zip names ${entry.name} twice.")
            dest.outputStream().use { o ->
                while (true) {
                    val n = zip.read(buf)
                    if (n < 0) break
                    total += n
                    if (total > maxBytes) throw ImportException("The zip is too big (over ${maxBytes shr 20} MiB unpacked).")
                    o.write(buf, 0, n)
                }
            }
        }
        if (files == 0) throw ImportException("The zip is empty.")
    }

    internal fun checkEntryName(name: String) {
        val bad = name.isEmpty() || name.startsWith("/") || name.contains('\\') || name.contains(':') ||
            name.contains('\u0000') || name.split('/').any { it == ".." }
        if (bad) throw ImportException("Unsafe path in the zip: $name")
    }

    /** The directory holding `world.toml`: the staging directory itself, or its single sub-folder. */
    private fun findRoot(staging: File): Pair<File, String?> {
        if (File(staging, "world.toml").isFile) return staging to null
        val dirs = staging.listFiles().orEmpty().filter { it.isDirectory && it.name != "__MACOSX" }
        val only = dirs.singleOrNull { File(it, "world.toml").isFile }
            ?: throw ImportException("This zip is not a world: world.toml is missing.")
        return only to only.name
    }

    /** A name the library accepts (its rules: no `/ \ : * ? " < > |`, no leading dot or space, 64 characters). */
    fun cleanName(raw: String): String {
        var s = raw.removeSuffix(".zip").removeSuffix(".ZIP")
            .map { if (it.isISOControl() || it in "/\\:*?\"<>|") '_' else it }.joinToString("")
            .trim().trimStart('.').trim()
        if (s.length > MAX_NAME_CHARS) s = s.take(MAX_NAME_CHARS).trim()
        return s.ifEmpty { "Imported world" }
    }

    /** `name`, or `name 2`, `name 3`... the first not in `taken`. */
    fun uniqueName(name: String, taken: Set<String>): String {
        if (name !in taken) return name
        var i = 2
        while (true) {
            val suffix = " $i"
            val candidate = name.take(MAX_NAME_CHARS - suffix.length).trim() + suffix
            if (candidate !in taken) return candidate
            i++
        }
    }

    private val internetLine = Regex("""(?m)^(\s*internet\s*=\s*)true\b""")

    /** True if `world.toml` has `internet = true` (a world that will not start on the phone). */
    fun hasInternetMode(toml: String): Boolean = internetLine.containsMatchIn(toml)

    /** `world.toml` with `internet = true` changed to `false`. */
    fun disableInternetMode(toml: String): String = internetLine.replace(toml) { it.groupValues[1] + "false" }
}
