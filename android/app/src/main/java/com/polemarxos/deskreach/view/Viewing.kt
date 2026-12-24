package com.polemarxos.deskreach.view

import android.content.Context
import android.content.Intent
import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.OpenableColumns
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.polemarxos.deskreach.*
import com.polemarxos.deskreach.core.*
import org.json.JSONObject
import java.util.Base64
import java.util.concurrent.SynchronousQueue
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

/** The connection to another device; lives outside the activity, so turning the phone changes nothing. State on the main thread. */
object Viewing {
    /** Text over the picture while there is none; null = connected. */
    var message by mutableStateOf<String?>(null)
    var mayRetry by mutableStateOf(false)
    var working by mutableStateOf(false)
    var hint by mutableStateOf("")
    /** The password question: reason of the last refusal; null = not asked. */
    var askPassword by mutableStateOf<String?>(null)
    var askWait by mutableStateOf(0)
    var title by mutableStateOf("")
    var status by mutableStateOf("")
    var session by mutableStateOf<ViewerSession?>(null)
    var companion by mutableStateOf(false)
    var screens by mutableStateOf<List<JSONObject>>(emptyList())
    var currentScreen by mutableStateOf(0)
    var soundOn by mutableStateOf(false)
    var micOn by mutableStateOf(false)
    var quality by mutableStateOf(0)
    val chat = mutableStateListOf<ChatLine>()
    var unread by mutableStateOf(0)
    var targetId = ""; private set
    var sink = BitmapSink(); private set
    var view: RemoteView? = null
    var files: FileAgent? = null; private set
    private var audio: AudioHub? = null
    private var clip: ClipboardSync? = null
    private val answers = SynchronousQueue<List<Credential?>>()
    private var password: String? = null
    private var ticket: ByteArray? = null
    @Volatile private var run = 0
    val active: Boolean get() = working || session != null

    fun open(c: Context, id: String) {
        val n = DeskId.normalize(id)
        if (n != targetId || !active) {
            close()
            targetId = n
            password = null; ticket = null
            chat.clear(); unread = 0; soundOn = false; quality = 0
            title = Prefs.devices.find { it.id == n }?.label ?: n
            connect(false, 0)
        }
        c.startActivity(Intent(c, ViewerActivity::class.java).apply { if (c !is android.app.Activity) addFlags(Intent.FLAG_ACTIVITY_NEW_TASK) })
    }

    fun retry() { ticket = null; connect(false, 0) }

    private fun stepText(p: String) = when (p) {
        "prepare", "search" -> L("Looking for the other device...", "Αναζήτηση της άλλης συσκευής...")
        "connect" -> L("Found it. Opening a direct connection...", "Βρέθηκε. Άνοιγμα απευθείας σύνδεσης...")
        "secure" -> L("Checking that it is the right device...", "Έλεγχος ότι είναι η σωστή συσκευή...")
        else -> L("Waiting for someone to press Allow there...", "Αναμονή να πατήσει κάποιος Αποδοχή εκεί...")
    }

    /** [coming] = back after a dropped line, for so many seconds. */
    private fun connect(coming: Boolean, seconds: Int) {
        val my = ++run
        working = true; mayRetry = false
        if (!coming) message = stepText("search")
        val gone = { my != run }
        thread(isDaemon = true, name = "connect") {
            val until = System.nanoTime() + seconds * 1_000_000_000L
            while (!gone()) {
                val fail: ConnectException = try {
                    val show = { p: String -> ui.post { if (!gone() && !coming) message = stepText(p) }; Unit }
                    val peer = Connector.connect(targetId, Prefs.identity, Prefs.name, Prefs.server, show, gone)
                    val known = Prefs.devices.find { it.id == targetId }?.key ?: ""
                    if (known != "" && known != peer.peerKey) { peer.close("another key"); throw ConnectException("identity", "The key of this address has changed.") }
                    val s = BitmapSink()
                    val v = ViewerSession.signIn(peer, s, Prefs.useH264, show) { pw, last, wait -> choose(coming, pw, last, wait, gone) }
                    ui.post { if (gone()) v.leave() else connected(v, s, my) }
                    return@thread
                } catch (_: InterruptedException) {
                    ui.post { if (!gone()) { working = false; message = L("Not connected.", "Χωρίς σύνδεση."); mayRetry = true } }
                    return@thread
                } catch (e: ConnectException) { e } catch (e: Exception) { Log.write("Connecting failed", e); ConnectException("lost", e.message ?: "", e) }
                if (coming && System.nanoTime() < until && fail.code in listOf("offline", "lost", "server", "blocked", "busy")) { Thread.sleep(3000); continue }
                ui.post { if (!gone()) { working = false; message = explain(fail.code, fail.message ?: ""); mayRetry = true } }
                return@thread
            }
        }
    }

