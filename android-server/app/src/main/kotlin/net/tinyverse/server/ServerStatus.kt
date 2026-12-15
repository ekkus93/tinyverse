package net.tinyverse.server

import org.json.JSONArray
import org.json.JSONObject

/** One address to share: `loopback` (this phone, plain ws) or `network` (wss, pinned by fingerprint). */
data class ShareAddress(val kind: String, val url: String)

/** What `NativeServer.status()` returns. */
data class ServerStatus(
    val running: Boolean,
    val world: String?,
    val port: Int?,
    val usersOnline: Int,
    val addresses: List<ShareAddress>,
) {
    companion object {
        fun parse(json: String): ServerStatus {
            val o = JSONObject(json)
            val list = o.optJSONArray("addresses") ?: JSONArray()
            return ServerStatus(
                running = o.optBoolean("running", false),
                world = if (o.isNull("world")) null else o.optString("world"),
                port = if (o.isNull("port")) null else o.optInt("port"),
                usersOnline = o.optInt("users_online", 0),
                addresses = (0 until list.length()).map {
                    val a = list.getJSONObject(it)
                    ShareAddress(a.getString("kind"), a.getString("url"))
                },
            )
        }
    }
}

/** The world names in `NativeServer.listWorlds()`. */
fun parseWorldNames(json: String): List<String> {
    val a = JSONArray(json)
    return (0 until a.length()).map { a.getJSONObject(it).getString("name") }
}
