package com.polemarxos.deskreach

import com.polemarxos.deskreach.core.*
import com.polemarxos.deskreach.view.BitmapSink
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.File
import java.nio.file.Files
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread
import kotlin.math.abs

/** Keeps the picture as it is; the same stand-in as in the Windows tests. */
class RawCodec(override val width: Int, override val height: Int) : VideoEncoder, VideoDecoder {
    companion object { @Volatile var encoded = 0 }
    override val hardware = false
    override val name = "raw"
    override fun encode(p: Nv12, frameId: Int, bitrate: Int): List<Pair<Int, ByteArray>> { encoded++; return listOf(frameId to p.y + p.uv) }
    override fun decode(data: ByteArray, frameId: Int): List<Pair<Int, Nv12>> {
        val n = Nv12(width, height)
        System.arraycopy(data, 0, n.y, 0, n.y.size)
        System.arraycopy(data, n.y.size, n.uv, 0, n.uv.size)
        return listOf(frameId to n)
    }
    override fun close() {}
}

/** Bitmap memory is B, G, R, A in Robolectric on a PC but R, G, B, A on phones (the emulator test checks that one). */
object TestJpeg : JpegEncoder {
    override fun encode(f: RawFrame, x: Int, y: Int, w: Int, h: Int, quality: Int): ByteArray {
        val g = RawFrame().apply { resize(f.width, f.height) }
        for (i in f.data.indices) { val p = f.data[i]; g.data[i] = (p and 0xff00ff00.toInt()) or ((p and 255) shl 16) or (p shr 16 and 255) }
        return AndroidJpeg.encode(g, x, y, w, h, quality)
    }
}

fun BitmapSink.at(x: Int, y: Int): Int = bitmap!!.getPixel(x, y)

