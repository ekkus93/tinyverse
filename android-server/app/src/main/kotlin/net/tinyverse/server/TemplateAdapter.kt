package net.tinyverse.server

import android.content.Context
import android.view.View
import android.view.ViewGroup
import android.widget.BaseAdapter
import android.widget.TextView

/**
 * The template picker's adapter. It builds its own TextViews with the theme's text colour, so the
 * name stays readable whatever the platform's spinner layouts resolve their colours to (on One UI the
 * stock layout rendered white on the light dialog).
 */
class TemplateAdapter(private val context: Context, private val templates: List<TemplateEntry>) : BaseAdapter() {
    override fun getCount() = templates.size
    override fun getItem(position: Int) = templates[position]
    override fun getItemId(position: Int) = position.toLong()

    override fun getView(position: Int, convertView: View?, parent: ViewGroup?): View =
        row(position, convertView, 8)

    override fun getDropDownView(position: Int, convertView: View?, parent: ViewGroup?): View =
        row(position, convertView, 14)

    private fun row(position: Int, convertView: View?, padDp: Int): View {
        val tv = convertView as? TextView ?: TextView(context).apply {
            textSize = 16f
            setTextColor(context.themeColor(android.R.attr.textColorPrimary))
            setSingleLine()
            ellipsize = android.text.TextUtils.TruncateAt.END
            minHeight = context.dp(48)
            gravity = android.view.Gravity.CENTER_VERTICAL
            setPadding(context.dp(padDp), 0, context.dp(padDp), 0)
        }
        tv.text = templates[position].pickerLabel()
        return tv
    }
}
