package com.polemarxos.deskreach.core

import org.json.JSONObject
import java.io.Closeable
import java.io.IOException
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.util.Collections
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread

/** [code] is translated by the screens ("offline", "blocked", "server", "identity", "lost", "refused"...). */
class ConnectException(val code: String, message: String, cause: Throwable? = null) : IOException(message, cause)

/** One side's sockets for one connection attempt; an idle device has no open port. */
class Endpoints private constructor() : Closeable {
    val tcp = CopyOnWriteArrayList<String>()
    val udp = CopyOnWriteArrayList<String>()
    var listener: ServerSocket? = null
    @Volatile var udpSocket: DatagramSocket? = null
    @Volatile private var upnp: UpnpPortMapper? = null
    val port: Int get() = listener?.localPort ?: 0

    companion object {
        /** Tests: this machine only, and which paths to use. */
        @Volatile var localOnly = false
        @Volatile var useTcp = true

        fun open(cancelled: () -> Boolean): Endpoints {
            val e = Endpoints()
            if (useTcp) e.listener = ServerSocket().apply {
                reuseAddress = true
                bind(if (localOnly) InetSocketAddress(InetAddress.getByName("127.0.0.1"), 0) else InetSocketAddress(0))
            }
            val u = DatagramSocket()
            e.udpSocket = u
            for (a in if (localOnly) listOf(InetAddress.getByName("127.0.0.1")) else NetUtil.localAddresses()) {
                if (useTcp) e.tcp.add(NetUtil.format(InetSocketAddress(a, e.port)))
                if (a is Inet4Address) e.udp.add(NetUtil.format(InetSocketAddress(a, u.localPort)))
            }
            if (!localOnly) NetUtil.stun(u, cancelled)?.let {
                e.udp.add(0, NetUtil.format(it))
                if (useTcp) e.tcp.add(NetUtil.format(InetSocketAddress(it.address, e.port)))
            }
            return e
        }

        fun parse(a: Any?): List<InetSocketAddress> = Json.strings(a).take(16).mapNotNull { NetUtil.parseEndpoint(it) }
    }

    /** Asks the router for a port; the extra address, or null. */
    fun openRouterPort(cancelled: () -> Boolean): String? {
        if (localOnly || !useTcp) return null
        val u = UpnpPortMapper()
        val why = u.map(port, cancelled)
        if (u.mappedPort > 0) upnp = u
        val ext = u.externalAddress
        if (why == "" && ext != null) return NetUtil.format(InetSocketAddress(ext, u.mappedPort))
        Log.write("Router port: $why")
        return null
    }

    fun stopListening() { try { listener?.close() } catch (_: Exception) {} }

    fun releaseRouter() {
        val u = upnp ?: return
        upnp = null
        thread(isDaemon = true) { u.unmap() }
    }

    override fun close() {
        stopListening()
        udpSocket?.close()
        releaseRouter()
    }
}

/** All direct paths at once, like on Windows. No server in the middle: if every path is blocked there is no connection. */
class PathRace(private val mine: Endpoints, private val joinId: String, private val role: Char, private val cancelled: () -> Boolean, private val onLink: (Link) -> Unit) {
    private val tcp = Collections.synchronizedSet(HashSet<String>())
    private val udp = CopyOnWriteArrayList<InetSocketAddress>()

    fun start() {
        mine.listener?.let { l ->
            thread(isDaemon = true, name = "accept") {
                try { while (!cancelled()) onLink(SocketLink(l.accept())) } catch (_: Exception) {}
            }
        }
        thread(isDaemon = true, name = "udp-punch") {
            val u = mine.udpSocket ?: return@thread
            try {
                val found = UdpLink.punch(u, { udp.toList() }, joinId, role, 35000, cancelled) ?: return@thread
                mine.udpSocket = null            // the link owns it now
                onLink(UdpLink.open(u, found, joinId))
            } catch (e: Exception) {
                if (!cancelled()) Log.write("UDP path failed", e)
            }
        }
    }