    private fun choose(coming: Boolean, canPassword: Boolean, last: String, wait: Int, gone: () -> Boolean): Credential? {
        ticket?.let { if (coming) { ticket = null; return Credential("ticket", ticket = it) } }
        password?.let { if (canPassword && last != "password" && wait == 0) return Credential("password", it) }
        if (!canPassword) return if (coming) null else Credential("ask")
        ui.post { askWait = wait; askPassword = last }
        while (!gone()) {
            val a = answers.poll(200, TimeUnit.MILLISECONDS) ?: continue
            return a[0].also { password = it?.password?.takeIf { p -> it.how == "password" && p != "" } }
        }
        return null
    }

    /** From the password dialog; null = cancelled. */
    fun answerPassword(c: Credential?) {
        askPassword = null
        thread(isDaemon = true) { answers.offer(listOf(c), 1, TimeUnit.SECONDS) }
    }

    private fun connected(v: ViewerSession, s: BitmapSink, my: Int) {
        sink = s
        ticket = v.ticket
        session = v
        companion = v.companion
        working = false
        Prefs.remember(targetId, v.peer.peerName, v.peer.peerKey)
        title = Prefs.devices.find { it.id == targetId }?.label ?: v.peer.peerName
        val f = FileAgent(false, Storage.folder, { v.peer.sendJson(it) }, { v.peer.sendFile(it) })
        val a = AudioHub { v.peer.send(Kind.VOICE, it) }
        files = f; audio = a
        if (v.permissions and Permission.CLIPBOARD != 0 && Prefs.clipboard) clip = ClipboardSync { m -> v.peer.sendJson(m) }.also { it.start() }
        view?.let { attach(it) }
        hint = if (v.mayControl) "" else L("View only: you can see it but not control it.", "Μόνο προβολή: βλέπεις αλλά δεν χειρίζεσαι.")
        v.listener = object : ViewerSession.Listener {
            override fun onPicture(u: ScreenDecoder.Update) {
                view?.postInvalidate()
                if (message != null) ui.post { if (session === v) message = null }
            }
            override fun onNotice(m: JSONObject) { ui.post { if (session === v) notice(v, m) } }
            override fun onCompanion(kind: Int, data: ByteArray, json: JSONObject?) {
                when (kind) {
                    Kind.FILE -> f.onData(data)
                    Kind.VOICE -> a.playVoice(data)
                    Kind.SOUND -> if (soundOn) a.playSound(data)
                    else -> when (Json.str(json, "t")) {
                        "chat" -> ui.post { chat.add(ChatLine(v.peer.peerName, Json.str(json, "text").take(4000), false)); unread++ }
                        "clip" -> ui.post { clip?.receive(json!!) }
                        else -> f.onJson(json!!)
                    }
                }
            }
            override fun onClosed(reason: String) { f.close(); a.close(); ui.post { if (session === v && run == my) lost(v, reason) } }
        }
        v.start()
        try { App.ctx.startService(Intent(App.ctx, ViewService::class.java)) } catch (_: Exception) {}       // back in the background: goes without
        if (quality != 0) v.command("quality", quality)
        if (soundOn) { soundOn = false; toggleSound() }
        tick(v)
    }

    private fun tick(v: ViewerSession) {
        if (session !== v) return
        status = "${v.pingMs} ms  ${if (v.peer.via.contains("UDP")) "UDP" else "TCP"}  ${v.codec}"
        ui.postDelayed({ tick(v) }, 1000)
    }

    /** A new or turned activity shows the picture. */
    fun attach(rv: RemoteView) {
        view = rv
        rv.sink = sink
        rv.phone = session?.isPhone == true
        rv.touchpad = Prefs.touchpad
        rv.send = { s -> session?.input(s) }
        rv.invalidate()
    }

