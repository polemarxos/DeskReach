package com.polemarxos.deskreach.view

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.Path
import android.text.InputType
import android.view.HapticFeedbackConstants
import android.view.InputDevice
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputMethodManager
import com.polemarxos.deskreach.core.FrameSink
import com.polemarxos.deskreach.core.InputStep
import java.io.IOException
import kotlin.math.abs
import kotlin.math.hypot

/** The other screen as a Bitmap; filled by the connection's thread. */
class BitmapSink : FrameSink {
    @Volatile var bitmap: Bitmap? = null; private set
    private var canvas: Canvas? = null
    override fun resize(w: Int, h: Int) {
        val b = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
        b.eraseColor(Color.BLACK)
        b.setHasAlpha(false)
        canvas = Canvas(b)
        bitmap = b
    }
    override fun jpeg(data: ByteArray, off: Int, x: Int, y: Int, maxW: Int, maxH: Int): Pair<Int, Int> {
        val o = BitmapFactory.Options()
        o.inJustDecodeBounds = true
        BitmapFactory.decodeByteArray(data, off, data.size - off, o)
        if (o.outWidth !in 1..maxW || o.outHeight !in 1..maxH) throw IOException("Bad screen picture")
        val b = BitmapFactory.decodeByteArray(data, off, data.size - off) ?: throw IOException("Bad screen picture")
        canvas!!.drawBitmap(b, x.toFloat(), y.toFloat(), null)
        return b.width to b.height
    }
    override fun pixels(argb: IntArray, x: Int, y: Int, w: Int, h: Int) = bitmap!!.setPixels(argb, 0, w, x, y, w, h)
}

/**
 * Shows the other screen and turns fingers and keys into input.
 * Touchpad: the finger moves the pointer, tap = click, tap then drag = drag, long press or two-finger tap = right click.
 * Direct: a tap clicks where it lands, long press then move = drag. Both: two fingers scroll, pinch zooms.
 * For a phone on the other side one finger simply touches there.
 */
@SuppressLint("ViewConstructor")
class RemoteView(context: Context) : View(context) {
    var sink: BitmapSink? = null
    var send: (InputStep) -> Unit = {}
    var touchpad = true
    var phone = false
    /** Ctrl, Alt, Shift, Win pressed on the key row: used for the next key, then let go. */
    var modifiers: MutableSet<Int> = linkedSetOf()
    var onModifiersUsed: () -> Unit = {}
    private val dp = resources.displayMetrics.density
    private val slop = ViewConfiguration.get(context).scaledTouchSlop.toFloat()
    private val paint = Paint(Paint.FILTER_BITMAP_FLAG)
    private val m = Matrix()

    // what part of the picture is shown
    private var zoom = 1f
    private var cx = 0.5f
    private var cy = 0.5f
    // the pointer, 0..1 across the picture
    private var px = 0.5f
    private var py = 0.5f
    private var pointer: Bitmap? = null
    private var hotX = 0
    private var hotY = 0
    private var pointerShown = true
    private val arrow = Path().apply { moveTo(0f, 0f); lineTo(0f, 17f); lineTo(4f, 13.4f); lineTo(6.6f, 19.6f); lineTo(9.8f, 18.2f); lineTo(7.1f, 12.2f); lineTo(12.4f, 12.2f); close() }
    /** Height covered by the keyboard and key row. */
    var bottomInset = 0
        set(v) { if (field != v) { field = v; invalidate() } }

    init {
        isFocusable = true
        isFocusableInTouchMode = true
        setBackgroundColor(Color.BLACK)
    }

    private fun scale(): Float {
        val b = sink?.bitmap ?: return 1f
        return minOf(width / b.width.toFloat(), (height - bottomInset) / b.height.toFloat()).coerceAtLeast(0.01f) * zoom
    }

