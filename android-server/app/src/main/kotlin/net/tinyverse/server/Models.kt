package net.tinyverse.server

import org.json.JSONArray
import org.json.JSONObject

/** One entry of `NativeServer.listWorlds()`. */
data class WorldEntry(val name: String, val template: String?, val hasPassword: Boolean)

/** One entry of `NativeServer.templates()`. */
data class TemplateEntry(val name: String, val title: String, val description: String)

/** What the template picker shows for a template: its title, else its name. */
fun TemplateEntry.pickerLabel(): String = title.ifBlank { name }

/** One entry of `NativeServer.users()`. `id` is what setRole, kick, ban and unban take. */
data class UserEntry(
    val id: String,
    val name: String,
    val role: String,
    val banned: Boolean,
    val banReason: String?,
    val online: Boolean,
)

/** What `NativeServer.logLines(since)` returns: the lines and the `since` to ask for next. */
data class LogBatch(val lines: List<String>, val next: Long)

private fun JSONObject.optNullableString(key: String): String? = if (isNull(key)) null else optString(key)

private fun <T> JSONArray.mapObjects(f: (JSONObject) -> T): List<T> = (0 until length()).map { f(getJSONObject(it)) }

fun parseWorlds(json: String): List<WorldEntry> = JSONArray(json).mapObjects {
    WorldEntry(it.getString("name"), it.optNullableString("template"), it.optBoolean("has_password", false))
}

fun parseTemplates(json: String): List<TemplateEntry> = JSONArray(json).mapObjects {
    TemplateEntry(it.getString("name"), it.optString("title", it.getString("name")), it.optString("description", ""))
}

fun parseUsers(json: String): List<UserEntry> = JSONArray(json).mapObjects {
    UserEntry(
        id = it.getString("id"),
        name = it.optString("name", ""),
        role = it.optString("role", "visitor"),
        banned = it.optBoolean("banned", false),
        banReason = it.optNullableString("ban_reason"),
        online = it.optBoolean("online", false),
    )
}

fun parseLogLines(json: String): LogBatch {
    val o = JSONObject(json)
    val a = o.optJSONArray("lines") ?: JSONArray()
    return LogBatch(a.mapObjects { it.getString("line") }, o.optLong("next", 0))
}

/** The log kept in memory for the Log screen: the newest `max` lines. */
class LogBuffer(private val max: Int = 500) {
    private val lines = ArrayDeque<String>()
    var next: Long = 0
        private set

    fun add(batch: LogBatch) {
        batch.lines.forEach { lines.addLast(it) }
        while (lines.size > max) lines.removeFirst()
        next = batch.next
    }

    fun text(): String = lines.joinToString("\n")
    val size: Int get() = lines.size
}

/** The port setting: 1024 to 65535, default 7878. */
object PortSetting {
    const val DEFAULT = 7878
    const val MIN = 1024
    const val MAX = 65535

    /** The port in `text`, or null if it is not a whole number in range. */
    fun parse(text: String): Int? {
        val t = text.trim()
        if (t.isEmpty() || t.length > 5 || !t.all { it in '0'..'9' }) return null
        return t.toInt().takeIf { it in MIN..MAX }
    }
}
