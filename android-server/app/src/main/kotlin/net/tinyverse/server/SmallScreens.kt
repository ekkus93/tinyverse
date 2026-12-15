package net.tinyverse.server

import android.app.AlertDialog
import android.os.Handler
import android.os.Looper
import android.view.View
import android.widget.ScrollView
import android.widget.TextView

/** The users of the running world: set role, kick, ban, unban. */
class PeopleScreen(act: MainActivity, private val world: String) : Screen(act) {
    override val title = "People · $world"
    private val list = act.column()
    private val note = act.label("", 14f)

    override fun build(): View {
        val root = act.column()
        root.addView(act.label("To become owner from this phone's Tinyverse app, join once, then make that user owner here.", 14f))
        root.addView(act.button("Refresh") { refresh() })
        root.addView(note)
        root.addView(list)
        return root
    }

    override fun onShow() {
        super.onShow()
        refresh()
    }

    override fun onState(s: ServerState) {
        if (s.phase != ServerState.Phase.RUNNING) refresh()
    }

    private fun refresh() {
        val s = ServerService.state
        if (s.phase != ServerState.Phase.RUNNING || s.world != world) {
            list.removeAllViews()
            note.text = "Start $world to see and manage its people."
            return
        }
        io({ parseUsers(NativeServer.users()) }) { r ->
            r.onFailure { note.text = it.userMessage() }
            r.onSuccess { render(it) }
        }
    }

    private fun render(users: List<UserEntry>) {
        note.text = if (users.isEmpty()) "Nobody has joined yet." else ""
        list.removeAllViews()
        for (u in users) {
            val state = listOfNotNull(
                u.role,
                if (u.online) "online" else "offline",
                if (u.banned) "banned" + (u.banReason?.takeIf { it.isNotBlank() }?.let { ": $it" } ?: "") else null,
            ).joinToString(" · ")
            val row = act.column().apply {
                setPadding(0, act.dp(10), 0, act.dp(10))
                addView(act.label(u.name.ifEmpty { u.id }, 17f, bold = true))
                addView(act.label(state, 13f))
                setOnClickListener { actions(u) }
            }
            list.addView(row)
        }
    }

    private fun actions(u: UserEntry) {
        val items = ArrayList<Pair<String, () -> Unit>>()
        for (role in listOf("visitor", "builder", "owner")) {
            if (role != u.role) items.add("Make $role" to { call { NativeServer.setRole(u.id, role) } })
        }
        if (u.online) items.add("Kick" to { call { NativeServer.kick(u.id) } })
        if (u.banned) items.add("Unban" to { call { NativeServer.unban(u.id) } }) else items.add("Ban…" to { askBan(u) })
        AlertDialog.Builder(act).setTitle(u.name.ifEmpty { u.id })
            .setItems(items.map { it.first }.toTypedArray()) { _, i -> items[i].second() }
            .setNegativeButton("Cancel", null).show()
    }

    private fun askBan(u: UserEntry) {
        val reason = act.input("Reason (optional)")
        AlertDialog.Builder(act).setTitle("Ban ${u.name.ifEmpty { u.id }}?").setView(reason)
            .setPositiveButton("Ban") { _, _ ->
                val text = reason.text.toString().trim().ifEmpty { null }
                call { NativeServer.ban(u.id, text) }
            }.setNegativeButton("Cancel", null).show()
    }

    /** An admin action; the library's refusal (for example the last owner) is shown, then the list refreshes. */
    private fun call(action: () -> Unit) {
        io(action) { r ->
            r.onFailure { act.message("Not done", it.userMessage()) }
            refresh()
        }
    }
}

/** Set or clear the join password. */
class PasswordScreen(act: MainActivity, private val world: String) : Screen(act) {
    override val title = "Password · $world"

    override fun build(): View {
        val root = act.column()
        val pw = act.input("New join password", password = true)
        root.addView(act.label("People need this password to join. A change applies at the next start of the world.", 14f))
        root.addView(pw)
        root.addView(act.button("Set password") {
            val text = pw.text.toString()
            if (text.isEmpty()) { pw.error = "Type a password, or use Clear"; return@button }
            change(text, "Password set. It applies at the next start.")
            pw.setText("")
        })
        root.addView(act.button("Clear password") { change(null, "Password cleared. It applies at the next start.") })
        return root
    }

    private fun change(password: String?, done: String) {
        io({ NativeServer.setPassword(world, password) }) { r ->
            r.onFailure { act.message("Cannot change the password", it.userMessage()) }
            r.onSuccess { act.toast(done) }
        }
    }
}

/** Recent log lines, polled every 2 seconds while the screen is shown. */
class LogScreen(act: MainActivity) : Screen(act) {
    override val title = "Log"
    override val ownsScroll = true
    private val buffer = LogBuffer(500)
    private lateinit var text: TextView
    private lateinit var scroll: ScrollView
    private val handler = Handler(Looper.getMainLooper())
    private val tick = object : Runnable {
        override fun run() {
            poll()
            handler.postDelayed(this, 2000)
        }
    }

    override fun build(): View {
        text = act.label("", 12f).apply {
            typeface = android.graphics.Typeface.MONOSPACE
            setTextIsSelectable(true)
        }
        scroll = ScrollView(act).apply { addView(text) }
        return scroll
    }

    override fun onShow() {
        super.onShow()
        handler.post(tick)
    }

    override fun onHide() {
        handler.removeCallbacks(tick)
        super.onHide()
    }

    private fun poll() {
        val since = buffer.next
        io({ parseLogLines(NativeServer.logLines(since)) }) { r ->
            r.onSuccess { batch ->
                if (batch.lines.isEmpty() && batch.next == buffer.next) return@onSuccess
                val atEnd = scroll.getChildAt(0).bottom - (scroll.height + scroll.scrollY) < act.dp(48)
                buffer.add(batch)
                text.text = buffer.text()
                if (atEnd) scroll.post { scroll.fullScroll(View.FOCUS_DOWN) }
            }
        }
    }
}

/** The theme, and the port (used at the next start). */
class SettingsScreen(act: MainActivity) : Screen(act) {
    override val title = "Settings"

    override fun build(): View {
        val root = act.column()
        root.addView(android.widget.Switch(act).apply {
            text = "Light theme"
            textSize = 16f
            isChecked = act.prefs.lightTheme
            setOnCheckedChangeListener { _, on ->
                if (on != act.prefs.lightTheme) { act.prefs.lightTheme = on; act.recreate() }
            }
        })
        root.addView(act.label("The app is dark unless this is on.", 14f))
        val port = act.input("Port", number = true).apply { setText(act.prefs.port.toString()) }
        root.addView(act.label("Port (${PortSetting.MIN} to ${PortSetting.MAX}, default ${PortSetting.DEFAULT}). It is used the next time a world starts.", 14f))
        root.addView(port)
        root.addView(act.button("Save") {
            val p = PortSetting.parse(port.text.toString())
            if (p == null) {
                port.error = "A whole number from ${PortSetting.MIN} to ${PortSetting.MAX}"
            } else {
                act.prefs.port = p
                act.toast("Saved. It applies at the next start.")
            }
        })
        return root
    }
}
