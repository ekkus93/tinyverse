package net.tinyverse.server

import android.content.Context
import android.content.SharedPreferences

/** SharedPreferences: the port, the theme and whether the battery explanation was shown. */
class AppPrefs(private val p: SharedPreferences) {
    constructor(context: Context) : this(context.getSharedPreferences("tinyverse-server", Context.MODE_PRIVATE))

    var port: Int
        get() = p.getInt("port", PortSetting.DEFAULT).takeIf { it in PortSetting.MIN..PortSetting.MAX } ?: PortSetting.DEFAULT
        set(v) = p.edit().putInt("port", v).apply()

    var batteryShown: Boolean
        get() = p.getBoolean("battery_shown", false)
        set(v) = p.edit().putBoolean("battery_shown", v).apply()

    /** The Light theme switch. Off by default: the app is dark. */
    var lightTheme: Boolean
        get() = p.getBoolean("light_theme", false)
        set(v) = p.edit().putBoolean("light_theme", v).apply()
}
