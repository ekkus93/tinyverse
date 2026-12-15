package net.tinyverse.server

import android.app.AlertDialog
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.graphics.Bitmap
import android.graphics.Color
import android.os.Handler
import android.os.Looper
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.widget.Button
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

fun Context.label(s: String, size: Float = 16f, bold: Boolean = false) = TextView(this).apply {
    text = s
    textSize = size
    gravity = Gravity.START
    if (bold) setTypeface(typeface, android.graphics.Typeface.BOLD)
}

fun Context.button(s: String, onClick: () -> Unit) = Button(this).apply {
    text = s
    isAllCaps = false
    setOnClickListener { onClick() }
}

fun Context.column() = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }

fun Context.rowOf(vararg views: View) = LinearLayout(this).apply {
    orientation = LinearLayout.HORIZONTAL
    gravity = Gravity.CENTER_VERTICAL
    views.forEach { addView(it) }
}

fun Context.input(hintText: String, password: Boolean = false, number: Boolean = false) = EditText(this).apply {
    hint = hintText
    setSingleLine()
    inputType = when {
        number -> InputType.TYPE_CLASS_NUMBER
        password -> InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        else -> InputType.TYPE_CLASS_TEXT
    }
}

fun Context.toast(s: String) = Toast.makeText(this, s, Toast.LENGTH_SHORT).show()

fun Context.message(title: String, text: String) {
    AlertDialog.Builder(this).setTitle(title).setMessage(text).setPositiveButton("OK", null).show()
}

fun Context.confirm(title: String, text: String, yes: String, onYes: () -> Unit) {
    AlertDialog.Builder(this).setTitle(title).setMessage(text)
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
    layoutParams = LinearLayout.LayoutParams(dp(260), dp(260))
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
