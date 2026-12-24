package com.polemarxos.deskreach.core

import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.util.Base64
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Semaphore
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread

/** This phone's screen and touch. */
interface ScreenSource {
    /** Puts the newest picture into the frame. False when there is none yet or the screen can't be shown. */
    fun capture(f: RawFrame): Boolean
    fun input(s: InputStep)
    /** Lets go of a finger that is still down. */
    fun releaseAll()
    /** Touch control is on (accessibility service). */
    val canControl: Boolean
}

/**
 * The side that is helped. A phone has no permanent password: someone presses Allow, and Android asks once more about
 * the screen. The same person can come back for a minute after a dropped line.
 */
class HostEngine(private val me: Identity, private val name: String, private val jpeg: JpegEncoder, private val host: Host) {
    interface Host {
        /** Blocking: the permissions that were given, or null when refused. [cancelled] turns true when the other side gives up. */
        fun ask(name: String, id: String, cancelled: () -> Boolean): Int?
        /** The screen, ready to be read (after Allow). Null = Android's own question was refused. */
        fun openScreen(): ScreenSource?
        fun onOnline(v: Boolean)
        fun onSession(s: HostSession?)
        /** A message that is allowed for this person. */
        fun onCompanion(kind: Int, data: ByteArray, json: JSONObject?)
    }

    private val joins = ConcurrentHashMap<String, AtomicReference<PathRace?>>()
    private val pending = Semaphore(8)
    private val asking = AtomicBoolean(false)
    private val refusals = ArrayDeque<Long>()
    private var quietUntil = 0L
    private var signal: Signaling? = null
    @Volatile private var closed = false
    @Volatile var session: HostSession? = null; private set
    val id: String get() = me.id

    // the ticket to come back
    private var ticketHash: ByteArray? = null
    private var ticketPeer = ""
    private var ticketPerm = 0
    @Volatile var ticketUntil = 0L; private set

    private fun now() = System.nanoTime() / 1_000_000

    fun start(server: String?) {
        val s = Signaling(server, me.id)
        s.onMessage = { onSignal(s, it) }
        s.onOnline = { host.onOnline(it) }
        signal = s
        s.startListening()
    }

    private fun onSignal(s: Signaling, m: JSONObject) {
        if (Json.str(m, "k") != "join") return
        val j = Json.str(m, "j")
        if (j.length !in 8..40) return
        joins[j]?.let { it.get()?.addTargets(Endpoints.parse(m.opt("c")), Endpoints.parse(m.opt("u"))); return }
        if (joins.size >= 6) return
        val slot = AtomicReference<PathRace?>(null)
        if (joins.putIfAbsent(j, slot) != null) return
        thread(isDaemon = true, name = "answer") { answer(s, j, slot, m) }
    }

    private fun answer(s: Signaling, j: String, slot: AtomicReference<PathRace?>, m: JSONObject) {
        val end = now() + 45_000
        val cancelled = { closed || now() > end }
        var mine: Endpoints? = null
        val used = AtomicInteger()
        try {
            val e = Endpoints.open(cancelled)
            mine = e
            val race = PathRace(e, j, 'H', cancelled) { l ->
                used.incrementAndGet()
                thread(isDaemon = true, name = "sign-in") { accept(l) }
            }
            slot.set(race)
            val tell = { tcp: List<String> -> s.publish(JSONObject().put("k", "here").put("j", j).put("c", Json.array(tcp)).put("u", Json.array(e.udp))) }
            tell(e.tcp)
            race.start()
            race.addTargets(Endpoints.parse(m.opt("c")), Endpoints.parse(m.opt("u")))
            e.openRouterPort(cancelled)?.let { tell(listOf(it)) }
            while (!cancelled()) Thread.sleep(200)
        } catch (e: Exception) {
            if (!closed) Log.write("Answering a connection request failed", e)
        }
        mine?.stopListening()
        mine?.udpSocket?.close()
        while (used.get() > 0 && session != null && !closed) Thread.sleep(2000)      // the router port may be in use
        mine?.releaseRouter()
        joins.remove(j)
    }

