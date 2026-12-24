package com.polemarxos.deskreach

import android.graphics.Bitmap
import android.media.Image
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaFormat
import android.os.Build
import android.os.Bundle
import com.polemarxos.deskreach.core.JpegEncoder
import com.polemarxos.deskreach.core.Nv12
import com.polemarxos.deskreach.core.RawFrame
import com.polemarxos.deskreach.core.VideoDecoder
import com.polemarxos.deskreach.core.VideoEncoder
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.nio.IntBuffer

private const val AVC = MediaFormat.MIMETYPE_VIDEO_AVC

/** The phone's own H.264 decoder. */
class AndroidDecoder(private val w: Int, private val h: Int) : VideoDecoder {
    private val codec = MediaCodec.createDecoderByType(AVC)
    private val pool = Array(3) { Nv12(w, h) }
    private var turn = 0
    private var lags = false
    private var row = ByteArray(0)
    private var rowV = ByteArray(0)

    init {
        try {
            val f = MediaFormat.createVideoFormat(AVC, pool[0].width, pool[0].height)
            f.setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Flexible)
            f.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, maxOf(1 shl 20, w * h))
            f.setInteger(MediaFormat.KEY_PRIORITY, 0)
            if (Build.VERSION.SDK_INT >= 30 && codec.codecInfo.getCapabilitiesForType(AVC).isFeatureSupported(MediaCodecInfo.CodecCapabilities.FEATURE_LowLatency))
                f.setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            codec.configure(f, null, null, 0)
            codec.start()
        } catch (e: Exception) {
            codec.release()
            throw e
        }
    }

    override fun decode(data: ByteArray, frameId: Int): List<Pair<Int, Nv12>> {
        val out = ArrayList<Pair<Int, Nv12>>()
        var i = codec.dequeueInputBuffer(20_000)
        var tries = 0
        while (i < 0) {
            if (tries++ > 25) throw IOException("The decoder doesn't answer.")
            drain(out, 0)
            i = codec.dequeueInputBuffer(20_000)
        }
        val b = codec.getInputBuffer(i)!!
        b.clear()
        if (data.size > b.capacity()) throw IOException("Picture too large for the decoder")
        b.put(data)
        codec.queueInputBuffer(i, 0, data.size, frameId.toLong(), 0)
        // most give this same picture back in a few ms; one that waits for the next is not waited for long
        val end = System.nanoTime() + (if (lags) 4_000_000 else 80_000_000)
        while (out.none { it.first == frameId }) {
            val left = (end - System.nanoTime()) / 1000
            if (left <= 0) { lags = true; break }
            drain(out, minOf(left, 10_000))
        }
        return out
    }

    private fun drain(out: MutableList<Pair<Int, Nv12>>, waitUs: Long) {
        val info = MediaCodec.BufferInfo()
        while (true) {
            val i = codec.dequeueOutputBuffer(info, waitUs)
            if (i < 0) { if (i == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) continue; return }
            try {
                if (info.size > 0) codec.getOutputImage(i)?.use { im ->
                    val p = pool[turn++ % pool.size]
                    copy(im, p)
                    out.add(info.presentationTimeUs.toInt() to p)
                }
            } finally { codec.releaseOutputBuffer(i, false) }
            if (out.isNotEmpty()) return
        }
    }

    private fun copy(im: Image, p: Nv12) {
        val y = im.planes[0]
        for (r in 0 until p.height) { y.buffer.position(r * y.rowStride); y.buffer.get(p.y, r * p.width, p.width) }
        val u = im.planes[1]
        val v = im.planes[2]
        val need = (p.width / 2 - 1) * u.pixelStride + 1
        if (row.size < need) { row = ByteArray(need); rowV = ByteArray(need) }
        val s = u.pixelStride
        for (r in 0 until p.height / 2) {
            u.buffer.position(r * u.rowStride); u.buffer.get(row, 0, need)
            v.buffer.position(r * v.rowStride); v.buffer.get(rowV, 0, need)
            var o = r * p.width
            var k = 0
            while (k < need) { p.uv[o] = row[k]; p.uv[o + 1] = rowV[k]; o += 2; k += s }
        }
    }

    override fun close() {
        try { codec.stop() } catch (_: Exception) {}
        codec.release()
    }
}

/** The phone's own H.264 encoder, for showing this phone's screen. */
class AndroidEncoder private constructor(override val width: Int, override val height: Int) : VideoEncoder {
    private val codec = MediaCodec.createEncoderByType(AVC)
    override val name: String = codec.name
    override val hardware: Boolean = Build.VERSION.SDK_INT < 29 || codec.codecInfo.isHardwareAccelerated
    private var head = ByteArray(0)
    private var rate = 6_000_000
    private val start = System.nanoTime()
    private var lastUs = -1L
    private val ids = HashMap<Long, Int>()
    private var lags = false

