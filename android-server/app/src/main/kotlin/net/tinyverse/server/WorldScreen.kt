package net.tinyverse.server

import android.view.View
import android.widget.LinearLayout

/** One world: Start/Stop, who is online, the addresses to share, and the buttons to its other screens. */
class WorldScreen(act: MainActivity, private val world: String) : Screen(act) {
    override val title = world
    private val stateText = act.label("", 18f, bold = true).apply {
        layoutParams = LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f)
    }
    private val dotSlot = act.dot(false)
    private val peopleText = act.caption("", 15f)
    private val startButton = act.button("Start", Kind.PRIMARY) { onStartStop() }
    private val addresses = act.column(Space.M)

    override fun build(): View {
        val root = act.column(Space.M)
        root.addView(act.card(act.rowOf(dotSlot, stateText), peopleText, startButton))
        root.addView(addresses)
        root.addView(act.card(
            act.label("Manage", 16f, bold = true),
            act.evenRow(
                act.button("People") { act.push(PeopleScreen(act, world)) },
                act.button("Password") { act.push(PasswordScreen(act, world)) },
            ),
            act.evenRow(
                act.button("Log") { act.push(LogScreen(act)) },
                act.button("Export") { act.exportWorld(world) },
            ),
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
        peopleText.visibility = if (running) View.VISIBLE else View.GONE
        dotSlot.background = act.dot(running).background
        addresses.visibility = if (running) View.VISIBLE else View.GONE
        startButton.text = if (running) "Stop" else "Start"
        startButton.look(if (running) Kind.DANGER else Kind.PRIMARY)
        startButton.isEnabled = running || (s.phase == ServerState.Phase.STOPPED)

        addresses.removeAllViews()
        if (!running) return
        s.addresses.filter { it.kind == "loopback" }.forEach { addresses.addView(local(it.url)) }
        val network = s.addresses.filter { it.kind != "loopback" }
        if (network.isEmpty()) addresses.addView(act.card(
            act.label("On the network", 16f, bold = true),
            act.caption("Waiting for Wi-Fi or hotspot"),
            gapDp = Space.XS,
        ))
        network.forEach { addresses.addView(remote(it.url, labelOf(it.url, s.labels))) }
    }

    private fun address(url: String) = act.caption(url, 13f).apply {
        typeface = android.graphics.Typeface.MONOSPACE
        setTextIsSelectable(true)
    }

    private fun local(url: String) = act.card(
        act.label("On this phone", 16f, bold = true),
        address(url),
        act.button("Open Tinyverse", Kind.PRIMARY) { openTinyverse(url) },
        act.button("Copy address") { act.copyToClipboard(url); act.toast("Copied") },
    )

    /** "Wi-Fi" or "Hotspot" for a `wss://host:port/...` url, if the service knows the interface. */
    private fun labelOf(url: String, labels: Map<String, String>): String? =
        labels[url.substringAfter("://").substringBefore('/').substringBeforeLast(':')]

    private fun remote(url: String, label: String?) = act.card(
        act.label(if (label != null) "On the network · $label" else "On the network", 16f, bold = true),
        act.qrView(url),
        address(url),
        act.button("Copy address") { act.copyToClipboard(url); act.toast("Copied") },
    )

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
