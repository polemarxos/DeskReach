package com.polemarxos.deskreach

import android.content.Intent
import android.graphics.Point
import android.util.Base64
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.BySelector
import androidx.test.uiautomator.Configurator
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.UiObject2
import androidx.test.uiautomator.Until
import com.polemarxos.deskreach.core.*
import com.polemarxos.deskreach.host.HostService
import com.polemarxos.deskreach.view.BitmapSink
import com.polemarxos.deskreach.view.Viewing
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.FixMethodOrder
import org.junit.Test
import org.junit.runner.RunWith
import org.junit.runners.MethodSorters
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.regex.Pattern
import kotlin.math.abs

/** On a real Android system. The other side is the Windows app's own code; interop/emulator.py starts it and follows the "DRTEST" lines. */
@RunWith(AndroidJUnit4::class)
@FixMethodOrder(MethodSorters.NAME_ASCENDING)
class DeviceTests {
    private val ins = InstrumentationRegistry.getInstrumentation()
    private val args = InstrumentationRegistry.getArguments()
    private val ctx get() = ins.targetContext
    private val server = args.getString("ntfy") ?: ""

    init { Configurator.getInstance().uiAutomationFlags = android.app.UiAutomation.FLAG_DONT_SUPPRESS_ACCESSIBILITY_SERVICES }
    private val dev by lazy { UiDevice.getInstance(ins) }

    private fun tell(s: String) { android.util.Log.i("DRTEST", s) }
    private fun shot(name: String) { dev.waitForIdle(1500); tell("SHOT $name"); Thread.sleep(2500) }
    private fun find(s: BySelector, what: String, ms: Long = 15000): UiObject2 {
        dev.wait(Until.findObject(s), ms)?.let { return it }
        // the emulator's own launcher sometimes hangs and its message covers everything
        if (dev.hasObject(By.textContains("isn't responding"))) {
            dev.findObject(By.text("Close app"))?.click()
            dev.wait(Until.findObject(s), ms)?.let { return it }
        }
        shot("missing")
        throw AssertionError("Not on screen: $what")
    }
    private fun until(what: String, seconds: Int = 20, f: () -> Boolean) {
        val end = System.nanoTime() + seconds * 1_000_000_000L
        while (!f()) { if (System.nanoTime() > end) { shot("timeout"); throw AssertionError("Timeout: $what") }; Thread.sleep(50) }
    }
    private fun near(want: Int, got: Int, by: Int, what: String) {
        for (s in listOf(16, 8, 0)) assertTrue("$what: ${Integer.toHexString(want)} / ${Integer.toHexString(got)}", abs((want shr s and 255) - (got shr s and 255)) <= by)
    }

    @Before fun setUp() { Prefs.language = "en"; Lang.use("en"); Prefs.checkUpdates = false
        dev.executeShellCommand("settings put secure immersive_mode_confirmations confirmed")          // Android's one-time full screen tip
    }

    // ---------- pictures ----------

    /** The same moving picture as in the Windows check. */
    private fun picture(i: Int) = RawFrame().apply {
        resize(640, 480)
        fun rgb(r: Int, g: Int, b: Int) = (255 shl 24) or (b shl 16) or (g shl 8) or r
        data.fill(rgb(40 + i * 10, 100, 200 - i * 10))
        for (y in 200 until 264) for (x in i * 32 until i * 32 + 64) data[y * 640 + x] = rgb(230, 60, 40)
    }
    private fun nv12(f: RawFrame) = Nv12(f.width, f.height).also { it.from(f, 0, 0, f.width, f.height) }
    private fun checkPicture(id: Int, p: Nv12, from: String) {
        val px = IntArray(640 * 480)
        p.toArgb(px, 0, 0, 640, 480)
        near((40 + id * 10 shl 16) or (100 shl 8) or (200 - id * 10), px[400 * 640 + 600], 14, "$from, background of picture $id")
        near(0xE63C28, px[232 * 640 + id * 32 + 32], 30, "$from, square of picture $id")
    }

    @Test fun a_jpegKeepsTheColours() {
        val s = BitmapSink()
        s.resize(640, 480)
        s.jpeg(AndroidJpeg.encode(picture(3), 0, 0, 640, 480, 95), 0, 0, 0, 640, 480)
        near(0x4664AA, s.bitmap!!.getPixel(600, 400), 4, "background")
        near(0xE63C28, s.bitmap!!.getPixel(3 * 32 + 32, 232), 6, "square")
    }