    /** A link from one of the paths (tests call it directly). Blocking. */
    fun accept(link: Link) {
        if (closed || !pending.tryAcquire()) { link.close(); return }
        var peer: PeerConnection? = null
        try {
            peer = SecureChannel.handshake(link, PeerRole.HOST, me, name, null)
            signIn(peer)
        } catch (e: Exception) {
            if (peer != null) Log.write("Connection from ${peer.peerId} ended before it started", e)
            peer?.close("not started") ?: link.close()
        } finally {
            pending.release()
        }
    }

    private fun signIn(peer: PeerConnection) {
        for (attempt in 1..3) {
            peer.readTimeout(120_000)
            peer.writeJson(Json.msg("auth").put("pw", false).put("wait", 0))
            val q = peer.readJson()
            if (Json.str(q, "t") != "access") throw IOException("Unexpected answer")
            var perms: Int? = null
            var why = "refused"
            // reads the first message after "granted" already while the question is open: a dropped line closes it
            var ready: AtomicReference<JSONObject?>? = null
            var readDone: CountDownLatch? = null
            when (Json.str(q, "how")) {
                "ticket" -> { perms = redeem(peer.peerId, Json.str(q, "key")); if (perms == null) why = "ticket" }
                "ask" -> when {
                    session != null -> why = "busy"
                    synchronized(refusals) { now() < quietUntil } -> why = "quiet"
                    !asking.compareAndSet(false, true) -> why = "busy"
                    else -> try {
                        peer.writeJson(Json.msg("asking"))
                        val got = AtomicReference<JSONObject?>(null)
                        val done = CountDownLatch(1)
                        ready = got; readDone = done
                        peer.readTimeout(0)
                        thread(isDaemon = true) { try { got.set(peer.readJson()) } catch (_: Exception) {}; done.countDown() }
                        perms = host.ask(peer.peerName, peer.peerId) { done.count == 0L }
                        if (done.count == 0L) throw IOException("The other side cancelled.")
                        if (perms == null) refused()
                    } finally { asking.set(false) }
                }
            }
            if (perms == null) {
                val again = why == "ticket" && attempt < 3
                peer.writeJson(Json.msg("denied").put("why", why).put("wait", 0).put("again", again))
                if (again) continue
                peer.closeSoon("denied")
                return
            }
            session?.let { old ->
                if (old.peer.peerId != peer.peerId) {
                    peer.writeJson(Json.msg("denied").put("why", "busy")); peer.closeSoon("busy"); return
                }
                old.peer.close("replaced by a new connection")
            }
            val screen = host.openScreen() ?: run {
                peer.writeJson(Json.msg("denied").put("why", "refused")); peer.closeSoon("no screen"); return
            }
            if (!screen.canControl) perms = perms and Permission.CONTROL.inv()
            val s = HostSession(this, peer, perms, screen, jpeg)
            peer.writeJson(Json.msg("granted").put("perm", perms).put("admin", false).put("comp", true).put("platform", "android")
                .put("ticket", newTicket(peer.peerId, perms)))
            val first = if (readDone != null) { readDone.await(20, TimeUnit.SECONDS); ready!!.get() } else { peer.readTimeout(20_000); peer.readJson().also { peer.readTimeout(0) } }
            if (Json.str(first, "t") != "ready") throw IOException("Unexpected answer")
            s.wantsVideo = Json.bool(first, "h264")
            session = s
            Log.write("Connected: ${peer.peerName} (${peer.peerId}), allowed $perms, via ${peer.via}")
            s.start()
            host.onSession(s)
            if (peer.isClosed) ended(s, "lost")
            return
        }
    }

    /** Three refusals in five minutes: nobody can pop up more questions for a while. */
    private fun refused() = synchronized(refusals) {
        refusals.addLast(now())
        while (refusals.isNotEmpty() && now() - refusals.first() > 300_000) refusals.removeFirst()
        if (refusals.size >= 3) { quietUntil = now() + 300_000; refusals.clear() }
    }

