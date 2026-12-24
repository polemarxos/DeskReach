package com.polemarxos.deskreach

import android.Manifest
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import androidx.core.content.ContextCompat
import com.polemarxos.deskreach.core.Json
import com.polemarxos.deskreach.core.Log
import com.polemarxos.deskreach.core.Root
import org.json.JSONObject
import java.io.File

val ui = Handler(Looper.getMainLooper())

/** Folders and the permissions they need. */
object Storage {
    /** Files that arrive: Download/DeskReach. */
    val folder: File get() = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "DeskReach")

    /** The user allowed browsing the whole storage. */
    fun all(): Boolean = if (Build.VERSION.SDK_INT >= 30) Environment.isExternalStorageManager() else canSave()

    fun canSave(): Boolean = Build.VERSION.SDK_INT >= 30 ||
        ContextCompat.checkSelfPermission(App.ctx, Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED

    fun allFilesIntent(): Intent = Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, Uri.parse("package:" + App.ctx.packageName))

    /** What the other person may browse. */
    fun roots(): List<Root> {
        val own = folder.also { it.mkdirs() }
        if (!all()) return listOf(Root("DeskReach", own))
        @Suppress("DEPRECATION") val main = Environment.getExternalStorageDirectory()
        return listOf(Root(L("Phone storage", "Μνήμη κινητού"), main)) +
            listOf("Download", "DCIM", "Pictures", "Documents").map { File(main, it) }.filter { it.isDirectory }.map { Root(it.name, it) }
    }

    /** Shows a new file in Gallery and the like. */
    fun announce(f: File) = MediaScannerConnection.scanFile(App.ctx, arrayOf(f.path), null, null)
}

/**
 * The same clipboard on both sides (text). Android lets an app read the clipboard only while it is on screen, so copies
 * made elsewhere are sent when DeskReach comes back to the front.
 */
class ClipboardSync(private val send: (JSONObject) -> Unit) {
    private val cm = App.ctx.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    private var last: String? = null
    private val listener = ClipboardManager.OnPrimaryClipChangedListener { check() }

    /** Main thread. What is there now is not sent. */
    fun start() { last = read(); cm.addPrimaryClipChangedListener(listener) }
    fun stop() = cm.removePrimaryClipChangedListener(listener)

    private fun read(): String? = try {
        val c = cm.primaryClip
        val private = Build.VERSION.SDK_INT >= 33 && c?.description?.extras?.getBoolean(android.content.ClipDescription.EXTRA_IS_SENSITIVE) == true
        if (c == null || c.itemCount == 0 || private) null else c.getItemAt(0).text?.toString()
    } catch (_: Exception) { null }

    /** Also when the app gets the focus. */
    fun check() {
        val t = read() ?: return
        if (t == last || t.isEmpty() || t.length > 1_000_000) return
        last = t
        send(Json.msg("clip").put("text", t))
    }

    fun receive(m: JSONObject) {
        val t = Json.str(m, "text")
        if (t.isEmpty()) return
        last = t
        try { cm.setPrimaryClip(ClipData.newPlainText("DeskReach", t)) } catch (e: Exception) { Log.write("Writing the clipboard failed", e) }
    }
}

class ChatLine(val name: String, val text: String, val mine: Boolean)

fun chatMessage(text: String): JSONObject = Json.msg("chat").put("text", text.take(4000))
