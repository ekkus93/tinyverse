package net.tinyverse.server

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.nio.file.Files
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test

class WorldZipTest {
    private lateinit var tmp: File
    private lateinit var worlds: File
    private lateinit var staging: File

    @Before
    fun setUp() {
        tmp = Files.createTempDirectory("wz").toFile()
        worlds = File(tmp, "worlds").also { it.mkdirs() }
        staging = File(tmp, "staging")
    }

    @After
    fun tearDown() {
        tmp.deleteRecursively()
    }

    private fun zip(vararg entries: Pair<String, String>): ByteArray {
        val bo = ByteArrayOutputStream()
        ZipOutputStream(bo).use { z ->
            for ((n, c) in entries) {
                z.putNextEntry(ZipEntry(n))
                z.write(c.toByteArray())
                z.closeEntry()
            }
        }
        return bo.toByteArray()
    }

    private fun import(bytes: ByteArray, fallback: String = "fallback.zip") =
        WorldZip.import(ByteArrayInputStream(bytes), worlds, staging, fallback)

    private fun assertRefused(bytes: ByteArray, part: String) {
        try {
            import(bytes)
            fail("expected a refusal containing '$part'")
        } catch (e: WorldZip.ImportException) {
            assertTrue(e.message, e.message!!.contains(part))
        }
        assertEquals("no world was added", emptyList<String>(), worlds.list()!!.toList())
        assertFalse("staging is removed", staging.listFiles().orEmpty().isNotEmpty())
    }

    private fun worldFiles() = arrayOf("world.toml" to "name = \"x\"\n", "world.db" to "db", "cert.pem" to "c")

    @Test
    fun importsAFolderLayoutAndNamesItAfterTheFolder() {
        val name = import(zip(*worldFiles().map { "town/${it.first}" to it.second }.toTypedArray()))
        assertEquals("town", name)
        assertEquals("db", File(worlds, "town/world.db").readText())
        assertTrue(File(worlds, "town/cert.pem").isFile)
    }

    @Test
    fun importsATopLevelLayoutAndNamesItAfterTheFile() {
        val name = import(zip(*worldFiles()), "My Town.zip")
        assertEquals("My Town", name)
        assertTrue(File(worlds, "My Town/world.toml").isFile)
    }

    @Test
    fun aCollidingNameGetsANumber() {
        val z = zip(*worldFiles().map { "town/${it.first}" to it.second }.toTypedArray())
        assertEquals("town", import(z))
        assertEquals("town 2", import(z))
        assertEquals("town 3", import(z))
        assertEquals(setOf("town", "town 2", "town 3"), worlds.list()!!.toSet())
    }

    @Test
    fun refusesZipSlip() {
        assertRefused(zip("../evil.txt" to "x", *worldFiles()), "Unsafe path")
        assertRefused(zip("town/../../evil.txt" to "x", *worldFiles()), "Unsafe path")
        assertRefused(zip("/etc/evil" to "x", *worldFiles()), "Unsafe path")
        assertRefused(zip("a\\..\\b" to "x", *worldFiles()), "Unsafe path")
        assertFalse(File(tmp, "evil.txt").exists())
    }

    @Test
    fun refusesAZipWithoutAWorld() {
        assertRefused(zip("town/world.toml" to "x"), "world.db is missing")
        assertRefused(zip("town/world.db" to "x"), "world.toml is missing")
        assertRefused(zip("readme.txt" to "x"), "world.toml is missing")
        assertRefused(zip(), "empty")
    }

    @Test
    fun refusesTwoFoldersWithWorlds() {
        assertRefused(zip("a/world.toml" to "x", "a/world.db" to "x", "b/world.toml" to "x", "b/world.db" to "x"), "world.toml is missing")
    }

    @Test
    fun refusesTooManyFiles() {
        val z = zip(*worldFiles().map { "town/${it.first}" to it.second }.toTypedArray(), "town/a" to "", "town/b" to "")
        try {
            WorldZip.import(ByteArrayInputStream(z), worlds, staging, "x", maxFiles = 4)
            fail("expected a refusal")
        } catch (e: WorldZip.ImportException) {
            assertTrue(e.message, e.message!!.contains("too many files"))
        }
        assertEquals(emptyList<String>(), worlds.list()!!.toList())
        assertEquals(0, staging.listFiles().orEmpty().size)
    }