    companion object {
        fun create(w: Int, h: Int): VideoEncoder? = if (w < 128 || h < 128 || w % 2 != 0 || h % 2 != 0) null else AndroidEncoder(w, h)
    }

    init {
        try {
            val f = MediaFormat.createVideoFormat(AVC, width, height)
            f.setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Flexible)
            f.setInteger(MediaFormat.KEY_BIT_RATE, rate)
            f.setInteger(MediaFormat.KEY_FRAME_RATE, 30)
            f.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 60)
            f.setInteger(MediaFormat.KEY_PRIORITY, 0)
            f.setInteger(MediaFormat.KEY_LATENCY, 1)
            if (codec.codecInfo.getCapabilitiesForType(AVC).encoderCapabilities.isBitrateModeSupported(MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR))
                f.setInteger(MediaFormat.KEY_BITRATE_MODE, MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR)
            codec.configure(f, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
            codec.start()
        } catch (e: Exception) {
            codec.release()
            throw e
        }
    }

    override fun encode(p: Nv12, frameId: Int, bitrate: Int): List<Pair<Int, ByteArray>> {
        if (Math.abs(bitrate - rate) > rate / 10) {
            rate = bitrate
            codec.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE, bitrate) })
        }
        val out = ArrayList<Pair<Int, ByteArray>>()
        var i = codec.dequeueInputBuffer(20_000)
        var tries = 0
        while (i < 0) {
            if (tries++ > 25) throw IOException("The encoder doesn't answer.")
            drain(out, 0)
            i = codec.dequeueInputBuffer(20_000)
        }
        val im = codec.getInputImage(i) ?: throw IOException("The encoder takes no pictures")
        val y = im.planes[0]
        for (r in 0 until height) { y.buffer.position(r * y.rowStride); y.buffer.put(p.y, r * p.width, width) }
        for (c in 0..1) {
            val pl = im.planes[1 + c]
            val n = (width / 2 - 1) * pl.pixelStride + 1
            val row = ByteArray(n)
            for (r in 0 until height / 2) {
                // the two colours may share the buffer: keep what lies between
                pl.buffer.position(r * pl.rowStride); pl.buffer.get(row, 0, n)
                var o = r * p.width + c
                var k = 0
                while (k < n) { row[k] = p.uv[o]; o += 2; k += pl.pixelStride }
                pl.buffer.position(r * pl.rowStride); pl.buffer.put(row, 0, n)
            }
        }
        val us = maxOf(lastUs + 1000, (System.nanoTime() - start) / 1000)
        lastUs = us
        if (ids.size > 60) ids.clear()
        ids[us] = frameId
        codec.queueInputBuffer(i, 0, width * height * 3 / 2, us, 0)
        val end = System.nanoTime() + (if (lags) 6_000_000 else 100_000_000)
        while (out.none { it.first == frameId }) {
            val left = (end - System.nanoTime()) / 1000
            if (left <= 0) { lags = true; break }
            drain(out, minOf(left, 10_000))
        }
        return out
    }

    private fun drain(out: MutableList<Pair<Int, ByteArray>>, waitUs: Long) {
        val info = MediaCodec.BufferInfo()
        while (true) {
            val i = codec.dequeueOutputBuffer(info, waitUs)
            if (i < 0) { if (i == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) continue; return }
            val b = codec.getOutputBuffer(i)!!
            b.position(info.offset)
            b.limit(info.offset + info.size)
            val d = ByteArray(info.size)
            b.get(d)
            codec.releaseOutputBuffer(i, false)
            if (info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0) { head = d; continue }
            val id = ids.remove(info.presentationTimeUs) ?: continue
            out.add(id to (if (info.flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0) head + d else d))
            return
        }
    }

    override fun close() {
        try { codec.stop() } catch (_: Exception) {}
        codec.release()
    }
}

object AndroidJpeg : JpegEncoder {
    override fun encode(f: RawFrame, x: Int, y: Int, w: Int, h: Int, quality: Int): ByteArray {
        val px = IntArray(w * h)
        for (r in 0 until h) System.arraycopy(f.data, (y + r) * f.width + x, px, r * w, w)
        val b = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
        b.setHasAlpha(false)
        b.copyPixelsFromBuffer(IntBuffer.wrap(px))
        val o = ByteArrayOutputStream(16 * 1024)
        b.compress(Bitmap.CompressFormat.JPEG, quality, o)
        b.recycle()
        return o.toByteArray()
    }
}
