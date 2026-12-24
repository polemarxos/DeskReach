package com.polemarxos.deskreach.core

import java.io.ByteArrayOutputStream
import java.math.BigInteger
import java.security.KeyFactory
import java.security.KeyPairGenerator
import java.security.PrivateKey
import java.security.PublicKey
import java.security.Signature
import java.security.interfaces.ECPublicKey
import java.security.spec.ECGenParameterSpec
import java.security.spec.PKCS8EncodedKeySpec
import java.security.spec.X509EncodedKeySpec
import java.util.Base64
import java.util.Locale
import java.util.concurrent.ConcurrentHashMap

/**
 * Addresses such as "K7P-Q2X-MDA", the same as on Windows: made from the device's own public key with a slow hash, so
 * whoever connects can check that the answer really comes from that device.
 */
object DeskId {
    const val ALPHABET = "2346789ACDEFGHJKMNPQRTUVWXYZ"
    private const val ITERATIONS = 100_000
    private val signalCache = ConcurrentHashMap<String, Pair<String, ByteArray>>()
    private val idCache = ConcurrentHashMap<String, String>()

    fun fromPublicKey(spki: ByteArray): String = idCache.getOrPut(Base64.getEncoder().encodeToString(spki)) {
        var n = BigInteger(1, Crypto.pbkdf2(spki, "deskreach-id-v1".toByteArray(), ITERATIONS, 32))
        val base = BigInteger.valueOf(ALPHABET.length.toLong())
        val sb = StringBuilder()
        repeat(9) {
            val r = n.divideAndRemainder(base)
            n = r[0]
            sb.append(ALPHABET[r[1].toInt()])
        }
        normalize(sb.toString())
    }

    fun normalize(text: String?): String {
        val s = (text ?: "").uppercase(Locale.ROOT).filterNot { it.isWhitespace() || it == '-' }
        return if (s.length == 9) s.substring(0, 3) + "-" + s.substring(3, 6) + "-" + s.substring(6) else s
    }

    fun isValid(text: String?): Boolean {
        val n = normalize(text).replace("-", "")
        return n.length == 9 && n.all { it in ALPHABET }
    }

    /** Topic and key for the meeting point messages of a device. */
    fun signalKeys(id: String): Pair<String, ByteArray> = signalCache.getOrPut(normalize(id)) {
        val h = Crypto.pbkdf2(normalize(id).toByteArray(), "deskreach-signal-v1".toByteArray(), ITERATIONS, 48)
        ("dr-" + Crypto.hex(h.copyOfRange(0, 16))) to h.copyOfRange(16, 48)
    }

    /** nonce(12) | ciphertext | tag(16), base64. */
    fun seal(key: ByteArray, plain: String): String {
        val nonce = Crypto.randomBytes(12)
        return Base64.getEncoder().encodeToString(nonce + Crypto.gcmEncrypt(key, nonce, plain.toByteArray()))
    }

    fun open(key: ByteArray, sealed: String): String? = try {
        val all = Base64.getDecoder().decode(sealed.trim())
        if (all.size < 29) null else String(Crypto.gcmDecrypt(key, all.copyOfRange(0, 12), all, null, 12, all.size - 12), Charsets.UTF_8)
    } catch (_: Exception) {
        null
    }
}

/** This device's key pair and the address made from it. */
class Identity private constructor(private val priv: PrivateKey, val publicKey: ByteArray) {
    val id: String by lazy { DeskId.fromPublicKey(publicKey) }

    fun export(): String = Base64.getEncoder().encodeToString(priv.encoded) + "|" + Base64.getEncoder().encodeToString(publicKey)

    /** r | s, 32 bytes each, as .NET signs (Java makes the longer DER form). */
    fun sign(data: ByteArray): ByteArray {
        val s = Signature.getInstance("SHA256withECDSA")
        s.initSign(priv)
        s.update(data)
        return fromDer(s.sign())
    }

    companion object {
        fun create(): Identity {
            val g = KeyPairGenerator.getInstance("EC")
            g.initialize(ECGenParameterSpec("secp256r1"))
            val kp = g.generateKeyPair()
            return Identity(kp.private, kp.public.encoded)
        }

        fun import(text: String): Identity {
            val (a, b) = text.split('|')
            return Identity(KeyFactory.getInstance("EC").generatePrivate(PKCS8EncodedKeySpec(Base64.getDecoder().decode(a))), Base64.getDecoder().decode(b))
        }

        fun publicKeyOf(spki: ByteArray): PublicKey {
            val k = KeyFactory.getInstance("EC").generatePublic(X509EncodedKeySpec(spki)) as ECPublicKey
            require(k.params.curve.field.fieldSize == 256) { "wrong key" }
            return k
        }

        fun verify(spki: ByteArray, data: ByteArray, signature: ByteArray): Boolean = try {
            val s = Signature.getInstance("SHA256withECDSA")
            s.initVerify(publicKeyOf(spki))
            s.update(data)
            signature.size == 64 && s.verify(toDer(signature))
        } catch (_: Exception) {
            false
        }

        private fun fromDer(d: ByteArray): ByteArray {
            // 30 len 02 len r 02 len s
            var p = if (d[1].toInt() and 0x80 != 0) 3 else 2
            val out = ByteArray(64)
            for (i in 0..1) {
                val len = d[p + 1].toInt()
                val n = BigInteger(1, d.copyOfRange(p + 2, p + 2 + len)).toByteArray()
                val from = maxOf(0, n.size - 32)
                System.arraycopy(n, from, out, i * 32 + 32 - (n.size - from), n.size - from)
                p += 2 + len
            }
            return out
        }

        private fun toDer(rs: ByteArray): ByteArray {
            val body = ByteArrayOutputStream()
            for (i in 0..1) {
                val n = BigInteger(1, rs.copyOfRange(i * 32, i * 32 + 32)).toByteArray()
                body.write(2); body.write(n.size); body.write(n)
            }
            return byteArrayOf(0x30, body.size().toByte()) + body.toByteArray()
        }
    }
}
