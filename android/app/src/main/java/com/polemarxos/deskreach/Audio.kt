package com.polemarxos.deskreach

import android.annotation.SuppressLint
import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.AudioTrack
import android.media.MediaRecorder
import com.polemarxos.deskreach.core.Log
import io.github.jaredmdobson.concentus.OpusDecoder
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

/** G.711 μ-law, the same as on Windows. */
object MuLaw {
    fun encode(sample: Short): Byte {
        var s = sample.toInt()
        val sign = (s shr 8) and 0x80
        if (sign != 0) s = -s
        s = minOf(s, 32635) + 0x84
        var exponent = 7
        var mask = 0x4000
        while ((s and mask) == 0 && exponent > 0) { exponent--; mask = mask shr 1 }
        return (sign or (exponent shl 4) or ((s shr (exponent + 3)) and 0x0F)).inv().toByte()
    }

    private val table = ShortArray(256) { i ->
        val u = i.inv() and 0xFF
        val s = ((((u and 0x0F) shl 3) + 0x84) shl ((u shr 4) and 7)) - 0x84
        (if (u and 0x80 != 0) -s else s).toShort()
    }
    fun decode(b: Byte): Short = table[b.toInt() and 0xFF]
}

/** Voice (16 kHz, only while the microphone button is on) and the sound of a PC (Opus, 48 kHz stereo). */
class AudioHub(private val sendVoice: (ByteArray) -> Unit) {
    @Volatile var micOn = false; private set
    private val voice = Player(16000, AudioFormat.CHANNEL_OUT_MONO, AudioAttributes.CONTENT_TYPE_SPEECH)
    private val sound = Player(48000, AudioFormat.CHANNEL_OUT_STEREO, AudioAttributes.CONTENT_TYPE_MUSIC)
    private var opus: OpusDecoder? = null

    /** False when the microphone can't be used. Needs the RECORD_AUDIO permission. */
    @SuppressLint("MissingPermission")
    fun setMic(v: Boolean): Boolean {
        if (v == micOn) return true
        if (!v) { micOn = false; return true }
        val min = AudioRecord.getMinBufferSize(16000, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        val r = try {
            AudioRecord(MediaRecorder.AudioSource.VOICE_COMMUNICATION, 16000, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, maxOf(min, 5120))
                .also { if (it.state != AudioRecord.STATE_INITIALIZED) { it.release(); return false }; it.startRecording() }
        } catch (e: Exception) { Log.write("Microphone failed", e); return false }
        micOn = true
        thread(isDaemon = true, name = "mic") {
            val pcm = ShortArray(640)          // 40 ms
            while (micOn) {
                val n = r.read(pcm, 0, pcm.size)
                if (n <= 0) break
                sendVoice(ByteArray(n) { MuLaw.encode(pcm[it]) })
            }
            micOn = false
            try { r.stop() } catch (_: Exception) {}
            r.release()
        }
        return true
    }

    fun playVoice(d: ByteArray) { if (d.size <= 8000) voice.play(ShortArray(d.size) { MuLaw.decode(d[it]) }) }

    fun playSound(d: ByteArray) {
        try {
            val dec = opus ?: OpusDecoder(48000, 2).also { opus = it }
            val pcm = ShortArray(960 * 2)
            val n = dec.decode(d, 0, d.size, pcm, 0, 960, false)
            if (n > 0) sound.play(if (n == 960) pcm else pcm.copyOf(n * 2))
        } catch (_: Exception) {}          // one bad packet
    }

    fun close() { micOn = false; voice.close(); sound.close() }

    /** Plays packets as they come; when more than half a second waits, the rest is dropped. */
    private class Player(private val rate: Int, private val channels: Int, private val type: Int) {
        private val q = LinkedBlockingQueue<ShortArray>()
        @Volatile private var closed = false
        private var started = false

        @Synchronized fun play(s: ShortArray) {
            if (closed) return
            if (q.size > 25) q.clear()
            q.add(s)
            if (started) return
            started = true
            thread(isDaemon = true, name = "sound") {
                val min = AudioTrack.getMinBufferSize(rate, channels, AudioFormat.ENCODING_PCM_16BIT)
                val t = try {
                    AudioTrack.Builder()
                        .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).setContentType(type).build())
                        .setAudioFormat(AudioFormat.Builder().setSampleRate(rate).setChannelMask(channels).setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
                        .setBufferSizeInBytes(min * 2).build()
                } catch (e: Exception) { Log.write("No sound output", e); return@thread }
                t.play()
                while (!closed) q.poll(200, TimeUnit.MILLISECONDS)?.let { t.write(it, 0, it.size) }
                t.release()
            }
        }
        fun close() { closed = true }
    }
}