    @Test fun b_h264ThereAndBack() {
        val enc = AndroidEncoder.create(640, 480)!!
        val dec = AndroidDecoder(640, 480)
        val stream = ArrayList<Pair<Int, ByteArray>>()
        var last = -1
        for (i in 0 until 14) {
            for (d in enc.encode(nv12(picture(i)), i, 4_000_000)) {
                stream.add(d)
                for ((id, p) in dec.decode(d.second, d.first)) { checkPicture(id, p, "Android"); last = id }
            }
            Thread.sleep(30)
        }
        tell("CODEC ${enc.name} gpu=${enc.hardware} pictures=${stream.size} last=$last")
        assertTrue("last $last", last >= 9)
        enc.close(); dec.close()
        // for the Windows check
        val o = java.io.ByteArrayOutputStream()
        for ((id, d) in stream) { o.write(ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN).putInt(id).putInt(d.size).array()); o.write(d) }
        Base64.encodeToString(o.toByteArray(), Base64.NO_WRAP).chunked(3000).forEach { tell("SAMPLE $it") }
        tell("SAMPLE-END")
    }

    @Test fun c_h264FromWindows() {
        val all = try { ins.context.assets.open("windows-h264.bin").use { it.readBytes() } } catch (_: java.io.IOException) { null }
        assumeTrue("no sample from Windows", all != null)
        val b = ByteBuffer.wrap(all!!).order(ByteOrder.LITTLE_ENDIAN)
        val dec = AndroidDecoder(640, 480)
        var last = -1
        while (b.hasRemaining()) {
            val id = b.int
            val d = ByteArray(b.int).also { b.get(it) }
            for ((n, p) in dec.decode(d, id)) { checkPicture(n, p, "Windows"); last = n }
            Thread.sleep(20)
        }
        dec.close()
        tell("WINDOWS last=$last")
        assertTrue("last $last", last >= 9)
    }

    // ---------- this phone helps a PC ----------

    @Test fun da_helpsAPc() {
        val pc = args.getString("pc") ?: ""
        assumeTrue(pc != "")
        dev.executeShellCommand("pm grant ${ctx.packageName} android.permission.RECORD_AUDIO")
        Prefs.server = server
        ctx.startActivity(Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        find(By.clazz("android.widget.EditText"), "address field")
        shot("home")
        find(By.text("Turn on"), "Turn on (Accessibility)").click()
        shot("accessibility")
        find(By.text("Close"), "Close").click()
        find(By.text("Get DeskReach for Windows"), "the Windows link").click()
        find(By.text("Send"), "Send")
        shot("windows-link")
        dev.pressBack()
        Thread.sleep(800)
        find(By.clazz("android.widget.EditText"), "address field").text = pc
        find(By.text("Connect"), "Connect").click()
        find(By.text("How do you want to connect?"), "password question", 40000)
        find(By.clazz("android.widget.EditText"), "password field").text = "correct horse"
        dev.waitForIdle()
        find(By.text("Connect"), "Connect").click()
        until("picture of the PC", 30) { Viewing.sink.bitmap != null && Viewing.message == null }
        tell("DO host move")
        until("last colour") { val p = Viewing.sink.bitmap!!.getPixel(50, 50); abs((p shr 16 and 255) - 60) + abs((p shr 8 and 255) - 55) + abs((p and 255) - 200) < 24 }
        shot("viewer")
        // tap = click where the pointer is
        dev.click(dev.displayWidth / 2, dev.displayHeight / 2)
        Thread.sleep(700)
        find(By.text("Keyboard"), "Keyboard").click()
        Thread.sleep(1500)
        shot("viewer-keys")
        find(By.text("Ctrl"), "Ctrl key").click()
        find(By.text("Esc"), "Esc key").click()
        Thread.sleep(700)
        tell("DO expect 0100800080 02000001 1100000001 1B00000001")
        find(By.text("Chat"), "Chat").click()
        find(By.clazz("android.widget.EditText"), "chat field").text = "hello"
        find(By.desc("Send"), "Send").click()
        find(By.text("pong:hello"), "answer")
        shot("viewer-chat")
        dev.pressBack()
        Thread.sleep(800)
        dev.pressBack(); Thread.sleep(800)
        if (!dev.hasObject(By.text("End the connection?"))) dev.pressBack()
        find(By.text("End the connection?"), "the question")
        find(By.text("End").hasParent(By.clickable(true)).clazz("android.widget.TextView"), "End")
        dev.findObjects(By.text("End")).last().click()
        until("ended") { Viewing.session == null }
        tell("DO host-end")
    }

    @Test fun dd_theOtherPersonEndsIt() {
        val pc = args.getString("pc") ?: ""
        assumeTrue(pc != "")
        Prefs.server = server
        ctx.startActivity(Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        find(By.text("Get help on this phone"), "the home screen")
        ui.post { Viewing.open(ctx, pc) }
        until("the password question", 40) { Viewing.askPassword != null }
        ui.post { Viewing.answerPassword(Credential("password", "correct horse")) }
        until("connected", 30) { Viewing.session != null && Viewing.message == null }
        tell("DO host stop")
        find(By.textContains("Host PC ended the connection."), "who ended it", 6000)
        shot("viewer-ended")
        find(By.text("Get help on this phone"), "home again, by itself", 20000)
        assertFalse(Viewing.active)
    }

    // ---------- a PC helps this phone ----------

    private fun allowThem() {
        find(By.text("Let this person connect?"), "the question", 60000)
        shot("consent")
        val allow = find(By.text("Allow"), "Allow")
        allow.click()
        val start = Pattern.compile("(?i)start now|start|share screen|start recording")
        dev.wait(Until.findObject(By.text(start)), 10000) ?: run { shot("missing"); fail("Android's question didn't come") }
        shot("android-question")
        dev.findObjects(By.text(start)).last().click()
        until("connected", 30) { com.polemarxos.deskreach.host.HostState.peerName != null }
    }


    @Test fun e_isHelped() {
        assumeTrue(server != "")
        Prefs.server = server
        Prefs.name = "Test phone"
        val me = "${ctx.packageName}/com.polemarxos.deskreach.host.TouchService"
        for (c in listOf("pm grant ${ctx.packageName} android.permission.POST_NOTIFICATIONS", "settings put secure enabled_accessibility_services $me", "settings put secure accessibility_enabled 1")) dev.executeShellCommand(c)
        until("touch service") { com.polemarxos.deskreach.host.TouchService.instance != null }
        ctx.startActivity(Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TASK))
        find(By.checkable(true), "the switch").click()
        find(By.text("Ready"), "Ready", 30000)
        tell("PHONE ${Prefs.address}")
        allowThem()
        tell("DO wait")
        Thread.sleep(1500)
        shot("helped")
        tell("DO compare")
        Thread.sleep(2500)

        fun at(p: Point) = "${p.x * 65535L / dev.displayWidth}|${p.y * 65535L / dev.displayHeight}"
        val field = find(By.clazz("android.widget.EditText"), "address field")
        tell("DO tap|${at(field.visibleCenter)}")
        until("the tap") { dev.findObject(By.clazz("android.widget.EditText"))?.isFocused == true }
        Thread.sleep(1500)
        tell("DO type|1234")
        until("the typing") { dev.findObject(By.clazz("android.widget.EditText"))?.text == "1234" }
        tell("DO key|8")
        until("Backspace") { dev.findObject(By.clazz("android.widget.EditText"))?.text == "123" }
        shot("typed")

        ctx.startActivity(Intent(android.provider.Settings.ACTION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        find(By.pkg("com.android.settings"), "Settings")
        Thread.sleep(2000)
        fun texts() = dev.findObjects(By.pkg("com.android.settings").clazz("android.widget.TextView")).mapNotNull { try { it.text } catch (_: Exception) { null } }.toSet()
        val before = texts()
        tell("DO drag|32000|50000|32000|20000")
        Thread.sleep(3000)
        val after = texts()
        assertTrue("the drag scrolled: $before / $after", (after - before).size >= 2)
        shot("bar")
        tell("DO phone|2")
        until("Home") { !dev.hasObject(By.pkg("com.android.settings").depth(0)) }

        tell("DO copy|${Storage.folder.path}")
        until("the copied file", 40) { File(Storage.folder, "in").listFiles()?.any { it.length() == 5_000_001L } == true }
        Thread.sleep(3000)
        tell("DO chat|hello phone")
        until("chat") { com.polemarxos.deskreach.host.HostState.chat.any { it.text == "hello phone" } }
        find(By.text("Stop"), "Stop on the bar").click()
        until("stopped") { com.polemarxos.deskreach.host.HostState.peerName == null }
        tell("DO closed")
        Thread.sleep(1500)

        // again, and this time the helper leaves: the phone says so
        dev.pressHome()
        ctx.startActivity(Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        find(By.text("Get help on this phone"), "the home screen")
        tell("PHONE ${Prefs.address}")
        allowThem()
        tell("DO wait")
        Thread.sleep(1500)
        tell("DO leave")
        until("the helper left", 5) { com.polemarxos.deskreach.host.HostState.peerName == null }
        dev.openNotification()
        find(By.text("Windows disconnected"), "the notification")
        shot("disconnected")
        dev.pressBack()
        HostService.turnOff(ctx)
        until("off") { !com.polemarxos.deskreach.host.HostState.on }
    }
}