    private fun newTicket(peerId: String, perms: Int): String = synchronized(this) {
        val t = Crypto.randomBytes(32)
        ticketHash = Crypto.sha256(t)
        ticketPeer = peerId
        ticketPerm = perms
        ticketUntil = Long.MAX_VALUE
        Base64.getEncoder().encodeToString(t)
    }

    private fun redeem(peerId: String, key: String): Int? = synchronized(this) {
        val h = ticketHash ?: return null
        val t = try { Base64.getDecoder().decode(key) } catch (_: Exception) { return null }
        if (now() > ticketUntil || peerId != ticketPeer || !java.security.MessageDigest.isEqual(Crypto.sha256(t), h)) return null
        ticketHash = null
        ticketPerm
    }

    private fun clearTicket() = synchronized(this) { ticketHash = null; ticketUntil = 0 }

    /** How the last connection ended: "left" (the other person ended it), "lost" or "stopped" (Stop here). */
    @Volatile var lastEnd = ""; private set
    @Volatile var lastName = ""; private set

    internal fun ended(s: HostSession, reason: String) {
        synchronized(this) {
            if (session !== s) return
            session = null
            lastEnd = s.endKind
            lastName = s.peer.peerName
            if (ticketHash != null) ticketUntil = now() + 60_000
        }
        s.screen.releaseAll()
        Log.write("Disconnected: ${s.peer.peerId} ($reason)")
        host.onSession(null)
    }

    /** True while the person who was connected may still come back without a question. */
    fun mayReturn() = synchronized(this) { ticketHash != null && now() < ticketUntil }

    internal fun left() = clearTicket()

    /** The Stop button: nothing is sent or accepted from this moment; only the goodbye still goes out. */
    fun stopSession() {
        clearTicket()
        val s = session ?: return
        s.endKind = "stopped"
        s.over = true
        s.peer.sendJson(Json.msg("bye").put("why", "stopped"))
        s.peer.closeSoon("stopped by the user", 3000)
        ended(s, "stopped by the user")
    }

    internal fun toCompanion(kind: Int, data: ByteArray, json: JSONObject?) = host.onCompanion(kind, data, json)

    fun send(kind: Int, data: ByteArray, type: String = "") {
        val s = session ?: return
        val need = neededPermission(kind, type) ?: return
        if (s.permissions and need != need) return
        if (kind == Kind.FILE) s.peer.sendFile(data) else s.peer.send(kind, data)
    }

    fun sendJson(o: JSONObject) = send(Kind.JSON, o.toString().toByteArray(), Json.str(o, "t"))

    fun close() {
        closed = true
        signal?.close()
        stopSession()
    }
}

/** One connected person. */
class HostSession internal constructor(private val engine: HostEngine, val peer: PeerConnection, val permissions: Int, val screen: ScreenSource, jpeg: JpegEncoder) {
    private val encoder = ScreenEncoder(jpeg)
    private val quality = QualityControl()
    private val acks = ConcurrentHashMap<Int, Long>()
    private val ackCame = Semaphore(0)
    @Volatile internal var wantsVideo = false
    @Volatile private var paused = false
    @Volatile private var again = false
    @Volatile internal var over = false
    @Volatile internal var endKind = "lost"
    private fun now() = System.nanoTime() / 1_000_000

    internal fun start() {
        peer.listener = object : PeerConnection.Listener {
            override fun onReceived(kind: Int, data: ByteArray) = received(kind, data)
            override fun onClosed(reason: String) = engine.ended(this@HostSession, reason)
        }
        peer.start()
        thread(isDaemon = true, name = "screen") { screenLoop() }
    }