    private fun place() {
        val b = sink?.bitmap ?: return
        val s = scale()
        val vh = height - bottomInset
        val halfW = minOf(0.5f, width / 2f / (b.width * s))
        val halfH = minOf(0.5f, vh / 2f / (b.height * s))
        cx = cx.coerceIn(halfW, 1 - halfW)
        cy = cy.coerceIn(halfH, 1 - halfH)
        m.setScale(s, s)
        m.postTranslate(width / 2f - cx * b.width * s, vh / 2f - cy * b.height * s)
    }

    override fun onDraw(c: Canvas) {
        val b = sink?.bitmap ?: return
        place()
        c.drawBitmap(b, m, paint)
        if (!pointerShown || phone) return
        val p = floatArrayOf(px * b.width, py * b.height)
        m.mapPoints(p)
        val im = pointer
        c.save()
        c.translate(p[0], p[1])
        if (im != null) {
            val k = dp * 0.8f * 32f / maxOf(32, im.width)
            c.scale(k, k)
            c.drawBitmap(im, -hotX.toFloat(), -hotY.toFloat(), paint)
        } else {
            c.scale(dp, dp)
            paint.style = Paint.Style.FILL; paint.color = Color.WHITE; c.drawPath(arrow, paint)
            paint.style = Paint.Style.STROKE; paint.strokeWidth = 1.2f; paint.color = Color.BLACK; c.drawPath(arrow, paint)
        }
        c.restore()
    }

    fun setPointer(im: Bitmap?, hx: Int, hy: Int, x: Int, y: Int, shown: Boolean, follow: Boolean) {
        if (im != null) { pointer = im; hotX = hx; hotY = hy }
        pointerShown = shown || !follow
        val b = sink?.bitmap
        if (follow && b != null) { px = (x / b.width.toFloat()).coerceIn(0f, 1f); py = (y / b.height.toFloat()).coerceIn(0f, 1f) }
        postInvalidate()
    }

    // ---------- pointer ----------

    private fun sendMove() = send(InputStep.move((px * 65535).toInt(), (py * 65535).toInt()))
    /** Always where the pointer is shown, also when it has not moved yet. */
    private fun click(button: Int) { sendMove(); send(InputStep.button(button, true)); send(InputStep.button(button, false)) }

    private fun pointAt(x: Float, y: Float): Boolean {
        val b = sink?.bitmap ?: return false
        place()
        val inv = Matrix()
        m.invert(inv)
        val p = floatArrayOf(x, y)
        inv.mapPoints(p)
        px = (p[0] / b.width).coerceIn(0f, 1f)
        py = (p[1] / b.height).coerceIn(0f, 1f)
        return p[0] in 0f..b.width.toFloat() && p[1] in 0f..b.height.toFloat()
    }

    private fun movePointer(dx: Float, dy: Float) {
        val b = sink?.bitmap ?: return
        val s = scale()
        // quick movements go further
        val speed = 1f + (hypot(dx, dy) / (8 * dp)).coerceAtMost(1.6f)
        px = (px + dx * speed / (b.width * s)).coerceIn(0f, 1f)
        py = (py + dy * speed / (b.height * s)).coerceIn(0f, 1f)
        if (zoom > 1f) {
            // the picture follows when the pointer comes near an edge
            val halfW = width / 2f / (b.width * s) * 0.7f
            val halfH = (height - bottomInset) / 2f / (b.height * s) * 0.7f
            cx = cx.coerceIn(minOf(px - halfW, px + halfW), maxOf(px - halfW, px + halfW))
            cy = cy.coerceIn(minOf(py - halfH, py + halfH), maxOf(py - halfH, py + halfH))
        }
        sendMove()
        invalidate()
    }

    // ---------- fingers ----------

    private var downX = 0f
    private var downY = 0f
    private var lastX = 0f
    private var lastY = 0f
    private var downAt = 0L
    private var lastTapAt = 0L
    private var lastTapX = 0f
    private var lastTapY = 0f
    private var moved = false
    private var held = false          // the left button is down over there
    private var longPressed = false
    private var fingers = 0           // most fingers during this touch
    private var span = 0f
    private var midX = 0f
    private var midY = 0f
    private var twoMode = 0           // 0 undecided, 1 scroll, 2 zoom
    private var wheelLeft = 0f

