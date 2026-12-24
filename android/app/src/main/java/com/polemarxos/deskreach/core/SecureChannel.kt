package com.polemarxos.deskreach.core

import org.json.JSONObject
import java.io.BufferedOutputStream
import java.io.Closeable
import java.io.DataInputStream
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.security.KeyFactory
import java.security.KeyPairGenerator
import java.security.spec.ECGenParameterSpec
import java.security.spec.X509EncodedKeySpec
import java.util.Base64
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.locks.ReentrantLock
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
import kotlin.concurrent.thread
import kotlin.concurrent.withLock

/** HOST is the device that is shown and controlled. */
enum class PeerRole(val b: Int, val text: String) { HOST(1, "Host"), VIEWER(2, "Viewer") }

/** Kinds of messages on a connection. */
object Kind {
    const val JSON = 1
    const val FILE = 2
    const val VOICE = 3
    const val VIDEO = 4
    const val INPUT = 5
    const val SOUND = 6
}

/** The other device could not prove that it is the one that was asked for. */
class IdentityException(msg: String) : IOException(msg)

/** A byte stream to the other app (TCP socket or the UDP link). */
interface Link : Closeable {
    val input: InputStream
    val output: OutputStream
    val description: String
    /** Read timeout in ms (0 = none). */
    fun setReadTimeout(ms: Int) {}
    /** False while the link still holds more than a little earlier data (the UDP link keeps its own send queue). */
    fun hasRoomForBulk(): Boolean = true
}

class SocketLink(val socket: java.net.Socket, override val description: String = socket.remoteSocketAddress.toString()) : Link {
    init { socket.tcpNoDelay = true }
    override val input: InputStream = socket.getInputStream()
    override val output: OutputStream = socket.getOutputStream()
    override fun setReadTimeout(ms: Int) { socket.soTimeout = ms }
    override fun close() { try { socket.close() } catch (_: Exception) {} }
}

/**
 * The same handshake as on Windows: a fresh ECDH P-256 key on each side gives AES-256-GCM keys, then each side signs
 * the whole exchange with its device key. The viewer checks the host's key against the address before it says who it is.
 */
object SecureChannel {
    private val MAGIC = "DRK1".toByteArray()
    const val MAX_FRAME = 4 * 1024 * 1024

    /** Blocking. [expectedId]: the address that was asked for (viewer), null on the host. */
    fun handshake(link: Link, role: PeerRole, me: Identity, myName: String, expectedId: String?): PeerConnection {
        link.setReadTimeout(15000)
        val kpg = KeyPairGenerator.getInstance("EC")
        kpg.initialize(ECGenParameterSpec("secp256r1"))
        val kp = kpg.generateKeyPair()
        val myPub = kp.public.encoded
        val hello = MAGIC + byteArrayOf(role.b.toByte()) + Crypto.randomBytes(16) + byteArrayOf((myPub.size ushr 8).toByte(), myPub.size.toByte()) + myPub
        link.output.write(hello)
        link.output.flush()

        val din = DataInputStream(link.input)
        val head = ByteArray(23)
        din.readFully(head)
        for (i in 0 until 4) if (head[i] != MAGIC[i]) throw IOException("This is not a DeskReach connection.")
        if (head[4].toInt() != (if (role == PeerRole.HOST) 2 else 1)) throw IOException("Both ends of the connection have the same role.")
        val pubLen = ((head[21].toInt() and 0xff) shl 8) or (head[22].toInt() and 0xff)
        if (pubLen < 32 || pubLen > 512) throw IOException("Bad key from the other side.")
        val theirPub = ByteArray(pubLen)
        din.readFully(theirPub)

        val ka = KeyAgreement.getInstance("ECDH")
        ka.init(kp.private)
        ka.doPhase(KeyFactory.getInstance("EC").generatePublic(X509EncodedKeySpec(theirPub)), true)
        val agreed = ka.generateSecret()

        // everything both sides sent so far, host first
        val theirs = head + theirPub
        val start = "deskreach-session-v1".toByteArray()
        val transcript = Crypto.sha256(if (role == PeerRole.HOST) start + hello + theirs else start + theirs + hello)
        val okm = Crypto.hkdf(agreed, 64, transcript, "deskreach-keys-v1".toByteArray())
        agreed.fill(0)
        val h2v = okm.copyOfRange(0, 32)
        val v2h = okm.copyOfRange(32, 64)
        val peer = PeerConnection(link, if (role == PeerRole.HOST) h2v else v2h, if (role == PeerRole.HOST) v2h else h2v)
        if (role == PeerRole.HOST) {
            sendIdentity(peer, role, me, myName, transcript)
            readIdentity(peer, PeerRole.VIEWER, null, transcript)
        } else {
            readIdentity(peer, PeerRole.HOST, expectedId, transcript)
            sendIdentity(peer, role, me, myName, transcript)
        }
        link.setReadTimeout(0)
        return peer
    }

