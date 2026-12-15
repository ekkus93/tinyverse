package net.tinyverse.server

import android.content.SharedPreferences
import java.lang.reflect.Proxy
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AppPrefsTest {
    /** A map-backed SharedPreferences, so no Android runtime is needed. */
    private fun fake(store: MutableMap<String, Any>): SharedPreferences {
        val loader = SharedPreferences::class.java.classLoader
        val editor = Proxy.newProxyInstance(loader, arrayOf(SharedPreferences.Editor::class.java)) { self, m, a ->
            when (m.name) {
                "putBoolean", "putInt" -> { store[a[0] as String] = a[1]!!; self }
                "apply", "commit" -> if (m.returnType == Boolean::class.javaPrimitiveType) true else null
                else -> self
            }
        }
        return Proxy.newProxyInstance(loader, arrayOf(SharedPreferences::class.java)) { _, m, a ->
            when (m.name) {
                "getBoolean", "getInt" -> store[a[0] as String] ?: a[1]
                "edit" -> editor
                else -> null
            }
        } as SharedPreferences
    }

    @Test
    fun themeIsDarkByDefault() {
        assertFalse(AppPrefs(fake(HashMap())).lightTheme)
    }

    @Test
    fun lightThemePersists() {
        val store = HashMap<String, Any>()
        AppPrefs(fake(store)).lightTheme = true
        assertTrue(AppPrefs(fake(store)).lightTheme)
        AppPrefs(fake(store)).lightTheme = false
        assertFalse(AppPrefs(fake(store)).lightTheme)
    }

    @Test
    fun portKeepsItsDefaultAndValue() {
        val store = HashMap<String, Any>()
        assertEquals(PortSetting.DEFAULT, AppPrefs(fake(store)).port)
        AppPrefs(fake(store)).port = 9000
        assertEquals(9000, AppPrefs(fake(store)).port)
    }
}
