package com.polemarxos.deskreach.host

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.annotation.SuppressLint
import android.graphics.Color
import android.graphics.Path
import android.graphics.PixelFormat
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.os.Bundle
import android.view.Gravity
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.WindowManager
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import android.widget.LinearLayout
import android.widget.TextView
import com.polemarxos.deskreach.L
import com.polemarxos.deskreach.core.InputStep
import com.polemarxos.deskreach.core.Log
import com.polemarxos.deskreach.ui

/**
 * Carries out taps, swipes and typing of the connected person. It acts only on what HostSession passes on, after the
 * permission check, and shows a bar with Stop while someone is connected.
 */
class TouchService : AccessibilityService() {
    companion object {
        @Volatile var instance: TouchService? = null; private set
    }

    override fun onServiceConnected() { instance = this; HostState.touch = true; HostState.sync(this) }
    override fun onUnbind(i: android.content.Intent?): Boolean { gone(); return super.onUnbind(i) }
    override fun onDestroy() { gone(); super.onDestroy() }
    private fun gone() { if (instance === this) { instance = null; HostState.touch = false }; bar?.let { try { wm.removeView(it) } catch (_: Exception) {} }; bar = null }
    override fun onAccessibilityEvent(e: AccessibilityEvent?) {}
    override fun onInterrupt() {}

    // ---------- finger ----------

    private var x = 0f
    private var y = 0f
    private var down = false
    private var stroke: GestureDescription.StrokeDescription? = null
    private var endX = 0f
    private var endY = 0f
    private var running = false
    private var wheel = 0f
    private var tapsWaiting = 0

    fun input(s: InputStep, w: Int, h: Int) = ui.post {
        when (s.op) {
            InputStep.MOVE -> { x = s.a * (w - 1) / 65535f; y = s.b * (h - 1) / 65535f; if (down) pump() }
            InputStep.BUTTON -> when (s.a) {
                0 -> {
                    if (s.b == 1) { down = true; editNode = null; pump() }
                    else if (down) {
                        down = false
                        // down and up came before the finger could be put down: a tap
                        if (stroke == null) { tapsWaiting++; if (running) return@post }
                        pump()
                    }
                }
                1 -> if (s.b == 1) performGlobalAction(GLOBAL_ACTION_BACK)
                2 -> if (s.b == 1) performGlobalAction(GLOBAL_ACTION_HOME)
            }
            InputStep.WHEEL -> { wheel += s.signedA * 2.2f; pump() }
            InputStep.PHONE -> when (s.a) {
                1 -> performGlobalAction(GLOBAL_ACTION_BACK)
                2 -> performGlobalAction(GLOBAL_ACTION_HOME)
                3 -> performGlobalAction(GLOBAL_ACTION_RECENTS)
                4 -> performGlobalAction(GLOBAL_ACTION_NOTIFICATIONS)
            }
            InputStep.CHAR -> type(s.a.toChar().toString())
            InputStep.KEY -> if (s.c and 1 != 0) key(s.a)
        }
    }

    fun release() = ui.post { down = false; tapsWaiting = 0; wheel = 0f; pump() }

    /** One piece of finger movement at a time; the next one starts where the last ended, so a drag stays one touch. */
    private fun pump() {
        if (running) return
        val old = stroke
        val s: GestureDescription.StrokeDescription
        if (old != null) {
            if (down && x == endX && y == endY) return           // resting: nothing to do until it moves or lifts
            s = old.continueStroke(line(endX, endY, x, y), 0, 16, down)
            stroke = if (down) s else null
        } else if (tapsWaiting > 0) {
            tapsWaiting--
            s = GestureDescription.StrokeDescription(line(x, y, x, y), 0, 40)
        } else if (down) {
            s = GestureDescription.StrokeDescription(line(x, y, x, y), 0, 16, true)
            stroke = s
        } else if (wheel != 0f) {
            val m = resources.displayMetrics
            val to = (y + wheel).coerceIn(m.heightPixels * 0.06f, m.heightPixels * 0.94f)
            wheel = 0f
            if (kotlin.math.abs(to - y) < 4) return
            s = GestureDescription.StrokeDescription(line(x, y, x, to), 0, 120)
        } else return
        endX = x; endY = y
        running = true
        val ok = dispatchGesture(GestureDescription.Builder().addStroke(s).build(), object : GestureResultCallback() {
            override fun onCompleted(g: GestureDescription?) { running = false; pump() }
            override fun onCancelled(g: GestureDescription?) { running = false; stroke = null; ui.postDelayed({ pump() }, 50) }
        }, null)
        if (!ok) { running = false; stroke = null; Log.write("Android refused a touch") }
    }