    private fun notice(v: ViewerSession, m: JSONObject) {
        when (Json.str(m, "t")) {
            "screens" -> { screens = v.screens; currentScreen = v.currentScreen }
            "comp" -> companion = v.companion
            "cur" -> {
                val png = Json.str(m, "png")
                val b = if (png == "") null else try { Base64.getDecoder().decode(png).let { BitmapFactory.decodeByteArray(it, 0, it.size) } } catch (_: Exception) { null }
                view?.setPointer(b, Json.int(m, "hx").toInt(), Json.int(m, "hy").toInt(), Json.int(m, "x").toInt(), Json.int(m, "y").toInt(), Json.bool(m, "v"), !v.mayControl)
            }
            "blocked" -> hint = if (!Json.bool(m, "v")) "" else if (v.isPhone) L("That phone's screen can't be shown right now.", "Η οθόνη εκείνου του κινητού δεν φαίνεται τώρα.")
                else L("That PC shows an administrator question or is locked. Someone there must answer it, or turn on Administrator windows.", "Εκείνο το PC δείχνει ερώτηση διαχειριστή ή είναι κλειδωμένο. Πρέπει να απαντήσει κάποιος εκεί ή να ανοίξει τα Παράθυρα διαχειριστή.")
        }
    }

    private fun lost(v: ViewerSession, reason: String) {
        Log.write("Session ended: $reason ${v.goodbye}")
        endParts()
        when (v.goodbye) {
            "stopped" -> { mayRetry = true; closeIn(run, 8, title + L(" ended the connection.", ": τερμάτισε τη σύνδεση.")) }
            "restart" -> { message = L("The PC is restarting. It will be back here by itself...", "Το PC κάνει επανεκκίνηση. Θα ξανασυνδεθεί μόνο του..."); connect(true, 840) }
            else -> { message = L("The connection was lost. Coming back...", "Η σύνδεση χάθηκε. Επανασύνδεση..."); connect(true, if (v.isPhone) 50 else 270) }
        }
    }

    /** The connection is over, so this screen goes too, unless the user tries again (that changes [run]). */
    private fun closeIn(my: Int, seconds: Int, text: String) {
        if (my != run) return
        if (seconds <= 0) {
            close()
            android.widget.Toast.makeText(App.ctx, text, android.widget.Toast.LENGTH_LONG).show()
            return
        }
        message = text + "\n\n" + L("This closes in $seconds s", "Κλείνει σε $seconds δευτ.")
        ui.postDelayed({ closeIn(my, seconds - 1, text) }, 1000)
    }

    private fun endParts() {
        App.ctx.stopService(Intent(App.ctx, ViewService::class.java))
        view?.release()
        session = null
        clip?.stop(); clip = null
        audio?.close(); audio = null
        files?.close(); files = null
        micOn = false; hint = ""; companion = false
    }

    /** Leaves for good. */
    fun close() {
        run++
        askPassword = null
        val s = session
        endParts()
        working = false; message = null
        s?.leave()
    }

    // ---------- buttons ----------

    fun toggleSound() {
        val s = session ?: return
        soundOn = !soundOn
        s.command("snd", soundOn)
    }
    /** False = no microphone. */
    fun toggleMic(): Boolean {
        val a = audio ?: return true
        val ok = a.setMic(!a.micOn)
        micOn = a.micOn
        return ok
    }
    fun sendChat(text: String) { chat.add(ChatLine(L("You", "Εσύ"), text, true)); session?.peer?.sendJson(chatMessage(text)) }
    fun pickScreen(n: Int) { session?.command("screen", n, "n") }
    fun pickQuality(n: Int) { quality = n; session?.command("quality", n) }
    fun setH264(v: Boolean) { Prefs.useH264 = v; session?.setVideo(v) }
    fun setClipboard(v: Boolean) {
        Prefs.clipboard = v
        clip?.stop(); clip = null
        val s = session ?: return
        if (v && s.permissions and Permission.CLIPBOARD != 0) clip = ClipboardSync { m -> s.peer.sendJson(m) }.also { it.start() }
    }
    fun focused() { clip?.check() }
    fun paused(v: Boolean) { session?.command("pause", v) }