    private fun signedText(role: PeerRole, transcript: ByteArray) =
        ("deskreach-identity|" + role.text + "|" + Crypto.hex(transcript).uppercase(java.util.Locale.ROOT)).toByteArray(Charsets.US_ASCII)

    private fun sendIdentity(peer: PeerConnection, role: PeerRole, me: Identity, name: String, transcript: ByteArray) {
        val b64 = Base64.getEncoder()
        peer.writeJson(Json.msg("id").put("pub", b64.encodeToString(me.publicKey)).put("sig", b64.encodeToString(me.sign(signedText(role, transcript))))
            .put("name", name).put("proto", 1))
    }

    private fun readIdentity(peer: PeerConnection, role: PeerRole, expectedId: String?, transcript: ByteArray) {
        val o = peer.readJson()
        if (Json.str(o, "t") != "id") throw IdentityException("The other device did not say who it is.")
        val pub = Base64.getDecoder().decode(Json.str(o, "pub"))
        if (!Identity.verify(pub, signedText(role, transcript), Base64.getDecoder().decode(Json.str(o, "sig"))))
            throw IdentityException("The other device could not prove who it is.")
        peer.peerId = DeskId.fromPublicKey(pub)
        peer.peerKey = DeskId.keyPrint(pub)
        if (expectedId != null && peer.peerId != DeskId.normalize(expectedId))
            throw IdentityException("A different device answered for this address, so the connection was stopped.")
        peer.peerName = cleanName(Json.str(o, "name"))
    }

    /** A name safe to show in a question: one line, no control or direction-changing characters, at most 40 letters. */
    fun cleanName(name: String?): String {
        val sb = StringBuilder()
        for (ch in name ?: "") {
            val t = Character.getType(ch).toByte()
            if (t == Character.CONTROL || t == Character.FORMAT || t == Character.LINE_SEPARATOR || t == Character.PARAGRAPH_SEPARATOR) continue
            sb.append(ch)
            if (sb.length >= 40) break
        }
        return sb.toString().trim().ifEmpty { "?" }
    }
}

/** An encrypted connection. Control messages go first, then the screen, then files. */
class PeerConnection internal constructor(private val link: Link, sendKey: ByteArray, recvKey: ByteArray) {
    interface Listener {
        fun onReceived(kind: Int, data: ByteArray)
        fun onClosed(reason: String)
    }

    private val sendKey = SecretKeySpec(sendKey, "AES")
    private val recvKey = SecretKeySpec(recvKey, "AES")
    private var sendCounter = 0L
    private var recvCounter = 0L
    private val out = BufferedOutputStream(link.output, 64 * 1024)
    private val din = DataInputStream(link.input)
    private val enc = Cipher.getInstance("AES/GCM/NoPadding")
    private val dec = Cipher.getInstance("AES/GCM/NoPadding")
    private val lock = ReentrantLock()
    private val changed = lock.newCondition()
    private val control = ArrayDeque<Pair<Int, ByteArray>>()
    private val screen = ArrayDeque<ByteArray>()
    private val files = ArrayDeque<ByteArray>()
    private val closed = AtomicBoolean(false)

    @Volatile var listener: Listener? = null
    /** The other device's address, proven in the handshake. */
    @Volatile var peerId = ""
    var peerKey = ""
    /** The name the other side gave itself (not proven). */
    @Volatile var peerName = ""
    val via: String get() = link.description
    @Volatile private var lastReceived = System.nanoTime()
    /** Cleaning up what the connection used (the router port). */
    @Volatile var afterClose: (() -> Unit)? = null
    val isClosed: Boolean get() = closed.get()

    fun start() {
        thread(name = "peer-read", isDaemon = true) { readLoop() }
        thread(name = "peer-write", isDaemon = true) { writeLoop() }
        thread(name = "peer-alive", isDaemon = true) {
            while (!isClosed) {
                Thread.sleep(3000)
                sendJson(Json.msg("alive"))
                if (System.nanoTime() - lastReceived > 20_000_000_000L) close("the connection was lost")
            }
        }
    }

    private fun nonce(counter: Long): ByteArray {
        val n = ByteArray(12)
        for (i in 0 until 8) n[4 + i] = (counter ushr (56 - 8 * i)).toByte()
        return n
    }

    // length(4, authenticated) | AES-GCM(kind(1) | data) | tag(16)
    private fun writeFrame(kind: Int, data: ByteArray) {
        val len = data.size + 17
        val lenBuf = byteArrayOf((len ushr 24).toByte(), (len ushr 16).toByte(), (len ushr 8).toByte(), len.toByte())
        enc.init(Cipher.ENCRYPT_MODE, sendKey, GCMParameterSpec(128, nonce(sendCounter++)))
        enc.updateAAD(lenBuf)
        val plain = ByteArray(data.size + 1)
        plain[0] = kind.toByte()
        System.arraycopy(data, 0, plain, 1, data.size)
        out.write(lenBuf)
        out.write(enc.doFinal(plain))
    }