    @Test
    fun refusesTooMuchData() {
        // The real decompressed size is counted, not the header's: 3 KiB of zeros zips to a few bytes.
        val z = zip("town/world.toml" to "x", "town/world.db" to "\u0000".repeat(3 * 1024))
        try {
            WorldZip.import(ByteArrayInputStream(z), worlds, staging, "x", maxBytes = 2048)
            fail("expected a refusal")
        } catch (e: WorldZip.ImportException) {
            assertTrue(e.message, e.message!!.contains("too big"))
        }
        assertEquals(emptyList<String>(), worlds.list()!!.toList())
        assertEquals(0, staging.listFiles().orEmpty().size)
        assertEquals(1L shl 30, WorldZip.MAX_BYTES)
    }

    @Test
    fun cleansNames() {
        assertEquals("a_b", WorldZip.cleanName("a/b"))
        assertEquals("hidden", WorldZip.cleanName(".hidden"))
        assertEquals("Imported world", WorldZip.cleanName("..."))
        assertEquals("town", WorldZip.cleanName(" town.zip"))
        assertEquals(64, WorldZip.cleanName("x".repeat(100)).length)
        assertEquals(64, WorldZip.uniqueName("x".repeat(64), setOf("x".repeat(64))).length)
    }

    @Test
    fun internetModeLine() {
        assertTrue(WorldZip.hasInternetMode("name = \"a\"\ninternet = true\n"))
        assertFalse(WorldZip.hasInternetMode("name = \"a\"\ninternet = false\n"))
        assertFalse(WorldZip.hasInternetMode("# internet = true\n"))
        assertEquals("name = \"a\"\ninternet = false\nx = 1\n", WorldZip.disableInternetMode("name = \"a\"\ninternet = true\nx = 1\n"))
    }

    private fun makeWorld(name: String): File {
        val d = File(worlds, name).also { it.mkdirs() }
        for ((n, c) in worldFiles()) File(d, n).writeText(c)
        File(d, "key.pem").writeText("k")
        File(d, "owner.token").writeText("t")
        File(d, "template.txt").writeText("town\n")
        return d
    }

    @Test
    fun exportListsEveryFileAndSkipsEmptyJournals() {
        val d = makeWorld("town")
        File(d, "world.db-wal").writeText("")
        File(d, "world.db-shm").writeText("")
        File(d, "extra.txt").writeText("e")
        assertEquals(
            listOf("cert.pem", "extra.txt", "key.pem", "owner.token", "template.txt", "world.db", "world.toml"),
            WorldZip.exportFiles(d),
        )
        File(d, "world.db-wal").writeText("data")
        assertTrue("world.db-wal" in WorldZip.exportFiles(d))
        assertFalse("world.db-shm" in WorldZip.exportFiles(d))
    }

    @Test
    fun exportThenImportRoundTrips() {
        val d = makeWorld("town")
        val bo = ByteArrayOutputStream()
        assertEquals(6, WorldZip.export(d, bo))
        val names = java.util.zip.ZipInputStream(ByteArrayInputStream(bo.toByteArray())).let { z ->
            generateSequence { z.nextEntry }.map { it.name }.toList()
        }
        assertTrue(names.all { it.startsWith("town/") })
        assertEquals("town 2", import(bo.toByteArray()))
        assertEquals("k", File(worlds, "town 2/key.pem").readText())
    }

    /**
     * Linux round trip, run when the environment points at files made by the Linux server:
     * TV_LINUX_ZIP is `zip -r` of a world made by `tinyverse-server init`; the test imports it and writes the
     * export to TV_EXPORT_OUT, which the caller unzips and runs `tinyverse-server run` on.
     */
    @Test
    fun linuxWorldRoundTrip() {
        val linuxZip = System.getenv("TV_LINUX_ZIP")
        val out = System.getenv("TV_EXPORT_OUT")
        assumeTrue(linuxZip != null && out != null)
        val name = File(linuxZip!!).inputStream().use { WorldZip.import(it, worlds, staging, "linux.zip") }
        File(out!!).outputStream().use { WorldZip.export(File(worlds, name), it) }
    }
}