    // ---------- files ----------

    class Copy(val name: String) {
        var text by mutableStateOf("")
        var part by mutableStateOf(0f)
        var done by mutableStateOf(false)
        @Volatile var cancelled = false
    }
    var copy by mutableStateOf<Copy?>(null)

    private fun work(name: String, body: (Copy, FileAgent) -> String) {
        val f = files ?: return
        val c = Copy(name)
        copy = c
        thread(isDaemon = true, name = "copy") {
            val end = try { body(c, f) } catch (_: InterruptedException) { L("Cancelled.", "Ακυρώθηκε.") } catch (e: Exception) { e.message ?: L("The copy failed.", "Η αντιγραφή απέτυχε.") }
            ui.post { c.text = end; c.done = true; if (!c.cancelled) c.part = 1f }
        }
    }

    private fun progress(c: Copy, n: Int, count: Int, name: String, before: Long, total: Long): (Long) -> Unit {
        var shown = 0L
        return { b ->
            val t = System.nanoTime()
            if (t - shown > 100_000_000) { shown = t; ui.post { if (!c.done) { c.text = "${n + 1}/$count  $name"; c.part = if (total > 0) ((before + b).toFloat() / total).coerceIn(0f, 1f) else 0f } } }
        }
    }

    fun download(items: List<RemoteItem>) = work(L("From the other device", "Από την άλλη συσκευή")) { c, f ->
        val jobs = items.flatMap { i ->
            if (!i.isFolder) listOf(i)
            else { val base = i.name.trimEnd('\\', '/').replace(":", ""); f.list(i.path, true).items.map { RemoteItem(base + "/" + it.name, it.path, false, it.size, it.modified) } }
        }
        val total = jobs.sumOf { it.size }
        var before = 0L
        var bad = 0
        jobs.forEachIndexed { n, j ->
            try { Storage.announce(f.download(j.path, Storage.folder, j.name, progress(c, n, jobs.size, j.name, before, total)) { c.cancelled }) }
            catch (e: InterruptedException) { throw e } catch (e: Exception) { bad++; Log.write("Copying ${j.name} failed", e) }
            before += j.size
        }
        if (bad == 0) L("${jobs.size} files are in Download/DeskReach.", "${jobs.size} αρχεία είναι στο Download/DeskReach.")
        else L("${jobs.size - bad} of ${jobs.size} files copied. Details are in the log.", "Αντιγράφηκαν ${jobs.size - bad} από ${jobs.size} αρχεία. Λεπτομέρειες στην καταγραφή.")
    }

    fun upload(c0: Context, uris: List<Uri>, folder: String, after: () -> Unit) = work(L("To the other device", "Προς την άλλη συσκευή")) { c, f ->
        class J(val uri: Uri, val name: String, val size: Long)
        val r = c0.applicationContext.contentResolver
        val jobs = uris.map { u ->
            var name = "file"; var size = -1L
            r.query(u, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { q -> if (q.moveToFirst()) { name = q.getString(0) ?: name; if (!q.isNull(1)) size = q.getLong(1) } }
            if (size < 0) size = r.openAssetFileDescriptor(u, "r")?.use { it.length } ?: -1
            J(u, name.map { if (it in "\\/:*?\"<>|" || it.code < 32) '_' else it }.joinToString(""), size)
        }
        val total = jobs.sumOf { maxOf(0, it.size) }
        var before = 0L
        jobs.forEachIndexed { n, j ->
            if (j.size < 0) throw java.io.IOException(L("The size of ${j.name} is unknown.", "Άγνωστο μέγεθος: ${j.name}."))
            r.openInputStream(j.uri)!!.use { f.upload(it, j.size, System.currentTimeMillis(), folder, j.name, progress(c, n, jobs.size, j.name, before, total)) { c.cancelled } }
            before += j.size
        }
        ui.post(after)
        if (folder == "") L("${jobs.size} files are in its Downloads folder.", "${jobs.size} αρχεία είναι στον φάκελο Λήψεις εκεί.") else L("${jobs.size} files sent.", "Στάλθηκαν ${jobs.size} αρχεία.")
    }
}
