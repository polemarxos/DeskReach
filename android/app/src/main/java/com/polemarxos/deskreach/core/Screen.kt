package com.polemarxos.deskreach.core

import java.io.ByteArrayOutputStream
import java.io.IOException
import java.util.concurrent.Callable
import java.util.concurrent.Executors

/** Small pool for picture work. */
internal object Work {
    private val threads = Runtime.getRuntime().availableProcessors().coerceIn(2, 4)
    private val pool = Executors.newFixedThreadPool(threads) { r -> Thread(r, "picture").apply { isDaemon = true } }

    fun parallel(n: Int, body: (Int) -> Unit) {
        if (n <= 1) { if (n == 1) body(0); return }
        val next = java.util.concurrent.atomic.AtomicInteger()
        val jobs = List(minOf(threads, n)) { Callable { while (true) { val i = next.getAndIncrement(); if (i >= n) break; body(i) } } }
        for (f in pool.invokeAll(jobs)) f.get()
    }
}

/** One picture of a screen; pixels as they lie in memory on Android (R, G, B, A bytes). */
class RawFrame {
    var width = 0
    var height = 0
    var data = IntArray(0)
    fun resize(w: Int, h: Int) {
        if (w == width && h == height) return
        width = w; height = h
        data = IntArray(w * h)
    }
}

/** Brightness for every pixel, colour for every 2x2 block: what H.264 works with. BT.709, 0-255, as on Windows. */
class Nv12(w: Int, h: Int) {
    val width = (w + 1) and 1.inv()
    val height = (h + 1) and 1.inv()
    val y = ByteArray(width * height)
    val uv = ByteArray(width * height / 2)

    /** Takes over one part of a frame (x0 and y0 even). */
    fun from(f: RawFrame, x0: Int, y0: Int, w: Int, h: Int) {
        val x1 = minOf(x0 + w, f.width)
        val y1 = minOf(y0 + h, f.height)
        val d = f.data
        for (yy in y0 until y1) {
            var s = yy * f.width + x0
            var o = yy * width + x0
            for (x in x0 until x1) {
                val p = d[s++]
                y[o++] = (((p shr 16 and 255) * 4732 + (p shr 8 and 255) * 46871 + (p and 255) * 13933 + 32768) shr 16).toByte()
            }
            if (x1 and 1 == 1) y[o] = y[o - 1]
        }
        if (y1 and 1 == 1) System.arraycopy(y, (y1 - 1) * width + x0, y, y1 * width + x0, ((x1 + 1) and 1.inv()) - x0)
        var yy = y0
        while (yy < y1) {
            val a = yy * f.width
            val down = if (yy + 1 < f.height) f.width else 0
            var o = (yy shr 1) * width + x0
            var x = x0
            while (x < x1) {
                val r = if (x + 1 < f.width) 1 else 0
                val p = d[a + x]; val q = d[a + x + r]; val s = d[a + down + x]; val t = d[a + down + x + r]
                val rr = (p and 255) + (q and 255) + (s and 255) + (t and 255)
                val gg = (p shr 8 and 255) + (q shr 8 and 255) + (s shr 8 and 255) + (t shr 8 and 255)
                val bb = (p shr 16 and 255) + (q shr 16 and 255) + (s shr 16 and 255) + (t shr 16 and 255)
                uv[o++] = (((-7509 * rr - 25259 * gg + 32768 * bb + 131072) shr 18) + 128).coerceIn(0, 255).toByte()
                uv[o++] = (((32768 * rr - 29763 * gg - 3005 * bb + 131072) shr 18) + 128).coerceIn(0, 255).toByte()
                x += 2
            }
            yy += 2
        }
    }

    /** One part as normal ARGB pixels, into out from the start, w pixels per row. */
    fun toArgb(out: IntArray, x0: Int, y0: Int, w: Int, h: Int) {
        for (yy in 0 until h) {
            var o = yy * w
            val row = (y0 + yy) * width + x0
            val c = ((y0 + yy) shr 1) * width + x0
            for (x in 0 until w) {
                val l = ((y[row + x].toInt() and 255) shl 16) + 32768
                val k = c + (x and 1.inv())
                val u = (uv[k].toInt() and 255) - 128
                val v = (uv[k + 1].toInt() and 255) - 128
                val r = ((l + 103206 * v) shr 16).coerceIn(0, 255)
                val g = ((l - 12276 * u - 30679 * v) shr 16).coerceIn(0, 255)
                val b = ((l + 121609 * u) shr 16).coerceIn(0, 255)
                out[o++] = (255 shl 24) or (r shl 16) or (g shl 8) or b
            }
        }
    }
}

interface VideoEncoder {
    val width: Int
    val height: Int
    val hardware: Boolean
    val name: String
    /** Finished pictures as (frame number, data); usually this same one. */
    fun encode(p: Nv12, frameId: Int, bitrate: Int): List<Pair<Int, ByteArray>>
    fun close()
}

