package net.tinyverse.server

import com.google.android.material.button.MaterialButton
import com.google.android.material.card.MaterialCardView
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.google.android.material.textfield.TextInputEditText
import com.google.android.material.textfield.TextInputLayout
import com.google.android.material.R as M3
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.graphics.Bitmap
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.os.Handler
import android.os.Looper
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.widget.EditText
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import android.widget.Toast
import com.google.zxing.BarcodeFormat
import com.google.zxing.EncodeHintType
import com.google.zxing.qrcode.QRCodeWriter
import com.google.zxing.qrcode.decoder.ErrorCorrectionLevel
import java.io.File
import java.util.concurrent.Executors

/** Native calls and file work run here, one at a time, never on the main thread. */
object Bg {
    private val exec = Executors.newSingleThreadExecutor { Thread(it, "tv-ui-io").apply { isDaemon = true } }
    private val main = Handler(Looper.getMainLooper())
    @Volatile private var initialised: String? = null

    /** Runs `work` off the main thread, then `done` on it. */
    fun <T> run(work: () -> T, done: (Result<T>) -> Unit) {
        exec.execute {
            val r = runCatching(work)
            main.post { done(r) }
        }
    }

    /** Points the library at the worlds directory (idempotent). Call from `run` only. */
    fun ensureInit(context: Context): File {
        val dir = File(context.filesDir, "worlds")
        if (initialised != dir.path) {
            NativeServer.init(dir.path)
            initialised = dir.path
        }
        return dir
    }
}

/** The colour the current theme gives `attr` (for example `android.R.attr.textColorPrimary`). */
fun Context.themeColor(attr: Int): Int {
    val a = obtainStyledAttributes(intArrayOf(attr))
    try { return a.getColor(0, Color.GRAY) } finally { a.recycle() }
}

fun Context.dp(v: Int): Int = (v * resources.displayMetrics.density).toInt()

/** Spacing scale, in dp. Screens use these and nothing else, so gaps match across the app. */
object Space {
    const val XS = 4
    const val S = 10
    const val M = 16
    const val L = 24
}

private fun Context.rounded(fill: Int, radiusDp: Int) = GradientDrawable().apply {
    setColor(fill)
    cornerRadius = dp(radiusDp).toFloat()
}

private fun alpha(color: Int, a: Int) = (color and 0x00FFFFFF) or (a shl 24)

fun Context.label(s: String, size: Float = 16f, bold: Boolean = false) = TextView(this).apply {
    text = s
    textSize = size
    gravity = Gravity.START
    if (bold) typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
}

/** Secondary text: descriptions, hints, details under a name. */
fun Context.caption(s: String, size: Float = 14f) = label(s, size).apply {
    setTextColor(themeColor(android.R.attr.textColorSecondary))
    setLineSpacing(dp(2).toFloat(), 1f)
}

enum class Kind { PRIMARY, SECONDARY, DANGER }

/** Colours a Material button: filled for the main action, tonal for the rest, error-tonal for destructive ones. */
fun MaterialButton.look(kind: Kind) {
    val (fillAttr, inkAttr) = when (kind) {
        Kind.PRIMARY -> android.R.attr.colorPrimary to M3.attr.colorOnPrimary
        Kind.SECONDARY -> M3.attr.colorSecondaryContainer to M3.attr.colorOnSecondaryContainer
        Kind.DANGER -> M3.attr.colorErrorContainer to M3.attr.colorOnErrorContainer
    }
    val fill = context.themeColor(fillAttr)
    val ink = context.themeColor(inkAttr)
    val off = context.themeColor(M3.attr.colorOnSurface)
    val states = arrayOf(intArrayOf(-android.R.attr.state_enabled), intArrayOf())
    backgroundTintList = ColorStateList(states, intArrayOf(alpha(off, 0x1F), fill))
    setTextColor(ColorStateList(states, intArrayOf(alpha(off, 0x61), ink)))
    rippleColor = ColorStateList.valueOf(alpha(ink, 0x28))
}

fun Context.button(s: String, kind: Kind = Kind.SECONDARY, onClick: () -> Unit) = MaterialButton(this).apply {
    text = s
    minHeight = dp(52)
    insetTop = dp(2)
    insetBottom = dp(2)
    look(kind)
    setOnClickListener { onClick() }
}

private fun Context.gap(sizeDp: Int) = GradientDrawable().apply { setSize(dp(sizeDp), dp(sizeDp)) }

/** A vertical stack with `gapDp` between its visible children. */
fun Context.column(gapDp: Int = 0) = LinearLayout(this).apply {
    orientation = LinearLayout.VERTICAL
    if (gapDp > 0) {
        dividerDrawable = gap(gapDp)
        showDividers = LinearLayout.SHOW_DIVIDER_MIDDLE
    }
}

fun Context.rowOf(vararg views: View) = LinearLayout(this).apply {
    orientation = LinearLayout.HORIZONTAL
    gravity = Gravity.CENTER_VERTICAL
    dividerDrawable = gap(Space.S)
    showDividers = LinearLayout.SHOW_DIVIDER_MIDDLE
    views.forEach { addView(it) }
}

