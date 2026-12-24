package com.polemarxos.deskreach.core

import org.json.JSONObject
import java.util.Base64
import kotlin.concurrent.thread

/** How the viewer asks to be let in: "ask", "password" or "ticket". */
class Credential(val how: String, val password: String = "", val ticket: ByteArray? = null)

/** The helper's side of a connection. */
class ViewerSession private constructor(val peer: PeerConnection, granted: JSONObject, sink: FrameSink) {
    interface Listener {
        fun onPicture(u: ScreenDecoder.Update) {}
        /** "screens", "cur", "blocked", "comp", "codec", "bye". */
        fun onNotice(m: JSONObject) {}
        /** Files, clipboard, chat, voice and sound. */
        fun onCompanion(kind: Int, data: ByteArray, json: JSONObject?) {}
        fun onClosed(reason: String) {}
    }

    val permissions = Json.int(granted, "perm").toInt()
    /** The other PC has admin support (administrator windows, Ctrl+Alt+Del, restart). */
    val admin = Json.bool(granted, "admin")
    /** The other device is a phone or tablet. */
    val isPhone = Json.str(granted, "platform") == "android"
    @Volatile var companion = Json.bool(granted, "comp"); private set
    val ticket: ByteArray? = Json.str(granted, "ticket").takeIf { it != "" }?.let { Base64.getDecoder().decode(it) }
    val decoder = ScreenDecoder(sink)
    @Volatile var screens: List<JSONObject> = emptyList(); private set
    @Volatile var currentScreen = 0; private set
    @Volatile var pingMs = 0L; private set
    @Volatile var codec = "JPEG"; private set
    @Volatile var goodbye = ""; private set
    @Volatile var listener: Listener? = null

    val mayControl get() = permissions and Permission.CONTROL != 0

    companion object {
        /**
         * Signs in on a fresh connection. [credential] gets (password possible, reason of the last refusal, seconds to
         * wait) and returns what to try, or null to give up. Blocking.
         */
        fun signIn(peer: PeerConnection, sink: FrameSink, useVideo: Boolean, progress: (String) -> Unit, credential: (Boolean, String, Int) -> Credential?): ViewerSession {
            var last = ""
            try {
                while (true) {
                    val a = peer.readJson()
                    if (Json.str(a, "t") != "auth") throw java.io.IOException("Unexpected message")
                    val c = credential(Json.bool(a, "pw"), last, Json.int(a, "wait").toInt()) ?: throw InterruptedException()
                    val q = Json.msg("access").put("how", c.how)
                    if (c.how == "password") {
                        val text = java.text.Normalizer.normalize(c.password, java.text.Normalizer.Form.NFC)
                        q.put("key", Base64.getEncoder().encodeToString(Crypto.pbkdf2(text.toByteArray(), Base64.getDecoder().decode(Json.str(a, "salt")), 200_000, 32)))
                    } else if (c.how == "ticket") q.put("key", Base64.getEncoder().encodeToString(c.ticket!!))
                    peer.writeJson(q)
                    var r = peer.readJson()
                    while (Json.str(r, "t") == "asking") { progress("asking"); r = peer.readJson() }
                    if (Json.str(r, "t") == "granted") {
                        peer.writeJson(Json.msg("ready").put("h264", useVideo && VideoCodecs.newDecoder != null))
                        return ViewerSession(peer, r, sink)
                    }
                    last = Json.str(r, "why")
                    if (!Json.bool(r, "again")) throw ConnectException(last, "The other device didn't let you in ($last).")
                }
            } catch (e: ConnectException) {
                peer.close("not let in"); throw e
            } catch (e: InterruptedException) {
                peer.close("cancelled"); throw e
            } catch (e: Exception) {
                peer.close("sign-in failed"); throw ConnectException("lost", "The connection was lost: ${e.message}", e)
            }
        }
    }

    /** Call after the listener is set. */
    fun start() {
        peer.listener = object : PeerConnection.Listener {
            override fun onReceived(kind: Int, data: ByteArray) = received(kind, data)
            override fun onClosed(reason: String) {
                decoder.closeVideo()
                listener?.onClosed(reason)
            }
        }
        peer.start()
        thread(isDaemon = true, name = "ping") {
            while (!peer.isClosed) {
                peer.sendJson(Json.msg("ping").put("c", System.nanoTime() / 1_000_000))
                Thread.sleep(2000)
            }
        }
    }

    private fun received(kind: Int, data: ByteArray) {
        if (kind == Kind.VIDEO) {
            val u = try { decoder.apply(data) } catch (e: VideoFailedException) {
                Log.write("Asking for JPEG", e.cause)
                setVideo(false)
                ScreenDecoder.Update((data[0].toInt() and 255) or ((data[1].toInt() and 255) shl 8) or ((data[2].toInt() and 255) shl 16) or (data[3].toInt() shl 24), data[4].toInt() == 1, false, false)
            }
            if (u.isLast) peer.sendJson(Json.msg("ack").put("f", u.frameId))
            if (u.drawn) listener?.onPicture(u)
            return
        }
        val m = if (kind == Kind.JSON) JSONObject(String(data, Charsets.UTF_8)) else null
        val type = Json.str(m, "t")
        if (neededPermission(kind, type) != null) { listener?.onCompanion(kind, data, m); return }
        when (type) {
            "pong" -> pingMs = System.nanoTime() / 1_000_000 - Json.int(m, "c")
            "screens" -> {
                val a = m!!.optJSONArray("list")
                screens = (0 until (a?.length() ?: 0)).mapNotNull { a!!.optJSONObject(it) }
                currentScreen = Json.int(m, "n").toInt()
                listener?.onNotice(m)
            }
            "codec" -> { codec = if (Json.bool(m, "h264")) (if (Json.bool(m, "gpu")) "H.264 GPU" else "H.264") else "JPEG"; listener?.onNotice(m!!) }
            "comp" -> { companion = Json.bool(m, "v"); listener?.onNotice(m!!) }
            "bye" -> { goodbye = Json.str(m, "why"); listener?.onNotice(m!!); peer.close("the other side said goodbye") }
            "cur", "blocked" -> listener?.onNotice(m!!)
        }
    }

    fun input(s: InputStep) { if (mayControl) peer.send(Kind.INPUT, s.bytes()) }
    fun command(name: String, value: Any = 0, field: String = "v") = peer.sendJson(Json.msg(name).put(field, value))
    fun setVideo(v: Boolean) = command("h264", v)

    /** Leaves for good: the ticket to come back ends too. */
    fun leave() {
        peer.sendJson(Json.msg("bye"))
        peer.closeSoon("you disconnected", 3000)
    }
}
