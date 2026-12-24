package com.polemarxos.deskreach.core

import org.json.JSONObject
import java.io.Closeable
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

/**
 * The meeting point: an ntfy server where two devices swap a few encrypted messages to find each other. The topic and
 * the key come from the device's address. No screen, files, chat or voice goes through it.
 */
class Signaling(server: String?, id: String) : Closeable {
    companion object {
        const val DEFAULT_SERVER = "https://ntfy.sh"

        /** A clean http(s) address, or null. */
        fun normalizeServer(text: String?): String? {
            var t = (text ?: "").trim().trimEnd('/')
            if (t.isEmpty()) return null
            if (!t.contains("://")) t = "https://$t"
            return try {
                val u = URL(t)
                if (u.protocol !in listOf("http", "https") || u.host.isNullOrBlank() || u.query != null || u.userInfo != null) null else t
            } catch (_: Exception) { null }
        }

        fun httpGet(url: String, timeoutMs: Int = 15000): String {
            val c = URL(url).openConnection() as HttpURLConnection
            c.connectTimeout = timeoutMs
            c.readTimeout = timeoutMs
            try {
                if (c.responseCode !in 200..299) throw IOException("HTTP ${c.responseCode}")
                return c.inputStream.bufferedReader(Charsets.UTF_8).use { it.readText() }
            } finally { c.disconnect() }
        }
    }

    private val server = normalizeServer(server) ?: DEFAULT_SERVER
    private val keys = DeskId.signalKeys(id)
    @Volatile private var closed = false
    @Volatile private var conn: HttpURLConnection? = null
    private val opened = CountDownLatch(1)
    @Volatile var onMessage: ((JSONObject) -> Unit)? = null
    @Volatile var onOnline: ((Boolean) -> Unit)? = null

    fun publish(msg: JSONObject) {
        msg.put("ts", System.currentTimeMillis() / 1000)
        val c = URL("$server/${keys.first}").openConnection() as HttpURLConnection
        c.connectTimeout = 15000
        c.readTimeout = 15000
        c.requestMethod = "POST"
        c.doOutput = true
        c.setRequestProperty("Content-Type", "text/plain; charset=utf-8")
        try {
            c.outputStream.use { it.write(DeskId.seal(keys.second, msg.toString()).toByteArray()) }
            if (c.responseCode !in 200..299) throw IOException("HTTP ${c.responseCode}")
        } finally { c.disconnect() }
    }

    private fun parse(o: JSONObject): JSONObject? = try {
        if (Json.str(o, "event") != "message") null
        else DeskId.open(keys.second, Json.str(o, "message"))?.let { JSONObject(it) }
            ?.takeIf { Math.abs(System.currentTimeMillis() / 1000 - Json.int(it, "ts")) <= 900 }
    } catch (_: Exception) { null }

    /** Waits (5 s at most) until answers can be received. */
    fun awaitListening() { opened.await(5, TimeUnit.SECONDS) }

    fun startListening() {
        thread(isDaemon = true, name = "signal") {
            var since = "10s"
            while (!closed) {
                try {
                    val c = URL("$server/${keys.first}/json?since=$since").openConnection() as HttpURLConnection
                    conn = c
                    c.connectTimeout = 15000
                    c.readTimeout = 130000           // the server says something every 45 s
                    if (c.responseCode !in 200..299) throw IOException("HTTP ${c.responseCode}")
                    opened.countDown()
                    onOnline?.invoke(true)
                    c.inputStream.bufferedReader(Charsets.UTF_8).use { rd ->
                        while (!closed) {
                            val line = rd.readLine() ?: break
                            val o = try { JSONObject(line) } catch (_: Exception) { continue }
                            if (o.has("id")) since = Json.str(o, "id")
                            val m = parse(o) ?: continue
                            try { onMessage?.invoke(m) } catch (e: Exception) { Log.write("Meeting point message failed", e) }
                        }
                    }
                } catch (e: Exception) {
                    if (!closed) Log.write("Meeting point connection dropped", e)
                } finally {
                    conn?.disconnect()
                }
                if (!closed) onOnline?.invoke(false)
                var waited = 0
                while (!closed && waited < 3000) { Thread.sleep(100); waited += 100 }
            }
        }
    }

    override fun close() {
        closed = true
        thread(isDaemon = true) { try { conn?.disconnect() } catch (_: Exception) {} }
    }
}