    private fun received(kind: Int, data: ByteArray) {
        if (over) return
        if (kind == Kind.INPUT) {
            if (permissions and Permission.CONTROL != 0) InputStep.read(data)?.let { screen.input(it) }
            return
        }
        val m = if (kind == Kind.JSON) try { JSONObject(String(data, Charsets.UTF_8)) } catch (_: Exception) { return } else null
        val type = Json.str(m, "t")
        val need = neededPermission(kind, type)
        if (need != null) {
            if (permissions and need == need) engine.toCompanion(kind, data, m)
            return
        }
        when (type) {
            "ack" -> { acks.remove(Json.int(m, "f").toInt())?.let { quality.confirmed(now() - it) }; ackCame.release() }
            "quality" -> quality.mode = Json.int(m, "v").toInt()
            "h264" -> wantsVideo = Json.bool(m, "v")
            "pause" -> { paused = Json.bool(m, "v"); if (!paused) again = true }
            "ping" -> peer.sendJson(Json.msg("pong").put("c", Json.int(m, "c")))
            "bye" -> { endKind = "left"; engine.left(); peer.close("the other side disconnected") }
        }
    }

    private fun screenLoop() {
        val frame = RawFrame()
        var frameId = 0
        var w = 0
        var h = 0
        var blocked = false
        var made: AtomicReference<VideoEncoder?>? = null
        var madeDone: CountDownLatch? = null
        var video: VideoEncoder? = null
        var videoFor = ""
        var last = 0L
        fun tell(v: VideoEncoder?) = peer.sendJson(Json.msg("codec").put("h264", v != null).put("gpu", v?.hardware == true))
        try {
            while (!peer.isClosed && !over) {
                val t = now()
                for ((k, v) in acks) if (t - v > 15_000) acks.remove(k)
                if (paused || acks.size >= (if (encoder.videoActive(t)) 5 else 2) || t - last < 30) {
                    ackCame.tryAcquire(4, TimeUnit.MILLISECONDS)
                    continue
                }
                last = t
                val ok = screen.capture(frame)
                if (ok == blocked) { blocked = !ok; peer.sendJson(Json.msg("blocked").put("v", blocked)) }
                if (!ok) { Thread.sleep(100); continue }
                if (frame.width != w || frame.height != h) {
                    w = frame.width; h = frame.height
                    peer.sendJson(Json.msg("screens").put("n", 0).put("list", JSONArray().put(JSONObject().put("name", "1").put("w", w).put("h", h).put("p", true))))
                }
                // an H.264 encoder for this size, made in the background
                if (madeDone != null) {
                    if (madeDone.count == 0L) {
                        video = made!!.get()
                        madeDone = null
                        encoder.video = video
                        video?.let { Log.write("H.264 with ${it.name} at ${it.width}x${it.height}") }
                        tell(video)
                    }
                } else {
                    if (video != null && encoder.video == null) { video.close(); video = null; wantsVideo = false; tell(null) }
                    val key = if (wantsVideo && VideoCodecs.newEncoder != null) "${w}x$h" else ""
                    if (key != videoFor) {
                        encoder.video = null
                        val had = video != null
                        video?.close(); video = null
                        videoFor = key
                        if (key != "") {
                            val r = AtomicReference<VideoEncoder?>(null)
                            val d = CountDownLatch(1)
                            made = r; madeDone = d
                            val ww = w; val hh = h
                            thread(isDaemon = true) { try { r.set(VideoCodecs.newEncoder!!(ww, hh)) } catch (e: Exception) { Log.write("No H.264 encoder", e) }; d.countDown() }
                        } else if (had) { encoder.reset(); tell(null) }
                    }
                }
                if (again) { again = false; encoder.reset() }
                encoder.videoBitrate = quality.bitrate(w.toLong() * h)
                val parts = encoder.encode(frame, frameId + 1, quality.quality, t)
                if (parts.isEmpty()) continue
                frameId++
                acks[frameId] = now()
                for (p in parts) peer.sendScreen(p)
            }
        } catch (e: Exception) {
            if (!peer.isClosed) { Log.write("Sending the screen failed", e); peer.close("sending the screen failed") }
        }
        madeDone?.await(5, TimeUnit.SECONDS)
        (video ?: made?.get())?.close()
    }
}
