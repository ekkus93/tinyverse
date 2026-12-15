package net.tinyverse.server

import android.content.Context

/** SharedPreferences: the port and whether the battery explanation was shown. */
class AppPrefs(context: Context) {
    private val p = context.getSharedPreferences("tinyverse-server", Context.MODE_PRIVATE)

    var port: Int
        get() = p.getInt("port", PortSetting.DEFAULT).takeIf { it in PortSetting.MIN..PortSetting.MAX } ?: PortSetting.DEFAULT
        set(v) = p.edit().putInt("port", v).apply()

    var batteryShown: Boolean
        get() = p.getBoolean("battery_shown", false)
        set(v) = p.edit().putBoolean("battery_shown", v).apply()
}
