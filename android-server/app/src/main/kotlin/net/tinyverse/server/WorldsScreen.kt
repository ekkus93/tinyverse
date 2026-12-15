package net.tinyverse.server

import android.app.AlertDialog
import android.view.View
import android.widget.ArrayAdapter
import android.widget.LinearLayout
import android.widget.Spinner
import android.widget.TextView

/** The list of worlds: tap one to open it; New, Import, Delete. */
class WorldsScreen(act: MainActivity) : Screen(act) {
    override val title = "Tinyverse Server"
    private val list = act.column()
    private var worlds: List<WorldEntry> = emptyList()

    override fun build(): View {
        val root = act.column()
        root.addView(act.rowOf(
            act.button("New world") { newWorld() },
            act.button("Import") { act.pickZipToImport() },
            act.button("Settings") { act.push(SettingsScreen(act)) },
        ))
        root.addView(list)
        return root
    }

    override fun onShow() {
        super.onShow()
        refresh()
    }

    override fun onState(s: ServerState) = render()

    fun refresh() {
        io({ Bg.ensureInit(act); parseWorlds(NativeServer.listWorlds()) }) { r ->
            r.onSuccess { worlds = it; render() }.onFailure { act.message("Cannot list the worlds", it.userMessage()) }
        }
    }

    private fun render() {
        list.removeAllViews()
        if (worlds.isEmpty()) list.addView(act.label("No worlds yet. Make one with New world, or bring one in with Import.").apply {
            setPadding(0, act.dp(24), 0, 0)
        })
        val s = ServerService.state
        for (w in worlds) {
            val running = s.world == w.name && s.phase != ServerState.Phase.STOPPED
            val details = listOfNotNull(
                w.template?.let { "template: $it" },
                if (w.hasPassword) "password" else "no password",
                if (running) "RUNNING" else null,
            ).joinToString(" · ")
            val text = act.column().apply {
                addView(act.label(w.name, 18f, bold = true))
                addView(act.label(details, 13f))
                layoutParams = LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f)
                setOnClickListener { act.push(WorldScreen(act, w.name)) }
            }
            val row = act.rowOf(text, act.button("Delete") { delete(w.name) })
            row.setPadding(0, act.dp(12), 0, act.dp(4))
            list.addView(row)
        }
    }

    private fun delete(name: String) {
        act.confirm("Delete $name?", "The world and everything in it is removed from this phone. Export it first if you want to keep it.", "Delete") {
            io({ NativeServer.deleteWorld(name) }) { r ->
                r.onFailure { act.message("Cannot delete $name", it.userMessage()) }
                refresh()
            }
        }
    }

    private fun newWorld() {
        io({ Bg.ensureInit(act); parseTemplates(NativeServer.templates()) }) { r ->
            r.onFailure { act.message("Cannot list the templates", it.userMessage()) }
            r.onSuccess { showNewDialog(it) }
        }
    }

    private fun showNewDialog(templates: List<TemplateEntry>) {
        val name = act.input("Name")
        val spinner = Spinner(act).apply {
            adapter = TemplateAdapter(act, templates)
            setPopupBackgroundDrawable(android.graphics.drawable.ColorDrawable(act.themeColor(android.R.attr.colorBackgroundFloating)))
        }
        val about: TextView = act.label(templates.firstOrNull()?.description ?: "", 13f)
        spinner.onItemSelectedListener = object : android.widget.AdapterView.OnItemSelectedListener {
            override fun onItemSelected(p: android.widget.AdapterView<*>?, v: View?, pos: Int, id: Long) {
                about.text = templates[pos].description
            }
            override fun onNothingSelected(p: android.widget.AdapterView<*>?) {}
        }
        val password = act.input("Join password (optional)", password = true)
        val form = act.column().apply {
            setPadding(act.dp(20), act.dp(8), act.dp(20), 0)
            addView(name)
            addView(act.label("Template", 13f))
            addView(spinner)
            addView(about)
            addView(password)
        }
        val dialog = AlertDialog.Builder(act).setTitle("New world").setView(form)
            .setPositiveButton("Create", null).setNegativeButton("Cancel", null).create()
        dialog.setOnShowListener {
            dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener {
                val n = name.text.toString().trim()
                val pw = password.text.toString().ifEmpty { null }
                val t = templates[spinner.selectedItemPosition].name
                if (n.isEmpty()) { name.error = "Give the world a name"; return@setOnClickListener }
                dialog.dismiss()
                io({ Bg.ensureInit(act); NativeServer.createWorld(n, t, pw) }) { r ->
                    r.onFailure { act.message("Cannot create the world", it.userMessage()) }
                    refresh()
                }
            }
        }
        dialog.show()
    }
}