interface VideoDecoder {
    fun decode(data: ByteArray, frameId: Int): List<Pair<Int, Nv12>>
    fun close()
}

/** The app puts Android's codecs here; without them everything works with JPEG. */
object VideoCodecs {
    @Volatile var newEncoder: ((Int, Int) -> VideoEncoder?)? = null
    @Volatile var newDecoder: ((Int, Int) -> VideoDecoder)? = null
}

/** JPEG of one part of a frame. */
fun interface JpegEncoder {
    fun encode(f: RawFrame, x: Int, y: Int, w: Int, h: Int, quality: Int): ByteArray
}

private fun put16(b: ByteArray, o: Int, v: Int) { b[o] = v.toByte(); b[o + 1] = (v shr 8).toByte() }
private fun put32(b: ByteArray, o: Int, v: Int) { put16(b, o, v); put16(b, o + 2, v shr 16) }
private fun get16(b: ByteArray, o: Int) = (b[o].toInt() and 255) or ((b[o + 1].toInt() and 255) shl 8)
private fun get32(b: ByteArray, o: Int) = get16(b, o) or (get16(b, o + 2) shl 16)

/**
 * Sends only what changed, like the Windows app: small changes as JPEG, large movement as one H.264 stream with a map
 * of the tiles each picture is for, and tiles that have been still for a moment again in high quality.
 */
class ScreenEncoder(private val jpeg: JpegEncoder) {
    companion object {
        const val TILE = 64
        private const val SHARP = 95
        private const val SETTLE_MS = 350
        private const val REFINE_PER_FRAME = 96
        private const val VIDEO_CHUNK = 48 * 1024
    }

    private var w = 0
    private var h = 0
    private var cols = 0
    private var rows = 0
    private var prev = IntArray(0)
    private var state = ByteArray(0)          // 0 same, 1 send now, 2 make sharp
    private var rough = BooleanArray(0)
    private var changedAt = LongArray(0)
    private var nv12: Nv12? = null
    private var nv12Old = BooleanArray(0)
    private var all = true
    private var lastVideo = Long.MIN_VALUE / 2
    private val maps = HashMap<Int, ByteArray>()
    /** null = JPEG only. The owner closes it. */
    var video: VideoEncoder? = null
    var videoBitrate = 8_000_000

    fun reset() { all = true }
    fun videoActive(now: Long) = video != null && now - lastVideo < 1000
    val hasRoughTiles: Boolean get() = rough.any { it }

    fun encode(f: RawFrame, frameId: Int, quality: Int, now: Long): List<ByteArray> {
        if (f.width != w || f.height != h) {
            w = f.width; h = f.height
            cols = (w + TILE - 1) / TILE; rows = (h + TILE - 1) / TILE
            prev = IntArray(w * h)
            state = ByteArray(cols * rows); rough = BooleanArray(cols * rows); changedAt = LongArray(cols * rows)
            nv12Old = BooleanArray(cols * rows) { true }
            nv12 = null
            all = true
        }
        val everything = all
        all = false
        Work.parallel(rows) { compareRow(f.data, it, everything, now) }

        var moving = 0
        for (i in state.indices) if (state[i].toInt() == 1) { moving++; nv12Old[i] = true }
        val result = ArrayList<ByteArray>()
        val v = video
        if (v != null && moving >= maxOf(3, state.size / (if (now - lastVideo < 500) 50 else 14)) && v.width == w && v.height == h) encodeVideo(v, f, frameId, now, result)

        var budget = REFINE_PER_FRAME
        for (i in state.indices) if (state[i].toInt() == 2) {
            if (budget > 0) { budget--; rough[i] = false } else state[i] = 0
        }
        class R(val x: Int, val y: Int, val w: Int, val h: Int, val sharp: Boolean)
        val rects = ArrayList<R>()
        for (ty in 0 until rows) for (tx in 0 until cols) {
            val s = state[ty * cols + tx]
            if (s.toInt() == 0) continue
            var nx = 1
            while (nx < 8 && tx + nx < cols && state[ty * cols + tx + nx] == s) nx++
            var ny = 1
            while (ny < 4 && ty + ny < rows && (0 until nx).all { state[(ty + ny) * cols + tx + it] == s }) ny++
            for (yy in ty until ty + ny) for (xx in tx until tx + nx) state[yy * cols + xx] = 0
            rects.add(R(tx * TILE, ty * TILE, minOf(nx * TILE, w - tx * TILE), minOf(ny * TILE, h - ty * TILE), s.toInt() == 2))
        }
        val out = arrayOfNulls<ByteArray>(rects.size)
        Work.parallel(rects.size) { i ->
            val r = rects[i]
            val pic = jpeg.encode(f, r.x, r.y, r.w, r.h, if (r.sharp) SHARP else quality)
            val m = ByteArray(16 + pic.size)
            put32(m, 0, frameId)
            m[5] = if (r.sharp) 1 else 0
            put16(m, 6, w); put16(m, 8, h); put16(m, 10, r.x); put16(m, 12, r.y)
            System.arraycopy(pic, 0, m, 16, pic.size)
            out[i] = m
        }
        for (m in out) result.add(m!!)
        if (result.isNotEmpty()) result.last()[4] = 1
        return result
    }