    private fun line(x0: Float, y0: Float, x1: Float, y1: Float) = Path().apply {
        moveTo(maxOf(0f, x0), maxOf(0f, y0))
        if (x0 != x1 || y0 != y1) lineTo(maxOf(0f, x1), maxOf(0f, y1))
    }

    // ---------- keyboard ----------

    private fun type(text: String) {
        if (Build.VERSION.SDK_INT >= 33) {
            val c = inputMethod?.currentInputConnection
            if (c != null) { c.commitText(text, 1, null); return }
        }
        edit { old, a, b -> old.replaceRange(a, b, text) to a + text.length }
    }

    private fun key(vk: Int) {
        if (vk == 0x1B) { performGlobalAction(GLOBAL_ACTION_BACK); return }
        val code = when (vk) {
            0x08 -> KeyEvent.KEYCODE_DEL; 0x2E -> KeyEvent.KEYCODE_FORWARD_DEL; 0x0D -> KeyEvent.KEYCODE_ENTER; 0x09 -> KeyEvent.KEYCODE_TAB
            0x25 -> KeyEvent.KEYCODE_DPAD_LEFT; 0x26 -> KeyEvent.KEYCODE_DPAD_UP; 0x27 -> KeyEvent.KEYCODE_DPAD_RIGHT; 0x28 -> KeyEvent.KEYCODE_DPAD_DOWN
            0x24 -> KeyEvent.KEYCODE_MOVE_HOME; 0x23 -> KeyEvent.KEYCODE_MOVE_END; 0x21 -> KeyEvent.KEYCODE_PAGE_UP; 0x22 -> KeyEvent.KEYCODE_PAGE_DOWN
            else -> return
        }
        if (Build.VERSION.SDK_INT >= 33) {
            val c = inputMethod?.currentInputConnection
            if (c != null) {
                if (vk == 0x0D) {
                    // "Search", "Send" and the like do their action; elsewhere a new line
                    val action = (inputMethod?.currentInputEditorInfo?.imeOptions ?: 0)
                    val a = action and android.view.inputmethod.EditorInfo.IME_MASK_ACTION
                    if (action and android.view.inputmethod.EditorInfo.IME_FLAG_NO_ENTER_ACTION == 0 && a > android.view.inputmethod.EditorInfo.IME_ACTION_NONE) { c.performEditorAction(a); return }
                }
                c.sendKeyEvent(KeyEvent(KeyEvent.ACTION_DOWN, code)); c.sendKeyEvent(KeyEvent(KeyEvent.ACTION_UP, code))
                return
            }
        }
        when (vk) {
            0x08 -> edit { old, a, b -> if (a != b) old.removeRange(a, b) to a else if (a > 0) old.removeRange(a - 1, a) to a - 1 else old to a }
            0x2E -> edit { old, a, b -> if (a != b) old.removeRange(a, b) to a else if (a < old.length) old.removeRange(a, a + 1) to a else old to a }
            0x0D -> if (Build.VERSION.SDK_INT >= 30) focused()?.performAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_IME_ENTER.id) else type("\n")
        }
    }

    private fun focused(): AccessibilityNodeInfo? = findFocus(AccessibilityNodeInfo.FOCUS_INPUT)?.takeIf { it.isEditable }

    private var editNode: AccessibilityNodeInfo? = null
    private var editText = ""
    private var editAt = 0
    private var editTime = 0L

    /** Android 12 and older: writes the whole field again. Not in password fields, whose text can't be read. */
    private fun edit(change: (String, Int, Int) -> Pair<String, Int>) {
        val n = focused() ?: return
        if (n.isPassword) return
        // the field tells its new text a little late: while letters come quickly, go on from what was written last
        val now = System.nanoTime() / 1_000_000
        val quick = n == editNode && now - editTime < 700
        val old = if (quick) editText else if (n.isShowingHintText) "" else n.text?.toString() ?: ""
        val a = if (quick) editAt else n.textSelectionStart.let { if (it in 0..old.length) it else old.length }
        val b = if (quick) editAt else n.textSelectionEnd.let { if (it in 0..old.length) it else old.length }
        val (text, at) = change(old, minOf(a, b), maxOf(a, b))
        editNode = n; editText = text; editAt = at; editTime = now
        n.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply { putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, text) })
        // the cursor goes to the end by itself; anywhere else only after the field has taken the text, or some fields bring the old text back
        if (at < text.length) ui.postDelayed({
            if (editTime == now && editNode == n) n.performAction(AccessibilityNodeInfo.ACTION_SET_SELECTION, Bundle().apply {
                putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_START_INT, at); putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_END_INT, at)
            })
        }, 120)
    }

    // ---------- the bar ----------

    private val wm by lazy { getSystemService(WindowManager::class.java) }
    private var bar: LinearLayout? = null

    @SuppressLint("ClickableViewAccessibility")
    fun showBar(name: String?) = ui.post {
        bar?.let { try { wm.removeView(it) } catch (_: Exception) {} }
        bar = null
        if (name == null) return@post
        val d = resources.displayMetrics.density
        fun px(v: Int) = (v * d).toInt()
        val b = LinearLayout(this).apply {
            gravity = Gravity.CENTER_VERTICAL
            setPadding(px(14), px(6), px(6), px(6))
            background = GradientDrawable().apply { setColor(Color.parseColor("#F2141821")); cornerRadius = 22 * d; setStroke(px(2), Color.parseColor("#EF4444")) }
        }
        b.addView(TextView(this).apply { text = name + L(" is connected", ": σε σύνδεση"); setTextColor(Color.WHITE); textSize = 13f; maxWidth = px(210); maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END })
        b.addView(TextView(this).apply {
            text = L("Stop", "Διακοπή"); setTextColor(Color.WHITE); textSize = 13f; setPadding(px(14), px(7), px(14), px(7))
            background = GradientDrawable().apply { setColor(Color.parseColor("#EF4444")); cornerRadius = 17 * d }
            setOnClickListener { HostService.stopSession() }
        }, LinearLayout.LayoutParams(-2, -2).apply { marginStart = px(10) })
        // also keeps the screen on while someone is connected
        val lp = WindowManager.LayoutParams(-2, -2, WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON or WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS, PixelFormat.TRANSLUCENT)
        lp.gravity = Gravity.TOP or Gravity.CENTER_HORIZONTAL
        lp.y = px(34)
        var sx = 0f; var sy = 0f; var ox = 0; var oy = 0
        b.setOnTouchListener { _, e ->
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> { sx = e.rawX; sy = e.rawY; ox = lp.x; oy = lp.y }
                MotionEvent.ACTION_MOVE -> { lp.x = ox + (e.rawX - sx).toInt(); lp.y = maxOf(0, oy + (e.rawY - sy).toInt()); wm.updateViewLayout(b, lp) }
            }
            true
        }
        try { wm.addView(b, lp); bar = b } catch (e: Exception) { Log.write("The bar can't be shown", e) }
    }
}
