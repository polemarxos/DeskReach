package com.polemarxos.deskreach.core

import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.thread
import kotlin.concurrent.withLock

/**
 * The path through both routers over UDP: both apps send small packets to each other's exact public UDP address
 * (from STUN) until each hears the other, then a reliable stream (KCP, same settings as the Windows app) runs over
 * that same socket. The encryption runs inside, as on TCP.
 */
object UdpLink {
    private const val MAGIC = "DRP1"

    fun punchPacket(joinId: String, role: Char): ByteArray = "$MAGIC|$joinId|$role".toByteArray(Charsets.US_ASCII)

    fun isPeerPunch(data: ByteArray, length: Int, joinId: String, peerRole: Char): Boolean {
        if (length < 8 || length > 100) return false
        return String(data, 0, length, Charsets.US_ASCII) == "$MAGIC|$joinId|$peerRole"
    }

    /** Same id on both sides, made from the join id. */
    fun conversationId(joinId: String): Int {
        var h = 17L
        for (c in joinId) h = (h * 31 + c.code) and 0x7FFFFFFFL
        return maxOf(1L, h).toInt()
    }

    /**
     * Sends punches to every target until a punch from the other side arrives (or time is up). Targets can be added
     * while it runs. Returns where the other side's packets came from, or null.
     */
    fun punch(udp: DatagramSocket, targets: () -> List<InetSocketAddress>, joinId: String, myRole: Char,
              timeoutMs: Int, cancelled: () -> Boolean): InetSocketAddress? {
        val peerRole = if (myRole == 'H') 'G' else 'H'
        val mine = punchPacket(joinId, myRole)
        val until = System.currentTimeMillis() + timeoutMs
        val foundRef = java.util.concurrent.atomic.AtomicReference<InetSocketAddress?>(null)
        val stop = java.util.concurrent.atomic.AtomicBoolean(false)
        val sender = thread(isDaemon = true, name = "udp-punch") {
            while (!stop.get() && foundRef.get() == null && System.currentTimeMillis() < until && !cancelled()) {
                for (ep in targets().distinct()) {
                    if (ep.address !is Inet4Address) continue
                    try { udp.send(DatagramPacket(mine, mine.size, ep)) } catch (_: Exception) {}
                }
                try { Thread.sleep(100) } catch (_: InterruptedException) { break }
            }
        }
        val buf = ByteArray(1500)
        try {
            while (foundRef.get() == null && !cancelled()) {
                val left = until - System.currentTimeMillis()
                if (left <= 0) break
                udp.soTimeout = minOf(left, 300L).toInt().coerceAtLeast(1)
                val p = DatagramPacket(buf, buf.size)
                try {
                    udp.receive(p)
                } catch (e: SocketTimeoutException) {
                    continue
                }
                if (isPeerPunch(buf, p.length, joinId, peerRole)) foundRef.set(p.socketAddress as InetSocketAddress)
            }
        } catch (e: Exception) {
            // socket closed
        }
        stop.set(true)
        sender.join(500)
        val f = foundRef.get()
        if (f != null) {
            // a few more straight to where the other side is, so it surely hears us too
            for (i in 1..6) {
                try { udp.send(DatagramPacket(mine, mine.size, f)); Thread.sleep(50) } catch (_: Exception) {}
            }
        }
        return f
    }

    fun open(udp: DatagramSocket, remote: InetSocketAddress, joinId: String): KcpLink = KcpLink(udp, remote, conversationId(joinId))
}

/** A KCP conversation as a byte stream; closing it closes the socket too. */
class KcpLink(private val udp: DatagramSocket, val remote: InetSocketAddress, conv: Int) : Link {
    companion object {
        /** Stream data waits while more than this many packets are queued but not yet sent (same as Windows). */
        const val BULK_QUEUE_LIMIT = 32
    }

    private val lock = ReentrantLock()
    private val readable = lock.newCondition()
    private val writable = lock.newCondition()
    private val start = System.nanoTime()
    @Volatile private var closed = false
    private var lastSendMs = nowMs()
    private var lastRecvMs = nowMs()
    private var readTimeoutMs = 0