    private fun encodeVideo(v: VideoEncoder, f: RawFrame, frameId: Int, now: Long, result: MutableList<ByteArray>) {
        val n = nv12 ?: Nv12(w, h).also { nv12 = it }
        Work.parallel(rows) { ty ->
            for (tx in 0 until cols) {
                val i = ty * cols + tx
                if (nv12Old[i]) { n.from(f, tx * TILE, ty * TILE, TILE, TILE); nv12Old[i] = false }
            }
        }
        val map = ByteArray((state.size + 7) / 8)
        for (i in state.indices) if (state[i].toInt() == 1) map[i shr 3] = (map[i shr 3].toInt() or (1 shl (i and 7))).toByte()
        val done = try {
            v.encode(n, frameId, videoBitrate)
        } catch (e: Exception) {
            Log.write("H.264 encoding failed, going on with JPEG", e)
            video = null
            return              // the tiles are still marked: they go out as JPEG now
        }
        lastVideo = now
        maps[frameId] = map
        for (i in state.indices) if (state[i].toInt() == 1) { state[i] = 0; rough[i] = true }
        for ((id, data) in done) {
            val m = maps.remove(id) ?: continue
            val body = ByteArray(4 + m.size + data.size)
            put32(body, 0, id)
            System.arraycopy(m, 0, body, 4, m.size)
            System.arraycopy(data, 0, body, 4 + m.size, data.size)
            val count = (body.size + VIDEO_CHUNK - 1) / VIDEO_CHUNK
            for (c in 0 until count) {
                val len = minOf(VIDEO_CHUNK, body.size - c * VIDEO_CHUNK)
                val msg = ByteArray(16 + len)
                put32(msg, 0, frameId)
                msg[5] = 2
                put16(msg, 6, w); put16(msg, 8, h); put16(msg, 10, c); put16(msg, 12, count)
                System.arraycopy(body, c * VIDEO_CHUNK, msg, 16, len)
                result.add(msg)
            }
        }
        if (maps.size > 30) maps.clear()
    }

    private fun compareRow(cur: IntArray, ty: Int, everything: Boolean, now: Long) {
        val y0 = ty * TILE
        val y1 = minOf(h, y0 + TILE)
        for (tx in 0 until cols) {
            val i = ty * cols + tx
            val x0 = tx * TILE
            val n = minOf(TILE, w - x0)
            var changed = everything
            var y = y0
            while (!changed && y < y1) {
                val o = y * w + x0
                for (k in o until o + n) if (cur[k] != prev[k]) { changed = true; break }
                y++
            }
            if (changed) {
                for (yy in y0 until y1) System.arraycopy(cur, yy * w + x0, prev, yy * w + x0, n)
                state[i] = 1
                rough[i] = true
                changedAt[i] = now
            } else state[i] = if (rough[i] && now - changedAt[i] >= SETTLE_MS) 2 else 0
        }
    }
}

/** Where the viewer's picture is put together (a Bitmap in the app). */
interface FrameSink {
    fun resize(w: Int, h: Int)
    /** Draws a JPEG at x, y; its size as (width, height). */
    fun jpeg(data: ByteArray, off: Int, x: Int, y: Int, maxW: Int, maxH: Int): Pair<Int, Int>
    fun pixels(argb: IntArray, x: Int, y: Int, w: Int, h: Int)
}

class VideoFailedException(cause: Throwable) : Exception("H.264 decoding failed: ${cause.message}", cause)

/** Rebuilds the other screen from the messages. */
class ScreenDecoder(private val sink: FrameSink) {
    @Volatile var width = 0; private set
    @Volatile var height = 0; private set
    private var decoder: VideoDecoder? = null
    private var decoderFor = 0
    private var videoClosed = false
    private val gate = Any()
    private var tileFrame = IntArray(0)
    private val chunks = ByteArrayOutputStream()
    private var nextChunk = 0
    private val maps = HashMap<Int, ByteArray>()

    data class Update(val frameId: Int, val isLast: Boolean, val drawn: Boolean, val sizeChanged: Boolean)

