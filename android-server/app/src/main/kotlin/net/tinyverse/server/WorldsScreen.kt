package net.tinyverse.server

import com.google.android.material.dialog.MaterialAlertDialogBuilder
import androidx.appcompat.app.AlertDialog
import com.google.android.material.textfield.MaterialAutoCompleteTextView
import com.google.android.material.textfield.TextInputLayout
import android.view.View
import android.widget.LinearLayout
import android.widget.TextView

/** The list of worlds: tap one to open it; New, Import, Delete. */
class WorldsScreen(act: MainActivity) : Screen(act) {
    override val title = "Tinyverse Server"
    private val list = act.column(Space.S)
    private var worlds: List<WorldEntry> = emptyList()

    override fun build(): View {
        val root = act.column(Space.S)
        root.addView(act.button("New world", Kind.PRIMARY) { newWorld() })
        root.addView(act.evenRow(
            act.button("Import") { act.pickZipToImport() },
            act.button("Settings") { act.push(SettingsScreen(act)) },
        ))
        root.addView(list.apply { setPadding(0, act.dp(Space.S), 0, 0) })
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
        if (worlds.isEmpty()) list.addView(act.card(
            act.label("No worlds yet", 17f, bold = true),
            act.caption("Make one with New world, or bring one in with Import."),
            gapDp = Space.XS,
        ))
        val s = ServerService.state
        for (w in worlds) {
            val running = s.world == w.name && s.phase != ServerState.Phase.STOPPED
            val details = listOfNotNull(
                if (running) "Running" else null,
                w.template,
                if (w.hasPassword) "password" else "no password",
            ).joinToString(" · ")
            val text = act.column(Space.XS).apply {
                addView(act.label(w.name, 18f, bold = true))
                addView(act.rowOf(act.dot(running), act.caption(details, 13f)))
                layoutParams = LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f)
            }
            val row = act.rowOf(text, act.button("Delete", Kind.DANGER) { delete(w.name) })
            list.addView(act.card(row).apply { tappable { act.push(WorldScreen(act, w.name)) } })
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
        var chosen = 0
        val about: TextView = act.caption(templates.firstOrNull()?.description ?: "", 13f)
        val picker = TextInputLayout(act, null, com.google.android.material.R.attr.textInputOutlinedExposedDropdownMenuStyle).apply { hint = "Template" }
        val choice = MaterialAutoCompleteTextView(picker.context).apply {
            inputType = android.text.InputType.TYPE_NULL
            setSimpleItems(templates.map { it.pickerLabel() }.toTypedArray())
            setText(templates.firstOrNull()?.pickerLabel() ?: "", false)
            setOnItemClickListener { _, _, pos, _ ->
                chosen = pos
                about.text = templates[pos].description
            }
        }
        picker.addView(choice)
        val password = act.input("Join password (optional)", password = true)
        val form = act.column(Space.S).apply {
            setPadding(act.dp(20), act.dp(8), act.dp(20), 0)
            addView(name.boxed())
            addView(picker)
            addView(about)
            addView(password.boxed())
        }
        val dialog = MaterialAlertDialogBuilder(act).setTitle("New world").setView(form)
            .setPositiveButton("Create", null).setNegativeButton("Cancel", null).create()
        dialog.setOnShowListener {
            dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener {
                val n = name.text.toString().trim()
                val pw = password.text.toString().ifEmpty { null }
                val t = templates[chosen].name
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