    /** Addresses of the other side; can be called again when it finds more. */
    fun addTargets(t: List<InetSocketAddress>, u: List<InetSocketAddress>) {
        udp.addAllAbsent(u)
        if (!Endpoints.useTcp) return
        val fresh = t.filter { tcp.add(it.toString()) }
        if (fresh.isEmpty()) return
        if (role == 'G') thread(isDaemon = true) { NetUtil.connectFirst(fresh, 6000)?.let { onLink(SocketLink(it)) } }
        if (!Endpoints.localOnly) thread(isDaemon = true) {
            Thread.sleep(1500)       // the normal connection goes first; this is for two routers
            if (!cancelled()) NetUtil.punch(fresh, mine.port, 30000, cancelled)?.let { onLink(SocketLink(it)) }
        }
    }
}

/** The viewer's side: find the device through the meeting point, then connect straight to it. Blocking. */
object Connector {
    fun connect(targetId: String, me: Identity, myName: String, server: String?, progress: (String) -> Unit, outer: () -> Boolean): PeerConnection {
        val joinId = Crypto.hex(Crypto.randomBytes(8)).uppercase(java.util.Locale.ROOT)
        val winner = AtomicReference<Link?>(null)
        val over = AtomicBoolean(false)
        val won = CountDownLatch(1)
        val answered = CountDownLatch(1)
        val cancelled = { over.get() || outer() }
        progress("prepare")
        val mine = try { Endpoints.open(cancelled) } catch (e: Exception) { throw ConnectException("lost", e.message ?: "", e) }
        val signal = Signaling(server, targetId)
        try {
            val race = PathRace(mine, joinId, 'G', cancelled) { l -> if (!over.get() && winner.compareAndSet(null, l)) won.countDown() else l.close() }
            signal.onMessage = { m ->
                if (Json.str(m, "k") == "here" && Json.str(m, "j") == joinId) {
                    answered.countDown()
                    race.addTargets(Endpoints.parse(m.opt("c")), Endpoints.parse(m.opt("u")))
                }
            }
            signal.startListening()
            signal.awaitListening()
            progress("search")
            val ask = { extra: List<String> ->
                signal.publish(JSONObject().put("k", "join").put("j", joinId).put("c", Json.array((extra + mine.tcp).distinct())).put("u", Json.array(mine.udp)))
            }
            try { ask(emptyList()) } catch (e: Exception) { throw ConnectException("server", "Can't reach the meeting point (${e.message}).", e) }
            race.start()
            thread(isDaemon = true) {
                try { mine.openRouterPort(cancelled)?.let { if (!cancelled()) ask(listOf(it)) } } catch (_: Exception) {}
                if (over.get() && winner.get() == null) mine.releaseRouter()
            }
            fun wait(ms: Long, until: () -> Boolean): Boolean {
                val end = System.nanoTime() + ms * 1_000_000
                while (System.nanoTime() < end) {
                    if (outer()) throw InterruptedException()
                    if (until()) return true
                    Thread.sleep(30)
                }
                return until()
            }
            val any = { answered.count == 0L || won.count == 0L }
            if (!wait(7000, any)) {
                try { ask(emptyList()) } catch (_: Exception) {}
                if (!wait(9000, any)) throw ConnectException("offline", "The other device didn't answer.")
            }
            progress("connect")
            if (!wait(32000) { won.count == 0L }) throw ConnectException("blocked", "No direct connection could be made.")
        } catch (e: Throwable) {
            over.set(true)
            winner.get()?.close()
            mine.close()
            throw e
        } finally {
            over.set(true)
            signal.close()
        }
        mine.stopListening()
        val link = winner.get()!!
        Log.write("Connected to $targetId via ${link.description}")
        progress("secure")
        try {
            return SecureChannel.handshake(link, PeerRole.VIEWER, me, myName, targetId).also { it.afterClose = { mine.releaseRouter() } }
        } catch (e: IdentityException) {
            link.close(); mine.close()
            throw ConnectException("identity", e.message ?: "", e)
        } catch (e: Exception) {
            link.close(); mine.close()
            throw ConnectException("lost", "The connection failed: ${e.message}", e)
        }
    }
}
