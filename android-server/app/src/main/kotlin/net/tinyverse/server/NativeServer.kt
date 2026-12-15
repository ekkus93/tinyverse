package net.tinyverse.server

/**
 * The Rust server library (`libtv_server_android.so`). The package, the class name and the static method
 * names are fixed by the JNI symbols in `server/crates/tv-server-android/src/jni.rs`. A failure is thrown as
 * IllegalStateException. Calls block: never call them on the main thread.
 */
object NativeServer {
    init {
        System.loadLibrary("tv_server_android")
    }

    @JvmStatic external fun init(worldsDir: String)
    @JvmStatic external fun templates(): String
    @JvmStatic external fun createWorld(name: String, template: String, passwordOrNull: String?): String
    @JvmStatic external fun deleteWorld(name: String)
    @JvmStatic external fun listWorlds(): String
    @JvmStatic external fun setPassword(world: String, passwordOrNull: String?)
    @JvmStatic external fun start(world: String, port: Int)
    @JvmStatic external fun stop()
    @JvmStatic external fun setListeners(addressesJson: String)
    @JvmStatic external fun status(): String
    @JvmStatic external fun users(): String
    @JvmStatic external fun setRole(user: String, role: String)
    @JvmStatic external fun kick(user: String)
    @JvmStatic external fun ban(user: String, reason: String?)
    @JvmStatic external fun unban(user: String)
    @JvmStatic external fun logLines(since: Long): String
}
