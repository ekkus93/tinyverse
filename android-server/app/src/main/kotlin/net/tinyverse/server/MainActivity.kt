package net.tinyverse.server

import com.google.android.material.dialog.MaterialAlertDialogBuilder
import android.Manifest
import android.app.Activity
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.OpenableColumns
import android.provider.Settings
import android.view.View
import android.view.ViewGroup
import android.widget.LinearLayout
import android.widget.ScrollView
import android.window.OnBackInvokedDispatcher
import java.io.File

/**
 * The only activity. It keeps a stack of [Screen]s (Worlds, World, People, Password, Log, Settings) and shows
 * the top one under a small title bar with Back. File pickers, the notification permission and the battery
 * explanation are handled here.
 */
class MainActivity : Activity() {
    lateinit var prefs: AppPrefs
        private set
    private val stack = ArrayList<Screen>()
    private lateinit var body: LinearLayout
    private lateinit var titleView: android.widget.TextView
    private lateinit var backButton: com.google.android.material.button.MaterialButton
    private var pendingExport: String? = null
    private var pendingStart: String? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        prefs = AppPrefs(this)
        setTheme(if (prefs.lightTheme) R.style.AppTheme_Light else R.style.AppTheme)
        super.onCreate(savedInstanceState)
        val pad = dp(20)
        val top = dp(Space.S)
        val root = column(Space.M).apply {
            setPadding(pad, top, pad, 0)
            @Suppress("DEPRECATION")
            setOnApplyWindowInsetsListener { v, insets ->
                v.setPadding(pad + insets.systemWindowInsetLeft, top + insets.systemWindowInsetTop,
                    pad + insets.systemWindowInsetRight, insets.systemWindowInsetBottom)
                insets
            }
        }
        backButton = button("‹") { goBack() }.apply {
            contentDescription = "Back"
            textSize = 28f
            includeFontPadding = false
            setPadding(0, 0, 0, dp(4))
            layoutParams = LinearLayout.LayoutParams(dp(48), dp(48))
        }
        titleView = label("", 24f, bold = true)
        root.addView(rowOf(backButton, titleView).apply { minimumHeight = dp(56) })
        body = column().apply { layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f) }
        root.addView(body)
        setContentView(root)
        // Targeting Android 16 the legacy back key is no longer delivered; register for the new callback.
        if (Build.VERSION.SDK_INT >= 33) {
            onBackInvokedDispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT) { goBack() }
        }
        push(WorldsScreen(this))
    }

    @Deprecated("Used below Android 13")
    override fun onBackPressed() {
        if (Build.VERSION.SDK_INT < 33) goBack() else super.onBackPressed()
    }

    private fun goBack() {
        if (stack.size > 1) pop() else finish()
    }

    override fun onStart() {
        super.onStart()
        ServerService.listener = { s -> stack.lastOrNull()?.onState(s) }
        stack.lastOrNull()?.let { show(it) }
    }

    override fun onStop() {
        ServerService.listener = null
        stack.lastOrNull()?.onHide()
        super.onStop()
    }

    fun push(screen: Screen) {
        stack.lastOrNull()?.onHide()
        stack.add(screen)
        show(screen)
    }

    private fun pop() {
        screenViews.remove(stack.removeAt(stack.size - 1).also { it.onHide() })
        show(stack.last())
    }

    private fun show(screen: Screen) {
        titleView.text = screen.title
        backButton.visibility = if (stack.size > 1) View.VISIBLE else View.GONE
        body.removeAllViews()
        val view = screenViews.getOrPut(screen) { screen.build() }
        (view.parent as? ViewGroup)?.removeView(view)
        if (screen.ownsScroll) {
            body.addView(view, ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
        } else {
            val sv = ScrollView(this).apply {
                clipToPadding = false
                isVerticalScrollBarEnabled = false
                setPadding(0, 0, 0, dp(Space.L))
                addView(view)
            }
            body.addView(sv, ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
        }
        screen.onShow()
    }

    private val screenViews = HashMap<Screen, View>()

    // ---- starting a world: battery explanation (once), notification permission, then the service

    fun startWorld(world: String) {
        if (!prefs.batteryShown) {
            MaterialAlertDialogBuilder(this)
                .setTitle("Keep the world running")
                .setMessage(
                    "Samsung and other phones may stop the world when the screen is off, to save battery. " +
                        "To prevent that, let Tinyverse Server run without battery restrictions (on Samsung, add it to " +
                        "\"Never sleeping apps\").\n\nThis is explained once. If you open the setting, tap Start again when you are back.",
                )
                .setPositiveButton("Open the setting") { _, _ ->
                    prefs.batteryShown = true
                    try {
                        startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
                    } catch (e: Exception) {
                        message("Cannot open the setting", "Open Settings, Apps, Tinyverse Server, Battery yourself.")
                    }
                }
                .setNegativeButton("Start anyway") { _, _ ->
                    prefs.batteryShown = true
                    launchService(world)
                }
                .setCancelable(false)
                .show()
            return
        }
        launchService(world)
    }

    private fun launchService(world: String) {
        if (Build.VERSION.SDK_INT >= 33 &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            pendingStart = world
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), REQUEST_NOTIFICATIONS)
        } else {
            ServerService.start(this, world, prefs.port)
        }
    }

    override fun onRequestPermissionsResult(code: Int, permissions: Array<out String>, results: IntArray) {
        // The world runs either way; without the permission the notification is just hidden.
        if (code == REQUEST_NOTIFICATIONS) {
            if (results.firstOrNull() != PackageManager.PERMISSION_GRANTED) {
                toast("Notifications are off: the world still runs, but its Stop button is hidden.")
            }
            pendingStart?.let { ServerService.start(this, it, prefs.port) }
            pendingStart = null
        }
    }

    // ---- export and import

    fun exportWorld(name: String) {
        val s = ServerService.state
        if (s.world == name && s.phase != ServerState.Phase.STOPPED) {
            message("Stop the world to export it", "The world's file is only complete once the world is stopped and saved.")
            return
        }
        pendingExport = name
        startActivityForResult(
            Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                .setType("application/zip").putExtra(Intent.EXTRA_TITLE, "$name.zip"),
            REQUEST_EXPORT,
        )
    }

    fun pickZipToImport() {
        startActivityForResult(
            Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*")
                .putExtra(Intent.EXTRA_MIME_TYPES, arrayOf("application/zip", "application/x-zip-compressed", "application/octet-stream")),
            REQUEST_IMPORT,
        )
    }

    @Deprecated("Framework result API")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        val uri = data?.data
        if (resultCode != RESULT_OK || uri == null) return
        when (requestCode) {
            REQUEST_EXPORT -> doExport(pendingExport ?: return, uri)
            REQUEST_IMPORT -> doImport(uri)
        }
    }

    private fun doExport(name: String, uri: Uri) {
        Bg.run({
            val s = ServerService.state
            if (s.world == name && s.phase != ServerState.Phase.STOPPED) throw IllegalStateException("Stop the world to export it")
            val dir = File(Bg.ensureInit(this), name)
            val out = contentResolver.openOutputStream(uri) ?: throw IllegalStateException("cannot write to the chosen place")
            out.use { WorldZip.export(dir, it) }
        }) { r ->
            r.onSuccess { toast("Exported $name ($it files)") }
            r.onFailure { message("Export failed", it.userMessage()) }
        }
    }

    private fun doImport(uri: Uri) {
        Bg.run({
            val worlds = Bg.ensureInit(this)
            val input = contentResolver.openInputStream(uri) ?: throw IllegalStateException("cannot read the chosen file")
            val name = input.use { WorldZip.import(it, worlds, File(filesDir, "import-tmp"), displayName(uri)) }
            val toml = File(File(worlds, name), "world.toml").readText()
            name to WorldZip.hasInternetMode(toml)
        }) { r ->
            r.onFailure { message("Import failed", it.userMessage()) }
            r.onSuccess { (name, internet) ->
                (stack.firstOrNull() as? WorldsScreen)?.refresh()
                if (internet) offerOfflineMode(name) else toast("Imported as $name")
            }
        }
    }

    /** A Linux world in internet mode will not start on the phone (it is never in internet mode): offer to turn it off. */
    private fun offerOfflineMode(name: String) {
        MaterialAlertDialogBuilder(this).setTitle("Imported as $name")
            .setMessage("This world has internet mode on, which a phone never uses, so it would not start. Turn internet mode off for this copy? (Exporting it back to Linux then carries internet = false.)")
            .setPositiveButton("Turn it off") { _, _ ->
                Bg.run({
                    val f = File(File(Bg.ensureInit(this), name), "world.toml")
                    f.writeText(WorldZip.disableInternetMode(f.readText()))
                }) { r -> r.onFailure { message("Cannot edit world.toml", it.userMessage()) } }
            }
            .setNegativeButton("Leave it", null).show()
    }

    private fun displayName(uri: Uri): String {
        contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
            if (c.moveToFirst()) c.getString(0)?.let { return it }
        }
        return uri.lastPathSegment ?: "Imported world"
    }

    private companion object {
        const val REQUEST_NOTIFICATIONS = 1
        const val REQUEST_EXPORT = 2
        const val REQUEST_IMPORT = 3
    }
}