    private val longPress = Runnable {
        if (moved || held || fingers != 1) return@Runnable
        longPressed = true
        performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
        if (touchpad) click(1)
    }

    private fun hold(v: Boolean) { if (held != v) { held = v; send(InputStep.button(0, v)) } }

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (sink?.bitmap == null) return true
        if (e.isFromSource(InputDevice.SOURCE_MOUSE)) return mouse(e)
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                requestFocus()
                fingers = 1; moved = false; longPressed = false; twoMode = 0
                downX = e.x; downY = e.y; lastX = e.x; lastY = e.y; downAt = e.eventTime
                if (phone) {
                    if (pointAt(e.x, e.y)) { sendMove(); hold(true) }
                } else {
                    if (touchpad && e.eventTime - lastTapAt < 260 && hypot(e.x - lastTapX, e.y - lastTapY) < 60 * dp) { sendMove(); hold(true) }      // tap, then drag
                    postDelayed(longPress, 480)
                }
            }
            MotionEvent.ACTION_POINTER_DOWN -> {
                removeCallbacks(longPress)
                if (fingers == 1) hold(false)
                fingers = maxOf(fingers, e.pointerCount)
                if (e.pointerCount == 2) startTwo(e)
            }
            MotionEvent.ACTION_MOVE -> if (e.pointerCount >= 2) two(e) else if (fingers == 1) one(e)
            MotionEvent.ACTION_POINTER_UP -> {}
            MotionEvent.ACTION_UP -> {
                removeCallbacks(longPress)
                val quick = e.eventTime - downAt < 300
                if (phone) hold(false)
                else if (fingers == 1) {
                    if (held) hold(false)
                    else if (!moved && longPressed && !touchpad) { pointAt(downX, downY); sendMove(); click(1) }
                    else if (!moved && !longPressed && quick) {
                        if (!touchpad) { pointAt(e.x, e.y); sendMove() }
                        click(0)
                        lastTapAt = e.eventTime; lastTapX = e.x; lastTapY = e.y
                    }
                } else if (fingers == 2 && twoMode == 0 && quick) {
                    if (!touchpad) { pointAt(midX, midY); sendMove() }
                    click(1)
                }
                invalidate()
            }
            MotionEvent.ACTION_CANCEL -> { removeCallbacks(longPress); hold(false) }
        }
        return true
    }

    private fun one(e: MotionEvent) {
        if (!moved && hypot(e.x - downX, e.y - downY) < slop) return
        val first = !moved
        moved = true
        removeCallbacks(longPress)
        val dx = e.x - lastX
        val dy = e.y - lastY
        lastX = e.x; lastY = e.y
        if (phone) { pointAt(e.x, e.y); sendMove(); return }
        if (touchpad) { if (!first) movePointer(dx, dy); return }
        if (longPressed) {
            if (!held) { pointAt(downX, downY); sendMove(); hold(true) }
            pointAt(e.x, e.y); sendMove(); invalidate()
        } else if (zoom > 1.02f) pan(dx, dy)
        else { if (first) { pointAt(downX, downY); sendMove() }; wheel(dy) }
    }

    private fun pan(dx: Float, dy: Float) {
        val b = sink?.bitmap ?: return
        cx -= dx / (b.width * scale())
        cy -= dy / (b.height * scale())
        place()
        invalidate()
    }

    private fun startTwo(e: MotionEvent) {
        span = hypot(e.getX(0) - e.getX(1), e.getY(0) - e.getY(1))
        midX = (e.getX(0) + e.getX(1)) / 2
        midY = (e.getY(0) + e.getY(1)) / 2
        twoMode = 0
    }

    private fun two(e: MotionEvent) {
        val s = hypot(e.getX(0) - e.getX(1), e.getY(0) - e.getY(1))
        val x = (e.getX(0) + e.getX(1)) / 2
        val y = (e.getY(0) + e.getY(1)) / 2
        if (twoMode == 0) {
            if (abs(s - span) > slop * 1.6f) twoMode = 2
            else if (hypot(x - midX, y - midY) > slop) { twoMode = 1; if (!touchpad && !phone) { pointAt(midX, midY); sendMove() } }
            else return
        } else if (twoMode == 2) {
            val b = sink?.bitmap ?: return
            place()
            // the point between the fingers stays where it is
            val inv = Matrix(); m.invert(inv)
            val p = floatArrayOf(midX, midY); inv.mapPoints(p)
            zoom = (zoom * s / span.coerceAtLeast(1f)).coerceIn(1f, 8f)
            val sc = scale()
            cx = (p[0] - (x - width / 2f) / sc) / b.width
            cy = (p[1] - (y - (height - bottomInset) / 2f) / sc) / b.height
            place()
            invalidate()
        } else if (phone) pan(x - midX, y - midY) else wheel(y - midY)
        span = s; midX = x; midY = y
    }

    private fun wheel(dy: Float) {
        wheelLeft += dy / dp * 3.2f
        val n = wheelLeft.toInt()
        if (abs(n) < 12) return
        wheelLeft -= n
        send(InputStep.wheel(n))
    }

    /** A real mouse on the phone. */
    private var mouseButtons = 0
    private fun mouse(e: MotionEvent): Boolean {
        pointAt(e.x, e.y)
        sendMove()
        for ((bit, n) in listOf(MotionEvent.BUTTON_PRIMARY to 0, MotionEvent.BUTTON_SECONDARY to 1, MotionEvent.BUTTON_TERTIARY to 2)) {
            val now = e.buttonState and bit != 0
            if (now != (mouseButtons and bit != 0)) send(InputStep.button(n, now))
        }
        mouseButtons = e.buttonState
        invalidate()
        return true
    }

    override fun onGenericMotionEvent(e: MotionEvent): Boolean {
        if (!e.isFromSource(InputDevice.SOURCE_MOUSE)) return super.onGenericMotionEvent(e)
        if (e.actionMasked == MotionEvent.ACTION_SCROLL) { send(InputStep.wheel((e.getAxisValue(MotionEvent.AXIS_VSCROLL) * 120).toInt())); return true }
        return mouse(e)
    }

    // ---------- keyboard ----------

    fun showKeyboard(v: Boolean) {
        val im = context.getSystemService(InputMethodManager::class.java)
        if (v) { requestFocus(); im.showSoftInput(this, 0) } else im.hideSoftInputFromWindow(windowToken, 0)
    }

    /** A key by its Windows number, with the pressed Ctrl/Alt/Shift/Win around it. */
    fun key(vk: Int) {
        val mods = modifiers.toList()
        for (k in mods) send(InputStep.key(k, true))
        send(InputStep.key(vk, true)); send(InputStep.key(vk, false))
        for (k in mods.reversed()) send(InputStep.key(k, false))
        if (mods.isNotEmpty()) { modifiers.clear(); onModifiersUsed() }
    }

    fun typeText(text: CharSequence) {
        for (ch in text) {
            if (ch == '\n') { key(0x0D); continue }
            val vk = if (modifiers.isEmpty()) 0 else vkOf(ch)
            if (vk != 0) key(vk) else send(InputStep.char(ch))
        }
    }

    /** Letters and digits as keys, for shortcuts such as Ctrl+C; Greek letters by their place on the keyboard. */
    private fun vkOf(ch: Char): Int {
        val greek = "ςερτυθιοπασδφγηξκλζχψωβνμ"
        val latin = "WERTYUIOPASDFGHJKLZXCVBNM"
        val i = greek.indexOf(ch.lowercaseChar())
        val c = if (i >= 0) latin[i] else ch.uppercaseChar()
        return if (c in 'A'..'Z' || c in '0'..'9') c.code else 0
    }

    override fun onCheckIsTextEditor() = true

    override fun onCreateInputConnection(info: EditorInfo): InputConnection {
        // no suggestions: every letter comes at once
        info.inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS or InputType.TYPE_TEXT_FLAG_MULTI_LINE
        info.imeOptions = EditorInfo.IME_FLAG_NO_FULLSCREEN or EditorInfo.IME_FLAG_NO_EXTRACT_UI or EditorInfo.IME_ACTION_NONE
        return object : BaseInputConnection(this, false) {
            private var composing = ""
            private fun replace(text: String) {
                val same = composing.commonPrefixWith(text).length
                repeat(composing.length - same) { key(0x08) }
                typeText(text.substring(same))
            }
            override fun commitText(text: CharSequence, pos: Int): Boolean { replace(text.toString()); composing = ""; return true }
            override fun setComposingText(text: CharSequence, pos: Int): Boolean { replace(text.toString()); composing = text.toString(); return true }
            override fun finishComposingText(): Boolean { composing = ""; return true }
            override fun deleteSurroundingText(before: Int, after: Int): Boolean { repeat(before.coerceAtMost(200)) { key(0x08) }; repeat(after.coerceAtMost(200)) { key(0x2E) }; composing = ""; return true }
            override fun deleteSurroundingTextInCodePoints(before: Int, after: Int) = deleteSurroundingText(before, after)
            override fun sendKeyEvent(e: KeyEvent): Boolean { if (e.action == KeyEvent.ACTION_DOWN) hardwareKey(e); return true }
            override fun performEditorAction(a: Int): Boolean { key(0x0D); return true }
        }
    }

    private fun hardwareKey(e: KeyEvent): Boolean {
        val vk = when (e.keyCode) {
            KeyEvent.KEYCODE_DEL -> 0x08; KeyEvent.KEYCODE_TAB -> 0x09; KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> 0x0D
            KeyEvent.KEYCODE_ESCAPE -> 0x1B; KeyEvent.KEYCODE_PAGE_UP -> 0x21; KeyEvent.KEYCODE_PAGE_DOWN -> 0x22; KeyEvent.KEYCODE_MOVE_END -> 0x23; KeyEvent.KEYCODE_MOVE_HOME -> 0x24
            KeyEvent.KEYCODE_DPAD_LEFT -> 0x25; KeyEvent.KEYCODE_DPAD_UP -> 0x26; KeyEvent.KEYCODE_DPAD_RIGHT -> 0x27; KeyEvent.KEYCODE_DPAD_DOWN -> 0x28
            KeyEvent.KEYCODE_INSERT -> 0x2D; KeyEvent.KEYCODE_FORWARD_DEL -> 0x2E
            in KeyEvent.KEYCODE_F1..KeyEvent.KEYCODE_F12 -> 0x70 + e.keyCode - KeyEvent.KEYCODE_F1
            in KeyEvent.KEYCODE_A..KeyEvent.KEYCODE_Z -> if (e.isCtrlPressed || e.isAltPressed) 0x41 + e.keyCode - KeyEvent.KEYCODE_A else 0
            in KeyEvent.KEYCODE_0..KeyEvent.KEYCODE_9 -> if (e.isCtrlPressed || e.isAltPressed) 0x30 + e.keyCode - KeyEvent.KEYCODE_0 else 0
            else -> 0
        }
        if (vk != 0) {
            if (e.isCtrlPressed) modifiers.add(0x11)
            if (e.isAltPressed) modifiers.add(0x12)
            if (e.isShiftPressed) modifiers.add(0x10)
            key(vk)
            return true
        }
        if (e.unicodeChar and android.view.KeyCharacterMap.COMBINING_ACCENT == 0 && e.unicodeChar >= 32) { typeText(e.unicodeChar.toChar().toString()); return true }
        return false
    }

    override fun onKeyDown(code: Int, e: KeyEvent): Boolean = (code != KeyEvent.KEYCODE_BACK && hardwareKey(e)) || super.onKeyDown(code, e)

    /** Lets go of a button that is still down. */
    fun release() { removeCallbacks(longPress); hold(false) }
}