    private val kcp = Kcp(conv) { buf, len ->
        try {
            udp.send(DatagramPacket(buf, 0, len, remote))
            lastSendMs = nowMs()
        } catch (_: Exception) {}
    }

    init {
        kcp.setMtu(1200)
        // no KCP congestion control (it slows to a crawl on every lost packet, and mobile lines always lose some);
        // at most 128 packets in flight instead – same as the Windows app
        kcp.setNodelay(1, 10, 2, 1)
        kcp.setWndSize(128, 512)
        kcp.stream = true
        udp.soTimeout = 0
        thread(isDaemon = true, name = "kcp-recv") { receiveLoop() }
        thread(isDaemon = true, name = "kcp-update") { updateLoop() }
    }

    private fun nowMs(): Int = ((System.nanoTime() - start) / 1_000_000L).toInt()

    override val description: String get() = NetUtil.format(remote) + " (UDP)"

    override fun setReadTimeout(ms: Int) {
        readTimeoutMs = ms
    }

    override fun hasRoomForBulk(): Boolean = lock.withLock { kcp.queued() <= BULK_QUEUE_LIMIT }

    private fun receiveLoop() {
        val buf = ByteArray(2048)
        try {
            while (!closed) {
                val p = DatagramPacket(buf, buf.size)
                udp.receive(p)
                if (p.length < Kcp.OVERHEAD) continue          // late punch packets
                lock.withLock {
                    if (kcp.input(buf, p.length) == 0) {
                        lastRecvMs = nowMs()
                        kcp.update(nowMs())
                        readable.signalAll()
                        writable.signalAll()
                    }
                }
            }
        } catch (e: Exception) {
            close()
        }
    }

    private fun updateLoop() {
        try {
            while (!closed) {
                lock.withLock {
                    val now = nowMs()
                    if (now - lastSendMs > 3000) kcp.requestTell()        // keep-alive, like KcpSharp's
                    kcp.update(now)
                    if (now - lastRecvMs > 30000 || kcp.isDead) {
                        Log.write("UDP link: no answer for 30 s, closing")
                        closed = true
                    }
                    writable.signalAll()
                }
                Thread.sleep(10)
            }
        } catch (_: InterruptedException) {
        }
        close()
    }

    override val input: InputStream = object : InputStream() {
        override fun read(): Int {
            val b = ByteArray(1)
            val n = read(b, 0, 1)
            return if (n <= 0) -1 else b[0].toInt() and 0xff
        }

        override fun read(b: ByteArray, off: Int, len: Int): Int {
            if (len == 0) return 0
            lock.withLock {
                val until = if (readTimeoutMs > 0) System.currentTimeMillis() + readTimeoutMs else Long.MAX_VALUE
                while (true) {
                    val n = kcp.recv(b, off, len)
                    if (n > 0) return n
                    if (closed) return -1
                    val left = until - System.currentTimeMillis()
                    if (left <= 0) throw SocketTimeoutException("read timed out")
                    readable.await(minOf(left, 500L), java.util.concurrent.TimeUnit.MILLISECONDS)
                }
            }
        }
    }

    override val output: OutputStream = object : OutputStream() {
        override fun write(b: Int) = write(byteArrayOf(b.toByte()), 0, 1)

        override fun write(b: ByteArray, off: Int, len: Int) {
            var o = off
            var left = len
            while (left > 0) {
                val n = minOf(left, 64 * 1024)
                lock.withLock {
                    // don't let the send queue grow without limit (KcpSharp's SendQueueSize is 2048 segments)
                    while (kcp.waitSnd() > 2048 && !closed) writable.await(100, java.util.concurrent.TimeUnit.MILLISECONDS)
                    if (closed) throw IOException("The UDP connection was closed.")
                    kcp.send(b, o, n)
                }
                o += n
                left -= n
            }
        }

        override fun flush() {
            lock.withLock {
                if (closed) throw IOException("The UDP connection was closed.")
                kcp.flush()
            }
        }
    }

    override fun close() {
        closed = true
        try { udp.close() } catch (_: Exception) {}
        if (lock.tryLock()) {
            try { readable.signalAll(); writable.signalAll() } finally { lock.unlock() }
        }
    }
}
