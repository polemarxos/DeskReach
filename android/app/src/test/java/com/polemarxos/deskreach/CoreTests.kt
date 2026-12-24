package com.polemarxos.deskreach

import com.polemarxos.deskreach.core.*
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.File
import java.nio.file.Files

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = android.app.Application::class)
class CoreTests {
    @Test fun `addresses are cleaned and checked`() {
        val id = Identity.create().id
        assertTrue(DeskId.isValid(id))
        assertEquals(id, DeskId.normalize(" " + id.replace(" ", "-")))
        assertFalse(DeskId.isValid("1234 567"))
        assertFalse(DeskId.isValid(""))
        assertFalse(DeskId.isValid("123456789"))
    }

    @Test fun `a kept identity keeps its address`() {
        val a = Identity.create()
        val b = Identity.import(a.export())
        assertEquals(a.id, b.id)
        assertTrue(Identity.verify(a.publicKey, byteArrayOf(1, 2), b.sign(byteArrayOf(1, 2))))
        assertFalse(Identity.verify(a.publicKey, byteArrayOf(1, 3), b.sign(byteArrayOf(1, 2))))
    }

    @Test fun `file names can't leave the folder`() {
        val d = Files.createTempDirectory("dr").toFile()
        for (bad in listOf("../x", "a/../../x", "", "a//b", "C:x", "a\\..\\..\\x", "x\u0000")) assertThrows(bad, java.io.IOException::class.java) { FileAgent.safeTarget(d, bad) }
        assertEquals(File(d, "a/b.txt").canonicalPath, FileAgent.safeTarget(d, "a\\b.txt").canonicalPath)
    }

    @Test fun `input is read back, rubbish is not`() {
        val s = InputStep.read(InputStep.wheel(-240).bytes())!!
        assertEquals(-240, s.signedA)
        assertEquals(3, InputStep.read(InputStep.key(0x25, true).bytes())!!.c)
        assertNull(InputStep.read(ByteArray(7)))
        assertNull(InputStep.read(ByteArray(3)))
    }

    @Test fun `files and clipboard need permission, unknown messages are not passed on`() {
        assertEquals(Permission.FILES, neededPermission(Kind.JSON, "get"))
        assertEquals(Permission.CLIPBOARD, neededPermission(Kind.JSON, "clip"))
        assertNull(neededPermission(Kind.JSON, "quality"))
    }

    @Test fun `colours survive the trip through video`() {
        val f = RawFrame().apply { resize(70, 66) }
        for (i in f.data.indices) f.data[i] = 0xFF shl 24 or (0x3C shl 16) or (0x37 shl 8) or 0xC8
        val n = Nv12(70, 66)
        n.from(f, 0, 0, 64, 64); n.from(f, 64, 0, 64, 64); n.from(f, 0, 64, 64, 64); n.from(f, 64, 64, 64, 64)
        val out = IntArray(70 * 66)
        n.toArgb(out, 0, 0, 70, 66)
        for (p in out) for ((a, b) in listOf((p shr 16 and 255) to 0xC8, (p shr 8 and 255) to 0x37, (p and 255) to 0x3C)) assertTrue(Integer.toHexString(p), kotlin.math.abs(a - b) <= 2)
    }

    @Test fun `bad screen messages are refused`() {
        val d = ScreenDecoder(com.polemarxos.deskreach.view.BitmapSink())
        assertThrows(java.io.IOException::class.java) { d.apply(ByteArray(10)) }
        assertThrows(java.io.IOException::class.java) { d.apply(ByteArray(40)) }
        val m = ByteArray(40).also { it[6] = 100; it[8] = 100; it[10] = 127 }        // x outside
        assertThrows(java.io.IOException::class.java) { d.apply(m) }
    }

    @Test fun `every error has words in both languages`() {
        for (g in listOf(false, true)) {
            Lang.greek = g
            for (c in listOf("offline", "blocked", "server", "identity", "refused", "busy", "quiet", "locked", "password", "ticket", "?")) assertTrue(c, explain(c, "x").length > 10)
        }
        Lang.greek = false
        assertEquals("chat", JSONObject(chatMessage("x").toString()).getString("t"))
    }
}
