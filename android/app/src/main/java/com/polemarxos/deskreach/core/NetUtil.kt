package com.polemarxos.deskreach.core

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.Inet6Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.Socket
import java.net.SocketTimeoutException
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread

/** Addresses, STUN and the ways two apps find each other without anyone changing router settings. */
object NetUtil {

    // ---------- candidate strings: "1.2.3.4:5000" or "[2a02::1]:5000" ----------

    fun format(ep: InetSocketAddress): String {
        val a = ep.address
        return if (a is Inet6Address) "[" + v6Text(a) + "]:" + ep.port else a.hostAddress + ":" + ep.port
    }

    private fun v6Text(a: Inet6Address): String {
        var s = a.hostAddress ?: ""
        val pct = s.indexOf('%')
        if (pct >= 0) s = s.substring(0, pct)
        return compressV6(s)
    }

    /** Java prints "2a02:0:0:0:0:0:0:1"; .NET prints "2a02::1". Both parse either way, but the short form reads better. */
    private fun compressV6(s: String): String {
        val parts = s.split(':')
        if (parts.size != 8) return s
        val p = parts.map { it.trimStart('0').ifEmpty { "0" } }
        var bestStart = -1
        var bestLen = 0
        var i = 0
        while (i < 8) {
            if (p[i] == "0") {
                var j = i
                while (j < 8 && p[j] == "0") j++
                if (j - i > bestLen && j - i >= 2) { bestStart = i; bestLen = j - i }
                i = j
            } else i++
        }
        if (bestStart < 0) return p.joinToString(":")
        val left = p.subList(0, bestStart).joinToString(":")
        val right = p.subList(bestStart + bestLen, 8).joinToString(":")
        return "$left::$right"
    }

    /** Parses a candidate without any DNS lookup; null when it isn't an address with a port. */
    fun parseEndpoint(s: String?): InetSocketAddress? {
        if (s.isNullOrBlank()) return null
        val t = s.trim()
        return try {
            val host: String
            val port: Int
            if (t.startsWith("[")) {
                val end = t.indexOf("]:")
                if (end < 0) return null
                host = t.substring(1, end)
                port = t.substring(end + 2).toInt()
            } else {
                val c = t.lastIndexOf(':')
                if (c < 0 || t.indexOf(':') != c) return null
                host = t.substring(0, c)
                port = t.substring(c + 1).toInt()
            }
            if (port <= 0 || port > 65535) return null
            if (!looksLikeIp(host)) return null
            InetSocketAddress(InetAddress.getByName(host), port)       // a literal: no lookup
        } catch (e: Exception) {
            null
        }
    }

    private fun looksLikeIp(h: String): Boolean {
        if (h.contains(':')) return h.all { it.isLetterOrDigit() || it == ':' || it == '.' } && h.all { it.isDigit() || it in 'a'..'f' || it in 'A'..'F' || it == ':' || it == '.' }
        val parts = h.split('.')
        return parts.size == 4 && parts.all { p -> p.isNotEmpty() && p.length <= 3 && p.all { it.isDigit() } && p.toInt() <= 255 }
    }