/** A row whose views share the width equally. */
fun Context.evenRow(vararg views: View) = rowOf(*views).apply {
    isBaselineAligned = false
    views.forEach { it.layoutParams = LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f) }
}

/** A Material 3 filled card holding `views` in a column. */
fun Context.card(vararg views: View, gapDp: Int = Space.S): MaterialCardView {
    val card = MaterialCardView(this, null, M3.attr.materialCardViewFilledStyle)
    card.radius = dp(20).toFloat()
    card.setCardBackgroundColor(themeColor(M3.attr.colorSurfaceContainer))
    card.addView(column(gapDp).apply {
        setPadding(dp(Space.M), dp(Space.M), dp(Space.M), dp(Space.M))
        views.forEach { addView(it) }
    })
    return card
}

/** Makes a whole card tappable, with Material's ripple. */
fun MaterialCardView.tappable(onClick: () -> Unit) {
    isClickable = true
    isFocusable = true
    setOnClickListener { onClick() }
}

/** A status dot: green when `on`, gray otherwise. */
fun Context.dot(on: Boolean) = View(this).apply {
    background = rounded(if (on) themeColor(R.attr.tvOk) else alpha(themeColor(android.R.attr.textColorSecondary), 0x70), 6)
    layoutParams = LinearLayout.LayoutParams(dp(10), dp(10))
}

/**
 * An outlined Material text field. Returns the EditText, for its text and error; add [boxed] to the layout,
 * which is the field with its outline and floating label.
 */
fun Context.input(hintText: String, password: Boolean = false, number: Boolean = false): EditText {
    val box = TextInputLayout(this, null, M3.attr.textInputOutlinedStyle)
    box.hint = hintText
    val field = TextInputEditText(box.context)
    field.setSingleLine()
    field.inputType = when {
        number -> InputType.TYPE_CLASS_NUMBER
        password -> InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        else -> InputType.TYPE_CLASS_TEXT
    }
    box.addView(field)
    if (password) box.endIconMode = TextInputLayout.END_ICON_PASSWORD_TOGGLE
    return field
}

fun EditText.boxed(): View {
    var v: View = this
    while (v !is TextInputLayout) v = v.parent as View
    return v
}

fun Context.toast(s: String) = Toast.makeText(this, s, Toast.LENGTH_SHORT).show()

fun Context.message(title: String, text: String) {
    MaterialAlertDialogBuilder(this).setTitle(title).setMessage(text).setPositiveButton("OK", null).show()
}

fun Context.confirm(title: String, text: String, yes: String, onYes: () -> Unit) {
    MaterialAlertDialogBuilder(this).setTitle(title).setMessage(text)
        .setPositiveButton(yes) { _, _ -> onYes() }
        .setNegativeButton("Cancel", null).show()
}

fun Context.copyToClipboard(text: String) {
    getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("Tinyverse address", text))
}

/** The message of a failed native call, for a dialog. */
fun Throwable.userMessage(): String = message ?: toString()

/** A QR code of `text`, always black on white with a 4-module quiet zone (a white tile on the dark page), one square module being `scale` pixels. */
fun qrBitmap(text: String, scale: Int = 8): Bitmap {
    val hints = mapOf(EncodeHintType.ERROR_CORRECTION to ErrorCorrectionLevel.L, EncodeHintType.MARGIN to 4)
    val m = QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, 0, 0, hints)
    val w = m.width * scale
    val h = m.height * scale
    val px = IntArray(w * h)
    for (y in 0 until h) for (x in 0 until w) px[y * w + x] = if (m.get(x / scale, y / scale)) Color.BLACK else Color.WHITE
    return Bitmap.createBitmap(px, w, h, Bitmap.Config.ARGB_8888)
}

fun Context.qrView(text: String) = ImageView(this).apply {
    setImageBitmap(qrBitmap(text))
    adjustViewBounds = true
    layoutParams = LinearLayout.LayoutParams(dp(232), dp(232)).apply { gravity = Gravity.CENTER_HORIZONTAL }
    background = GradientDrawable().apply { setColor(Color.WHITE); cornerRadius = dp(16).toFloat() }
    clipToOutline = true
    contentDescription = "QR code of the address"
}

/** One screen of the app. The activity keeps a stack of them and shows the top. */
abstract class Screen(val act: MainActivity) {
    abstract val title: String
    /** True if the screen's view scrolls by itself (the Log). */
    open val ownsScroll = false
    var alive = false
        private set

    abstract fun build(): View
    open fun onShow() { alive = true }
    open fun onHide() { alive = false }
    open fun onState(s: ServerState) {}

    /** Runs a native call off the main thread; `done` only if the screen is still shown. */
    fun <T> io(work: () -> T, done: (Result<T>) -> Unit) = Bg.run(work) { if (alive) done(it) }
}