/** The Android code against the Windows app's own code (built for Linux, see interop/). Runs when DR_INTEROP is set. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = android.app.Application::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class InteropTests {
    private val exe = System.getProperty("interop") ?: ""
    private val running = ArrayList<Partner>()
    private lateinit var url: String

    class Partner(exe: String, udp: Boolean, vararg args: String) {
        val p: Process = ProcessBuilder(listOf("dotnet", exe) + args).redirectErrorStream(true).also { if (udp) it.environment()["DR_UDP"] = "1" }.start()
        private val lines = LinkedBlockingQueue<String>()
        val seen = ArrayList<String>()
        init { thread(isDaemon = true) { p.inputStream.bufferedReader().forEachLine { lines.add(it) } } }
        fun say(s: String) { p.outputStream.write((s + "\n").toByteArray()); p.outputStream.flush() }
        fun expect(start: String, seconds: Long = 25): String {
            val end = System.nanoTime() + seconds * 1_000_000_000
            while (true) {
                val l = lines.poll(maxOf(0, end - System.nanoTime()), TimeUnit.NANOSECONDS) ?: throw AssertionError("No \"$start\". Got: $seen")
                seen.add(l)
                if (l.startsWith("ERROR")) throw AssertionError(l)
                if (l.startsWith(start)) return l.removePrefix(start).trim()
            }
        }
    }

    private fun partner(vararg args: String, udp: Boolean = false) = Partner(exe, udp, *args).also { running.add(it) }

    @Before fun setUp() {
        android.graphics.Bitmap.createBitmap(1, 1, android.graphics.Bitmap.Config.ARGB_8888).copyPixelsFromBuffer(java.nio.IntBuffer.allocate(1))       // Robolectric loads this on first use, not thread-safe
        assumeTrue(exe != "")
        Endpoints.localOnly = true
        Endpoints.useTcp = true
        VideoCodecs.newEncoder = { w, h -> RawCodec(w, h) }
        VideoCodecs.newDecoder = { w, h -> RawCodec(w, h) }
        url = partner("ntfy").expect("NTFY ")
    }

    @After fun tearDown() {
        val l = File(System.getProperty("outDir") ?: "/tmp").apply { mkdirs() }
        File(l, "log.txt").writeText(Log.text() + "\n" + running.joinToString("\n") { it.seen.joinToString("\n") })
         for (r in running) r.p.destroyForcibly(); Endpoints.useTcp = true }

    private fun until(what: String, seconds: Int = 15, f: () -> Boolean) {
        val end = System.nanoTime() + seconds * 1_000_000_000L
        while (!f()) { if (System.nanoTime() > end) throw AssertionError("Timeout: $what"); Thread.sleep(20) }
    }

    private fun near(want: Int, got: Int, by: Int, what: String) {
        for (s in listOf(16, 8, 0)) assertTrue("$what: ${Integer.toHexString(want)} / ${Integer.toHexString(got)}", abs((want shr s and 255) - (got shr s and 255)) <= by)
    }

    private fun phoneHelpsPc(udp: Boolean) {
        Endpoints.useTcp = !udp
        val pc = partner("host", url, udp = udp)
        val id = pc.expect("ID ")
        val me = Identity.create()
        val steps = ArrayList<String>()
        val peer = Connector.connect(id, me, "Κινητό", url, { steps.add(it) }, { false })
        assertEquals("Host PC", peer.peerName)
        assertTrue(peer.via, peer.via.contains("UDP") == udp)
        val sink = BitmapSink()
        var tries = 0
        val v = ViewerSession.signIn(peer, sink, true, {}) { pw, last, _ ->
            assertTrue(pw)
            tries++
            if (tries == 1) Credential("password", "wrong") else { assertEquals("password", last); Credential("password", "correct horse") }
        }
        assertFalse(v.isPhone)
        assertTrue(v.mayControl)
        pc.expect("SESSION Κινητό")
        val chats = LinkedBlockingQueue<String>()
        val dir = Files.createTempDirectory("dr").toFile()
        val files = FileAgent(false, dir, { v.peer.sendJson(it) }, { v.peer.sendFile(it) })
        var closed = ""
        v.listener = object : ViewerSession.Listener {
            override fun onCompanion(kind: Int, data: ByteArray, json: JSONObject?) {
                if (kind == Kind.FILE) files.onData(data) else if (Json.str(json, "t") == "chat") chats.add(Json.str(json, "text")) else if (json != null) files.onJson(json)
            }
            override fun onClosed(reason: String) { closed = reason }
        }
        v.start()
        until("first picture") { sink.bitmap != null }
        RawCodec.encoded = 0
        pc.say("move")
        assertTrue(pc.expect("MOVED ").toInt() > 5)
        until("last colour") { val p = sink.at(50, 50); abs((p shr 16 and 255) - 60) + abs((p shr 8 and 255) - 55) + abs((p and 255) - 200) < 24 }
        assertTrue(v.codec, v.codec.startsWith("H.264"))
        Thread.sleep(900)              // the sharp pass
        near(0x3C37C8, sink.at(50, 50), 4, "sharp colour")

        v.input(InputStep.move(32768, 16384)); v.input(InputStep.button(0, true)); v.input(InputStep.button(0, false))
        v.input(InputStep.key(0x25, true)); v.input(InputStep.char('Ω')); v.input(InputStep.wheel(-120))
        Thread.sleep(400)
        pc.say("inputs")
        val want = listOf(InputStep.move(32768, 16384), InputStep.button(0, true), InputStep.button(0, false), InputStep.key(0x25, true), InputStep.char('Ω'), InputStep.wheel(-120))
        assertEquals(want.joinToString(" ") { s -> s.bytes().joinToString("") { "%02X".format(it) } }, pc.expect("INPUTS "))

        v.peer.sendJson(chatMessage("γεια 😀"))
        assertEquals("pong:γεια 😀", chats.poll(10, TimeUnit.SECONDS))

        val data = ByteArray(5_000_001).also { java.util.Random(5).nextBytes(it) }
        val far = Files.createTempDirectory("dr-far").toFile()
        val name = files.upload(data.inputStream(), data.size.toLong(), 1_700_000_000_000, far.path, "sub/Δοκιμή.bin", {}, { false })
        assertArrayEquals(data, File(far, "sub/" + name.replace('\\', '/').substringAfterLast('/')).readBytes())
        assertEquals(listOf("Δοκιμή.bin"), files.list(far.path + "/sub").items.map { it.name })
        val back = files.download(far.path + "/sub/Δοκιμή.bin", dir, "x/back.bin", {}, { false })
        assertArrayEquals(data, back.readBytes())
        assertEquals(1_700_000_000_000, back.lastModified())
        v.leave()
        pc.expect("SESSION none")
        until("closed") { closed != "" }
    }

    @Test fun `phone helps a PC over TCP`() = phoneHelpsPc(false)
    @Test fun `phone helps a PC over UDP`() = phoneHelpsPc(true)

    class FakePhone : ScreenSource {
        @Volatile var colour = 0x2040C0          // r g b
        val inputs = ArrayList<InputStep>()
        @Volatile var released = 0
        override fun capture(f: RawFrame): Boolean {
            f.resize(480, 800)
            f.data.fill((255 shl 24) or ((colour and 255) shl 16) or (colour and 0xff00) or (colour shr 16 and 255))
            return true
        }
        override fun input(s: InputStep) { synchronized(inputs) { inputs.add(s) } }
        override fun releaseAll() { released++ }
        override val canControl = true
    }

    private fun pcHelpsPhone(udp: Boolean) {
        Endpoints.useTcp = !udp
        val phone = FakePhone()
        val dir = Files.createTempDirectory("dr-phone").toFile()
        val secret = Files.createTempDirectory("dr-secret").toFile().also { File(it, "private.txt").writeText("x") }
        val asked = ArrayList<String>()
        val chats = LinkedBlockingQueue<String>()
        var online = false
        var session: HostSession? = null
        lateinit var e: HostEngine
        val files = FileAgent(true, dir, { e.sendJson(it) }, { e.send(Kind.FILE, it) }, { listOf(Root("DeskReach", dir)) })
        e = HostEngine(Identity.create(), "Κινητό", TestJpeg, object : HostEngine.Host {
            override fun ask(name: String, id: String, cancelled: () -> Boolean): Int? { asked.add("$name $id"); return Permission.CONTROL or Permission.FILES }
            override fun openScreen() = phone
            override fun onOnline(v: Boolean) { online = v }
            override fun onSession(s: HostSession?) { session = s }
            override fun onCompanion(kind: Int, data: ByteArray, json: JSONObject?) {
                if (kind == Kind.FILE) files.onData(data) else if (Json.str(json, "t") == "chat") { chats.add(Json.str(json, "text")); e.sendJson(chatMessage("από το κινητό")) } else if (json != null) files.onJson(json)
            }
        })
        e.start(url)
        until("online") { online }
        val pc = partner("view", url, e.id, udp = udp)
        val (pcId, isPhone, perm, _, via) = pc.expect("IN ").split(" ", limit = 5)
        assertEquals(listOf("Windows " + DeskId.normalize(pcId)), asked)
        assertEquals("phone=True", isPhone)
        assertEquals("perm=3", perm)
        assertTrue(via, via.contains("UDP") == udp)
        until("inputs") { synchronized(phone.inputs) { phone.inputs.size } >= 5 }
        assertEquals(listOf(InputStep.MOVE, InputStep.BUTTON, InputStep.BUTTON, InputStep.CHAR, InputStep.PHONE), phone.inputs.map { it.op })
        assertEquals('Ω'.code, phone.inputs[3].a)
        assertEquals(32768, phone.inputs[0].a)

        RawCodec.encoded = 0
        for (i in 1..25) { phone.colour = (i * 8 shl 16) or (255 - i * 8 shl 8) or 60; Thread.sleep(50) }
        assertTrue("H.264 used: ${RawCodec.encoded}", RawCodec.encoded > 3)
        Thread.sleep(1500)
        pc.say("pixel|100|700")
        val px = pc.expect("PIXEL ").split(" ")
        assertEquals(listOf("480", "800"), px.take(2))
        near(0xC8373C, (px[2].toInt() shl 16) or (px[3].toInt() shl 8) or px[4].toInt(), 4, "sharp colour")
        assertEquals("H.264", px[5])

        pc.say("chat|γεια")
        assertEquals("γεια", chats.poll(10, TimeUnit.SECONDS))
        pc.expect("CHAT από το κινητό")
        pc.say("roots")
        assertEquals("DeskReach=${dir.path}", pc.expect("ROOTS "))
        pc.say("list|${secret.path}")
        assertTrue(pc.expect("LIST ").startsWith("failed"))
        pc.say("list|${dir.path}/../${secret.name}")
        assertTrue(pc.expect("LIST ").startsWith("failed"))
        pc.say("copy|${dir.path}")
        assertEquals("Αρχείο.bin True", pc.expect("COPY ", 40).substringAfterLast('/'))
        assertEquals(5_000_001L, File(dir, "in/Αρχείο.bin").length())
        pc.say("leave")
        until("ended") { session == null }
        assertEquals("left", e.lastEnd)
        assertEquals("Windows", e.lastName)
        assertFalse("no way back after leaving", e.mayReturn())
        e.close()
    }

    /** The person at the PC presses Stop: the phone hears it at once, and the line is closed. */
    @Test fun `Stop on the PC ends the phone's side`() {
        val pc = partner("host", url)
        val v = ViewerSession.signIn(Connector.connect(pc.expect("ID "), Identity.create(), "x", url, {}, { false }), BitmapSink(), true, {}) { _, _, _ -> Credential("password", "correct horse") }
        var closed = 0L
        v.listener = object : ViewerSession.Listener { override fun onClosed(reason: String) { closed = System.nanoTime() } }
        v.start()
        pc.expect("SESSION x")
        val t = System.nanoTime()
        pc.say("stop")
        until("closed") { closed != 0L }
        assertEquals("stopped", v.goodbye)
        assertTrue("took ${(closed - t) / 1_000_000} ms", closed - t < 1_500_000_000L)
    }

    @Test fun `PC helps a phone over TCP`() = pcHelpsPhone(false)
    @Test fun `PC helps a phone over UDP`() = pcHelpsPhone(true)
}