    /** Private, CGNAT (100.64/10), link-local or loopback IPv4. */
    fun isPrivateV4(a: InetAddress): Boolean {
        if (a !is Inet4Address) return false
        val b = a.address.map { it.toInt() and 0xff }
        return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] in 16..31) || (b[0] == 192 && b[1] == 168) ||
            (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] in 64..127) || b[0] == 0
    }

    fun isGlobalV6(a: InetAddress): Boolean {
        if (a !is Inet6Address) return false
        if (a.isLinkLocalAddress || a.isSiteLocalAddress || a.isMulticastAddress || a.isLoopbackAddress) return false
        return (a.address[0].toInt() and 0xE0) == 0x20
    }

    /** IPv4 LAN addresses and global IPv6 addresses of this phone (Wi-Fi, mobile; not VPN tunnels). */
    fun localAddresses(): List<InetAddress> {
        val list = ArrayList<InetAddress>()
        try {
            for (nic in NetworkInterface.getNetworkInterfaces()?.toList() ?: emptyList()) {
                if (!nic.isUp || nic.isLoopback || nic.isVirtual) continue
                val n = nic.name.lowercase(java.util.Locale.ROOT)
                if (n.startsWith("tun") || n.startsWith("ppp") || n.startsWith("dummy") || n.startsWith("ipsec") ||
                    n.startsWith("docker") || n.startsWith("veth") || n.startsWith("p2p") || n.startsWith("ifb")) continue
                for (a in nic.inetAddresses.toList()) {
                    if (a is Inet4Address && !a.isLoopbackAddress && !a.isLinkLocalAddress) list.add(a)
                    else if (isGlobalV6(a)) list.add(Inet6Address.getByAddress(null, a.address))   // without "%wlan0"
                }
            }
        } catch (e: Exception) {
            Log.write("Listing network addresses failed", e)
        }
        // some phones hide the interface list: the address used to reach the internet still works
        if (list.none { it is Inet4Address }) primaryRoute()?.let { if (!it.isLoopbackAddress) list.add(it) }
        return list.distinct()
    }

    private fun primaryRoute(): InetAddress? = try {
        DatagramSocket().use { s ->
            s.connect(InetSocketAddress("8.8.8.8", 53))
            s.localAddress.takeIf { it is Inet4Address && !it.isAnyLocalAddress }
        }
    } catch (e: Exception) {
        null
    }

    /** The LAN IPv4 address used to reach the internet (for UPnP's "internal client"). */
    fun primaryLanAddress(): InetAddress? = try {
        DatagramSocket().use { s ->
            s.connect(InetSocketAddress("8.8.8.8", 53))        // UDP connect sends nothing, it only picks the route
            s.localAddress.takeIf { it is Inet4Address && !it.isAnyLocalAddress }
        } ?: localAddresses().firstOrNull { it is Inet4Address }
    } catch (e: Exception) {
        localAddresses().firstOrNull { it is Inet4Address }
    }

    // ---------- STUN (RFC 5389 binding request over UDP) ----------

    val STUN_SERVERS = listOf("stun.l.google.com:19302", "stun.cloudflare.com:3478", "stun1.l.google.com:19302")

    fun buildStunRequest(txId: ByteArray): ByteArray {
        val req = ByteArray(20)
        req[1] = 1                                   // binding request
        req[4] = 0x21; req[5] = 0x12; req[6] = 0xA4.toByte(); req[7] = 0x42
        System.arraycopy(txId, 0, req, 8, 12)
        return req
    }

    private fun u16(b: ByteArray, i: Int) = ((b[i].toInt() and 0xff) shl 8) or (b[i + 1].toInt() and 0xff)

    fun parseStunResponse(resp: ByteArray, length: Int, txId: ByteArray): InetSocketAddress? {
        if (length < 20) return null
        if (u16(resp, 0) != 0x101) return null
        if (resp[4] != 0x21.toByte() || resp[5] != 0x12.toByte() || resp[6] != 0xA4.toByte() || resp[7] != 0x42.toByte()) return null
        for (i in 0 until 12) if (resp[8 + i] != txId[i]) return null
        val len = u16(resp, 2)
        var pos = 20
        var fallback: InetSocketAddress? = null
        val end = minOf(length, 20 + len)
        while (pos + 4 <= end) {
            val type = u16(resp, pos)
            val alen = u16(resp, pos + 2)
            val v = pos + 4
            if (v + alen > length) break
            if ((type == 0x20 || type == 0x1) && alen >= 8) {
                val family = resp[v + 1].toInt()
                var port = u16(resp, v + 2)
                val addr: ByteArray? = when {
                    family == 1 -> resp.copyOfRange(v + 4, v + 8)
                    family == 2 && alen >= 20 -> resp.copyOfRange(v + 4, v + 20)
                    else -> null
                }
                if (addr != null) {
                    if (type == 0x20) {
                        port = port xor 0x2112
                        val key = ByteArray(16)
                        key[0] = 0x21; key[1] = 0x12; key[2] = 0xA4.toByte(); key[3] = 0x42
                        System.arraycopy(txId, 0, key, 4, 12)
                        for (i in addr.indices) addr[i] = (addr[i].toInt() xor key[i].toInt()).toByte()
                        return InetSocketAddress(InetAddress.getByAddress(addr), port)
                    }
                    fallback = InetSocketAddress(InetAddress.getByAddress(addr), port)
                }
            }
            pos = v + ((alen + 3) and 3.inv())
        }
        return fallback
    }

    /** This network's public IPv4 address as seen by a STUN server (null when none answered). */
    fun stunPublicAddress(cancelled: () -> Boolean = { false }): InetSocketAddress? =
        DatagramSocket().use { stun(it, cancelled) }

    /**
     * The public address and port of this UDP socket (what the router turned it into). The socket that asks is the
     * socket used afterwards, because for hole punching the exact port matters. Packets that aren't STUN answers
     * (a peer's early punches) are skipped.
     */
    fun stun(udp: DatagramSocket, cancelled: () -> Boolean = { false }): InetSocketAddress? {
        val oldTimeout = udp.soTimeout
        try {
            for (server in STUN_SERVERS) {
                if (cancelled()) return null
                try {
                    val (host, port) = server.split(':').let { it[0] to it[1].toInt() }
                    val addr = InetAddress.getAllByName(host).firstOrNull { it is Inet4Address } ?: continue
                    val tx = Crypto.randomBytes(12)
                    val req = buildStunRequest(tx)
                    val buf = ByteArray(1500)
                    for (attempt in 1..3) {
                        udp.send(DatagramPacket(req, req.size, InetSocketAddress(addr, port)))
                        val until = System.currentTimeMillis() + 800
                        while (true) {
                            val left = until - System.currentTimeMillis()
                            if (left <= 0) break
                            udp.soTimeout = left.toInt().coerceAtLeast(1)
                            val p = DatagramPacket(buf, buf.size)
                            try {
                                udp.receive(p)
                            } catch (e: SocketTimeoutException) {
                                break
                            }
                            val ep = parseStunResponse(buf, p.length, tx)
                            if (ep != null) return ep
                        }
                        if (cancelled()) return null
                    }
                } catch (e: Exception) {
                    if (udp.isClosed) return null
                    Log.write("STUN $server failed", e)
                }
            }
            return null
        } finally {
            try { udp.soTimeout = oldTimeout } catch (_: Exception) {}
        }
    }

    // ---------- connecting ----------

    /** Tries one address; null when it doesn't answer within the time. */
    fun tryConnect(ep: InetSocketAddress, timeoutMs: Int, localPort: Int = 0): Socket? {
        val s = Socket()
        return try {
            if (localPort > 0) {
                s.reuseAddress = true
                s.bind(InetSocketAddress(if (ep.address is Inet6Address) InetAddress.getByName("::") else InetAddress.getByName("0.0.0.0"), localPort))
            }
            s.tcpNoDelay = true
            s.connect(ep, timeoutMs)
            s
        } catch (e: Exception) {
            try { s.close() } catch (_: Exception) {}
            null
        }
    }

    /** Tries all addresses at once and keeps the first that connects (the others are closed). */
    fun connectFirst(candidates: List<InetSocketAddress>, timeoutMs: Int, localPort: Int = 0): Socket? {
        val list = candidates.distinct()
        if (list.isEmpty()) return null
        val winner = AtomicReference<Socket?>(null)
        val done = CountDownLatch(list.size)
        val first = CountDownLatch(1)
        for (ep in list) {
            thread(isDaemon = true, name = "connect") {
                val s = tryConnect(ep, timeoutMs, localPort)
                if (s != null) {
                    if (winner.compareAndSet(null, s)) first.countDown() else try { s.close() } catch (_: Exception) {}
                }
                done.countDown()
                if (done.count == 0L) first.countDown()
            }
        }
        first.await((timeoutMs + 1000).toLong(), TimeUnit.MILLISECONDS)
        return winner.get()
    }

    /**
     * TCP hole punching: both sides keep connecting to each other from the port the other side expects, at the same
     * time, so each router lets the other side in (TCP "simultaneous open").
     */
    fun punch(targets: List<InetSocketAddress>, localPort: Int, durationMs: Int, cancelled: () -> Boolean): Socket? {
        val list = targets.distinct()
        if (list.isEmpty()) return null
        val until = System.currentTimeMillis() + durationMs
        while (System.currentTimeMillis() < until && !cancelled()) {
            val s = connectFirst(list, 1500, localPort)
            if (s != null) return s
            try { Thread.sleep(250) } catch (e: InterruptedException) { return null }
        }
        return null
    }
}