    private fun readFrame(): Pair<Int, ByteArray> {
        val lenBuf = ByteArray(4)
        din.readFully(lenBuf)
        val len = ((lenBuf[0].toInt() and 0xff) shl 24) or ((lenBuf[1].toInt() and 0xff) shl 16) or ((lenBuf[2].toInt() and 0xff) shl 8) or (lenBuf[3].toInt() and 0xff)
        if (len < 17 || len > SecureChannel.MAX_FRAME + 17) throw IOException("Bad frame size $len")
        val body = ByteArray(len)
        din.readFully(body)
        dec.init(Cipher.DECRYPT_MODE, recvKey, GCMParameterSpec(128, nonce(recvCounter++)))
        dec.updateAAD(lenBuf)
        val plain = dec.doFinal(body)
        lastReceived = System.nanoTime()
        return (plain[0].toInt() and 0xff) to plain.copyOfRange(1, plain.size)
    }

    // before start(): one message at a time

    fun writeJson(o: JSONObject) {
        writeFrame(Kind.JSON, o.toString().toByteArray())
        out.flush()
    }

    fun readJson(): JSONObject {
        val f = readFrame()
        if (f.first != Kind.JSON) throw IOException("Unexpected message")
        return JSONObject(String(f.second, Charsets.UTF_8))
    }

    fun readTimeout(ms: Int) = link.setReadTimeout(ms)

    // after start()

    fun sendJson(o: JSONObject) = send(Kind.JSON, o.toString().toByteArray())

    /** Everything except screen and files. Voice and sound are dropped when the line is behind. */
    fun send(kind: Int, data: ByteArray) {
        lock.withLock {
            if (isClosed || ((kind == Kind.VOICE || kind == Kind.SOUND) && control.size > 40)) return
            control.addLast(kind to data)
            changed.signalAll()
        }
    }

    fun sendScreen(data: ByteArray) = sendBig(screen, 16, data)
    fun sendFile(data: ByteArray) = sendBig(files, 8, data)

    private fun sendBig(q: ArrayDeque<ByteArray>, limit: Int, data: ByteArray) {
        lock.withLock {
            while (q.size >= limit && !isClosed) changed.await(200, TimeUnit.MILLISECONDS)
            if (isClosed) throw IOException("The connection ended.")
            q.addLast(data)
            changed.signalAll()
        }
    }

    private fun writeLoop() {
        try {
            while (!isClosed) {
                var item: Pair<Int, ByteArray>? = null
                var held = false
                lock.withLock {
                    item = control.removeFirstOrNull()
                    if (item == null && (screen.isNotEmpty() || files.isNotEmpty())) {
                        // big data waits here and not in the UDP link's own queue, so input never sits behind it
                        if (!link.hasRoomForBulk()) held = true
                        else {
                            item = screen.removeFirstOrNull()?.let { Kind.VIDEO to it } ?: files.removeFirstOrNull()?.let { Kind.FILE to it }
                            changed.signalAll()
                        }
                    }
                }
                val it = item
                if (it != null) {
                    writeFrame(it.first, it.second)
                    val more = lock.withLock { control.isNotEmpty() || screen.isNotEmpty() || files.isNotEmpty() }
                    if (!more) out.flush()
                    continue
                }
                out.flush()
                lock.withLock {
                    if (control.isEmpty() && !isClosed && (held || (screen.isEmpty() && files.isEmpty())))
                        changed.await(if (held) 4L else 1000L, TimeUnit.MILLISECONDS)
                }
            }
        } catch (e: Exception) {
            close("send failed: " + (e.message ?: e.javaClass.simpleName))
        }
    }

    private fun readLoop() {
        try {
            while (!isClosed) {
                val f = readFrame()
                listener?.onReceived(f.first, f.second)
            }
        } catch (_: EOFException) {
            close("the other side left")
        } catch (e: Exception) {
            if (!isClosed) Log.write("Reading failed", e)
            close(e.message ?: e.javaClass.simpleName)
        }
    }

    /**
     * Closes after what is already queued had a moment to leave. After a goodbye the other side closes the line as soon
     * as it has read it, so this waits for that (at most [ms]), however slow the line is.
     */
    fun closeSoon(reason: String, ms: Long = 300) {
        thread(isDaemon = true) {
            val until = System.nanoTime() + ms * 1_000_000
            while (!isClosed && System.nanoTime() < until) Thread.sleep(20)
            close(reason)
        }
    }

    fun close(reason: String) {
        if (!closed.compareAndSet(false, true)) return
        try { link.close() } catch (_: Exception) {}
        lock.withLock { changed.signalAll() }
        afterClose?.invoke()
        listener?.onClosed(reason)
    }
}
