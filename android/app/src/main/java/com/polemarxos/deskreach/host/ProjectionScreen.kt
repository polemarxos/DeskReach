package com.polemarxos.deskreach.host

import android.content.Context
import android.graphics.PixelFormat
import android.graphics.Point
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.ImageReader
import android.media.projection.MediaProjection
import android.os.Handler
import android.os.HandlerThread
import android.view.Display
import com.polemarxos.deskreach.core.InputStep
import com.polemarxos.deskreach.core.Log
import com.polemarxos.deskreach.core.RawFrame
import com.polemarxos.deskreach.core.ScreenSource
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/** This phone's screen through Android's screen capture; touch goes to the accessibility service. */
class ProjectionScreen(context: Context, private val projection: MediaProjection) : ScreenSource {
    private val dm = context.getSystemService(DisplayManager::class.java)
    private val display = dm.getDisplay(Display.DEFAULT_DISPLAY)
    private val dpi = context.resources.displayMetrics.densityDpi
    private val thread = HandlerThread("capture").apply { start() }
    private val handler = Handler(thread.looper)
    private val lock = ReentrantLock()
    private val came = lock.newCondition()
    private var pic = RawFrame()
    private var has = false
    private var reader: ImageReader? = null
    private var vd: VirtualDisplay? = null
    @Volatile private var realW = 0
    @Volatile private var realH = 0
    private var closed = false

    private val watcher = object : DisplayManager.DisplayListener {
        override fun onDisplayAdded(id: Int) {}
        override fun onDisplayRemoved(id: Int) {}
        override fun onDisplayChanged(id: Int) { if (id == Display.DEFAULT_DISPLAY) fitDisplay() }
    }

    init {
        dm.registerDisplayListener(watcher, handler)
        handler.post { fitDisplay() }
    }

    /** Opens the capture, or follows the phone when it is turned. The longer side has at most 1600 pixels. */
    private fun fitDisplay() {
        if (closed) return
        val p = Point()
        @Suppress("DEPRECATION") display.getRealSize(p)
        if (p.x == realW && p.y == realH) return
        realW = p.x; realH = p.y
        val k = minOf(1f, 1600f / maxOf(p.x, p.y))
        val w = maxOf(16, (p.x * k / 16).toInt() * 16)
        val h = maxOf(16, (p.y * k / 16).toInt() * 16)
        try {
            val r = ImageReader.newInstance(w, h, PixelFormat.RGBA_8888, 3)
            r.setOnImageAvailableListener({ take(it) }, handler)
            val v = vd
            if (v == null) vd = projection.createVirtualDisplay("DeskReach", w, h, dpi, DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, r.surface, null, handler)
            else { v.resize(w, h, dpi); v.surface = r.surface }
            reader?.close()
            reader = r
        } catch (e: Exception) { Log.write("Screen capture failed", e) }
    }

    private fun take(r: ImageReader) {
        val im = try { r.acquireLatestImage() } catch (_: Exception) { null } ?: return
        im.use {
            val pl = it.planes[0]
            val b = pl.buffer.asIntBuffer()
            lock.withLock {
                pic.resize(it.width, it.height)
                for (y in 0 until it.height) { b.position(y * pl.rowStride / 4); b.get(pic.data, y * it.width, it.width) }
                has = true
                came.signalAll()
            }
        }
    }

    override fun capture(f: RawFrame): Boolean = lock.withLock {
        if (!has) came.await(1500, java.util.concurrent.TimeUnit.MILLISECONDS)
        if (!has) return false
        f.resize(pic.width, pic.height)
        System.arraycopy(pic.data, 0, f.data, 0, pic.data.size)
        true
    }

    override val canControl: Boolean get() = TouchService.instance != null
    override fun input(s: InputStep) { TouchService.instance?.input(s, realW, realH) }
    override fun releaseAll() { TouchService.instance?.release() }

    fun close() {
        dm.unregisterDisplayListener(watcher)
        handler.post {
            closed = true
            vd?.release()
            reader?.close()
            thread.quitSafely()
        }
    }
}
