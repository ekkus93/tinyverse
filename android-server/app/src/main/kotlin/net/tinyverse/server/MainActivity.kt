package net.tinyverse.server

import android.Manifest
import android.app.Activity
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.view.Gravity
import android.view.View
import android.widget.Button
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast

/** The one screen: Start/Stop, the state, people online and the addresses to share. Plain views. */
class MainActivity : Activity() {
    private lateinit var stateText: TextView
    private lateinit var peopleText: TextView
    private lateinit var addresses: LinearLayout
    private lateinit var button: Button

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val pad = (16 * resources.displayMetrics.density).toInt()
        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(pad, pad * 2, pad, pad)
        }
        root.addView(text("Tinyverse Server", 24f))
        stateText = text("", 18f).also { root.addView(it) }
        peopleText = text("", 16f).also { root.addView(it) }
        button = Button(this).apply {
            setOnClickListener { onButton() }
            root.addView(this)
        }
        addresses = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        root.addView(addresses)
        setContentView(ScrollView(this).apply { addView(root) })
    }

    override fun onStart() {
        super.onStart()
        ServerService.listener = { render(it) }
        render(ServerService.state)
    }

    override fun onStop() {
        ServerService.listener = null
        super.onStop()
    }

    private fun onButton() {
        when (ServerService.state.phase) {
            ServerState.Phase.STOPPED -> {
                if (Build.VERSION.SDK_INT >= 33 &&
                    checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                ) {
                    requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), REQUEST_NOTIFICATIONS)
                } else {
                    ServerService.start(this)
                }
            }
            ServerState.Phase.RUNNING -> ServerService.stop(this)
            else -> {}
        }
    }

    override fun onRequestPermissionsResult(code: Int, permissions: Array<out String>, results: IntArray) {
        // The world runs either way; without the permission the notification is just hidden.
        if (code == REQUEST_NOTIFICATIONS) {
            if (results.firstOrNull() != PackageManager.PERMISSION_GRANTED) {
                Toast.makeText(this, "Notifications are off: the world still runs, but its Stop button is hidden.", Toast.LENGTH_LONG).show()
            }
            ServerService.start(this)
        }
    }

    private fun render(s: ServerState) {
        stateText.text = when (s.phase) {
            ServerState.Phase.STOPPED -> if (s.error != null) "Stopped: ${s.error}" else "Stopped"
            ServerState.Phase.STARTING -> "Starting…"
            ServerState.Phase.RUNNING -> "${s.world} is running"
            ServerState.Phase.STOPPING -> "Stopping and saving…"
        }
        peopleText.text = if (s.phase == ServerState.Phase.RUNNING) "People online: ${s.usersOnline}" else ""
        button.text = if (s.phase == ServerState.Phase.RUNNING) "Stop" else "Start"
        button.isEnabled = s.phase == ServerState.Phase.STOPPED || s.phase == ServerState.Phase.RUNNING

        addresses.removeAllViews()
        if (s.phase != ServerState.Phase.RUNNING) return
        val local = s.addresses.filter { it.kind == "loopback" }
        val network = s.addresses.filter { it.kind != "loopback" }
        addresses.addView(text("On this phone", 16f).apply { setPadding(0, 24, 0, 0) })
        local.forEach { addAddress(it.url) }
        addresses.addView(text("On the network", 16f).apply { setPadding(0, 24, 0, 0) })
        if (network.isEmpty()) addresses.addView(text("No Wi-Fi address (connect to Wi-Fi, then Stop and Start)", 14f))
        network.forEach { addAddress(it.url) }
    }

    private fun addAddress(url: String) {
        addresses.addView(text(url, 14f).apply { setTextIsSelectable(true) })
        addresses.addView(Button(this).apply {
            text = "Copy"
            setOnClickListener {
                getSystemService(ClipboardManager::class.java)
                    .setPrimaryClip(ClipData.newPlainText("Tinyverse address", url))
                Toast.makeText(context, "Copied", Toast.LENGTH_SHORT).show()
            }
        })
    }

    private fun text(s: String, size: Float) = TextView(this).apply {
        text = s
        textSize = size
        gravity = Gravity.START
        visibility = View.VISIBLE
    }

    private companion object {
        const val REQUEST_NOTIFICATIONS = 1
    }
}
