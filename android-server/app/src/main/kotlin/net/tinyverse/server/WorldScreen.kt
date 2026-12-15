package net.tinyverse.server

import android.view.View
import android.widget.LinearLayout

/** One world: Start/Stop, who is online, the addresses to share, and the buttons to its other screens. */
class WorldScreen(act: MainActivity, private val world: String) : Screen(act) {
    override val title = world
    private val stateText = act.label("", 18f)
    private val peopleText = act.label("", 16f)
    private val startButton = act.button("Start") { onStartStop() }
    private val addresses = act.column()

    override fun build(): View {
        val root = act.column()
        root.addView(stateText)
        root.addView(peopleText)
        root.addView(startButton)
        root.addView(addresses)
        root.addView(act.label("Manage", 16f, bold = true).apply { setPadding(0, act.dp(20), 0, 0) })
        root.addView(act.rowOf(
            act.button("People") { act.push(PeopleScreen(act, world)) },
            act.button("Password") { act.push(PasswordScreen(act, world)) },
        ))
        root.addView(act.rowOf(
            act.button("Log") { act.push(LogScreen(act)) },
            act.button("Export") { act.exportWorld(world) },
        ))
        return root
    }

    override fun onShow() {
        super.onShow()
        render(ServerService.state)
    }

    override fun onState(s: ServerState) = render(s)

    private fun mine(s: ServerState) = s.world == world

    private fun onStartStop() {
        val s = ServerService.state
        when {
            s.phase == ServerState.Phase.RUNNING && mine(s) -> ServerService.stop(act)
            s.phase == ServerState.Phase.STOPPED -> act.startWorld(world)
        }
    }

    private fun render(s: ServerState) {
        val other = s.phase != ServerState.Phase.STOPPED && !mine(s)
        stateText.text = when {
            other -> "${s.world} is running. Stop it before starting $world."
            else -> when (s.phase) {
                ServerState.Phase.STOPPED -> if (mine(s) && s.error != null) "Stopped: ${s.error}" else "Stopped"
                ServerState.Phase.STARTING -> "Starting…"
                ServerState.Phase.RUNNING -> "$world is running"
                ServerState.Phase.STOPPING -> "Stopping and saving…"
            }
        }
        val running = s.phase == ServerState.Phase.RUNNING && mine(s)
        peopleText.text = if (running) "People online: ${s.usersOnline}" else ""
        startButton.text = if (running) "Stop" else "Start"
        startButton.isEnabled = running || (s.phase == ServerState.Phase.STOPPED)

        addresses.removeAllViews()
        if (!running) return
        addresses.addView(heading("On this phone"))
        s.addresses.filter { it.kind == "loopback" }.forEach { local(it.url) }
        addresses.addView(heading("On the network"))
        val network = s.addresses.filter { it.kind != "loopback" }
        if (network.isEmpty()) addresses.addView(act.label("Waiting for Wi-Fi or hotspot", 14f))
        network.forEach { remote(it.url, labelOf(it.url, s.labels)) }
    }

    private fun heading(s: String) = act.label(s, 16f, bold = true).apply { setPadding(0, act.dp(20), 0, act.dp(4)) }

    private fun local(url: String) {
        addresses.addView(act.label(url, 14f).apply { setTextIsSelectable(true) })
        addresses.addView(act.rowOf(
            act.button("Copy") { act.copyToClipboard(url); act.toast("Copied") },
            act.button("Open Tinyverse") { openTinyverse(url) },
        ))
    }

    /** "Wi-Fi" or "Hotspot" for a `wss://host:port/...` url, if the service knows the interface. */
    private fun labelOf(url: String, labels: Map<String, String>): String? =
        labels[url.substringAfter("://").substringBefore('/').substringBeforeLast(':')]

    private fun remote(url: String, label: String?) {
        if (label != null) addresses.addView(act.label(label, 14f, bold = true))
        addresses.addView(act.label(url, 13f).apply { setTextIsSelectable(true) })
        addresses.addView(act.button("Copy") { act.copyToClipboard(url); act.toast("Copied") })
        addresses.addView(act.qrView(url).apply {
            (layoutParams as LinearLayout.LayoutParams).topMargin = act.dp(4)
        })
    }

    private fun openTinyverse(url: String) {
        act.copyToClipboard(url)
        val intent = act.packageManager.getLaunchIntentForPackage(TINYVERSE_PACKAGE)
        if (intent == null) {
            act.message("Tinyverse is not installed", "The Tinyverse app ($TINYVERSE_PACKAGE) is not on this phone. The address is copied: paste it into Tinyverse once it is installed.")
        } else {
            act.toast("Address copied: paste it in Tinyverse")
            act.startActivity(intent)
        }
    }

    private companion object {
        const val TINYVERSE_PACKAGE = "net.tinyverse.app"
    }
}