    fun apply(m: ByteArray): Update {
        if (m.size < 20) throw IOException("Bad screen message")
        val id = get32(m, 0)
        val last = m[4].toInt() == 1
        val sw = get16(m, 6); val sh = get16(m, 8); val x = get16(m, 10); val y = get16(m, 12)
        if (sw < 1 || sh < 1 || sw > 8192 || sh > 8192) throw IOException("Bad screen size")
        if (m[5].toInt() == 2) return video(m, id, last, sw, sh, x, y)
        val sized = sizeTo(sw, sh)
        if (x >= sw || y >= sh) throw IOException("Screen picture outside the screen")
        val (w, h) = sink.jpeg(m, 16, x, y, sw - x, sh - y)
        val cols = (sw + 63) / 64
        for (ty in y / 64..(y + h - 1) / 64) for (tx in x / 64..(x + w - 1) / 64) tileFrame[ty * cols + tx] = id
        return Update(id, last, true, sized)
    }

    private fun sizeTo(w: Int, h: Int): Boolean {
        if (w == width && h == height) return false
        sink.resize(w, h)
        width = w; height = h
        tileFrame = IntArray(((w + 63) / 64) * ((h + 63) / 64))
        return true
    }

    private fun video(m: ByteArray, id: Int, last: Boolean, w: Int, h: Int, index: Int, count: Int): Update {
        if (index == 0) { chunks.reset(); nextChunk = 0 }
        if (index != nextChunk || chunks.size() + m.size > 16 * 1024 * 1024) throw IOException("Bad video message")
        nextChunk++
        chunks.write(m, 16, m.size - 16)
        if (index < count - 1) return Update(id, last, false, false)
        val all = chunks.toByteArray()
        val cols = (w + 63) / 64
        val rows = (h + 63) / 64
        val mapLen = (cols * rows + 7) / 8
        if (all.size <= 4 + mapLen) throw IOException("Bad video message")
        val picId = get32(all, 0)
        maps[picId] = all.copyOfRange(4, 4 + mapLen)
        val got = try {
            synchronized(gate) {
                if (videoClosed) return Update(id, last, false, false)
                if (decoder == null || decoderFor != (w shl 16 or h)) {
                    decoder?.close()
                    decoder = null
                    decoder = VideoCodecs.newDecoder!!(w, h)
                    decoderFor = w shl 16 or h
                }
                decoder!!.decode(all.copyOfRange(4 + mapLen, all.size), picId)
            }
        } catch (e: Exception) {
            closeVideo()
            throw VideoFailedException(e)
        }
        val sized = sizeTo(w, h)
        var drawn = false
        for ((frame, pic) in got) {
            val map = maps.remove(frame) ?: continue
            if (map.size != mapLen || pic.width < w || pic.height < h) continue
            // a decoder that lags must not put an old picture over a newer sharp tile
            val todo = (0 until cols * rows).filter { map[it shr 3].toInt() and (1 shl (it and 7)) != 0 && tileFrame[it] <= frame }
            // whole runs at once: fewer, larger writes
            val runs = ArrayList<IntArray>()
            for (i in todo) {
                tileFrame[i] = frame
                val r = runs.lastOrNull()
                if (r != null && r[0] + r[1] == i && r[0] / cols == i / cols) r[1]++ else runs.add(intArrayOf(i, 1))
            }
            Work.parallel(runs.size) { n ->
                val (first, len) = runs[n]
                val x = first % cols * 64
                val y = first / cols * 64
                val rw = minOf(len * 64, w - x)
                val rh = minOf(64, h - y)
                val px = IntArray(rw * rh)
                pic.toArgb(px, x, y, rw, rh)
                sink.pixels(px, x, y, rw, rh)
            }
            drawn = drawn || runs.isNotEmpty()
        }
        if (maps.size > 30) maps.clear()
        return Update(id, last, drawn, sized)
    }

    fun closeVideo() = synchronized(gate) {
        videoClosed = true
        decoder?.close()
        decoder = null
    }
}

/** Quality and bit rate from how long the other side takes to confirm each picture. */
class QualityControl {
    private var q = 62.0
    private var rate = 6_000_000.0
    var mode = 0                // 0 automatic, 1 sharper, 2 faster
    val quality: Int get() = when (mode) { 1 -> maxOf(75.0, q); 2 -> minOf(42.0, q); else -> q }.toInt()

    fun bitrate(pixels: Long): Int {
        val top = (20_000_000.0 * pixels / 2_073_600).coerceIn(6_000_000.0, 40_000_000.0)
        var r = minOf(top, rate)
        if (mode == 1) r = maxOf(r, top / 2)
        if (mode == 2) r = minOf(r, 3_000_000.0)
        return r.toInt()
    }

    fun confirmed(ms: Long) {
        if (ms > 260) { q = maxOf(28.0, q - 5); rate = maxOf(700_000.0, rate * 0.85) }
        else if (ms < 130) { q = minOf(82.0, q + 1.5); rate = minOf(40_000_000.0, rate * 1.05) }
    }
}
