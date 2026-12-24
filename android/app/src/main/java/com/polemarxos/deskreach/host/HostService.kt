package com.polemarxos.deskreach.host

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.IBinder
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.content.ContextCompat
import com.polemarxos.deskreach.*
import com.polemarxos.deskreach.core.*
import org.json.JSONObject
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

/** Someone asks to connect. */
class AskRequest(val name: String, val id: String) {
    val done = CountDownLatch(1)
    @Volatile var permissions: Int? = null
    @Volatile var resultCode = 0
    @Volatile var data: Intent? = null
    var open by mutableStateOf(true)
    /** The question is on the screen, so no notification is needed. */
    var seen = false
    fun answer(p: Int?, code: Int = 0, d: Intent? = null) { permissions = p; resultCode = code; data = d; done.countDown() }
}

/** What the screens show about this phone as the helped side (main thread). */
object HostState {
    var on by mutableStateOf(false)
    var online by mutableStateOf(false)
    var touch by mutableStateOf(false)
    var peerName by mutableStateOf<String?>(null)
    var permissions by mutableStateOf(0)
    var micOn by mutableStateOf(false)
    val chat = mutableStateListOf<ChatLine>()
    var request by mutableStateOf<AskRequest?>(null)
    var unread by mutableStateOf(0)

    fun sync(s: TouchService) = s.showBar(peerName)
}

/**
 * Runs only while "Get help on this phone" is on: waits at the meeting point, asks the user, and shares the screen while
 * someone is connected. Always visible as a notification.
 */
class HostService : Service(), HostEngine.Host {
    companion object {
        private const val CH_ON = "on"
        private const val CH_ASK = "ask"
        private const val ID_ON = 1
        const val ID_ASK = 2
        private const val ID_CHAT = 3
        private const val ID_END = 4
        @SuppressLint("StaticFieldLeak") private var me: HostService? = null

        fun turnOn(c: Context) = ContextCompat.startForegroundService(c, Intent(c, HostService::class.java))
        fun turnOff(c: Context) = c.stopService(Intent(c, HostService::class.java))
        fun stopSession() { thread(isDaemon = true) { me?.engine?.stopSession() } }
        fun sendChat(text: String) { HostState.chat.add(ChatLine(L("You", "Εσύ"), text, true)); thread(isDaemon = true) { me?.engine?.sendJson(chatMessage(text)) } }
        fun toggleMic(): Boolean {
            val a = me?.audio ?: return false
            val ok = a.setMic(!a.micOn)
            HostState.micOn = a.micOn
            return ok
        }
        fun checkClipboard() { me?.clip?.check() }
    }

    @Volatile private var engine: HostEngine? = null
    private var projection: MediaProjection? = null
    private var screen: ProjectionScreen? = null
    @Volatile private var files: FileAgent? = null
    private var clip: ClipboardSync? = null
    private var audio: AudioHub? = null

    override fun onBind(i: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        me = this
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CH_ON, L("Ready for help", "Έτοιμο για βοήθεια"), NotificationManager.IMPORTANCE_LOW))
        nm.createNotificationChannel(NotificationChannel(CH_ASK, L("Someone wants to connect", "Κάποιος θέλει να συνδεθεί"), NotificationManager.IMPORTANCE_HIGH))
    }

    override fun onStartCommand(i: Intent?, flags: Int, id: Int): Int {
        if (i?.action == "stop") { stopSession(); return START_NOT_STICKY }
        if (i?.action == "off") { stopSelf(); return START_NOT_STICKY }
        try { foreground(false) } catch (e: Exception) { Log.write("Android didn't let the service start", e); stopSelf(); return START_NOT_STICKY }
        if (engine == null) {
            HostState.on = true
            thread(isDaemon = true) {
                val e = HostEngine(Prefs.identity, Prefs.name, AndroidJpeg, this)
                engine = e
                e.start(Prefs.server)
            }
        }
        return START_NOT_STICKY
    }

    private fun action(name: String): PendingIntent =
        PendingIntent.getService(this, name.hashCode(), Intent(this, HostService::class.java).setAction(name), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    private fun notification(): Notification {
        val peer = HostState.peerName
        val b = Notification.Builder(this, CH_ON).setSmallIcon(R.drawable.ic_mono).setOngoing(true)
            .setContentIntent(PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE))
            .setContentTitle(if (peer == null) L("Ready: you can be helped", "Έτοιμο: μπορούν να σε βοηθήσουν") else peer + L(" is connected to this phone", ": σε σύνδεση με αυτό το κινητό"))
        if (peer == null) b.addAction(Notification.Action.Builder(null, L("Turn off", "Κλείσιμο"), action("off")).build())
        else b.setColor(0xFFEF4444.toInt()).addAction(Notification.Action.Builder(null, L("Stop", "Διακοπή"), action("stop")).build())
        if (Build.VERSION.SDK_INT >= 31) b.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE)
        return b.build()
    }

    /** The kinds of foreground service grow only after the user has said yes to the screen (Android checks this). */
    private fun foreground(sharing: Boolean) {
        if (Build.VERSION.SDK_INT < 29) { startForeground(ID_ON, notification()); return }
        var type = if (Build.VERSION.SDK_INT >= 34) ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE else 0
        if (sharing) {
            type = type or ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION
            if (Build.VERSION.SDK_INT >= 30 && ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED)
                type = type or ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE
        }
        startForeground(ID_ON, notification(), type)
    }

    // ---------- the question ----------

    override fun ask(name: String, id: String, cancelled: () -> Boolean): Int? {
        if (getSystemService(android.app.KeyguardManager::class.java).isKeyguardLocked) return null       // nobody can answer
        val r = AskRequest(name, id)
        ui.post {
            HostState.request = r
            val open = Intent(this, ConsentActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            val pi = PendingIntent.getActivity(this, 1, open, PendingIntent.FLAG_IMMUTABLE)
            val n = Notification.Builder(this, CH_ASK).setSmallIcon(R.drawable.ic_mono).setAutoCancel(true).setCategory(Notification.CATEGORY_CALL)
                .setContentTitle(name + L(" wants to connect", ": θέλει να συνδεθεί")).setContentText(L("Tap to answer. Refuse if you don't know this person.", "Πάτησε για απάντηση. Αρνήσου αν δεν τον ξέρεις."))
                .setContentIntent(pi).setFullScreenIntent(pi, true).build()
            // Android may not let the question open by itself; then the notification asks
            ui.postDelayed({ if (r.open && !r.seen) getSystemService(NotificationManager::class.java).notify(ID_ASK, n) }, 700)
            try { startActivity(open) } catch (e: Exception) { Log.write("The question waits in the notification", e) }
        }
        val end = System.nanoTime() + 120_000_000_000L
        while (!r.done.await(200, TimeUnit.MILLISECONDS)) if (cancelled() || System.nanoTime() > end) break
        ui.post {
            r.open = false
            if (HostState.request === r) HostState.request = null
            getSystemService(NotificationManager::class.java).cancel(ID_ASK)
        }
        val p = r.permissions ?: return null
        if (r.resultCode != Activity.RESULT_OK || r.data == null) return null
        // the screen capture has to be opened on the main thread, right after the service says what it is for
        val ready = CountDownLatch(1)
        ui.post {
            try {
                closeScreen()
                foreground(true)
                val mp = getSystemService(MediaProjectionManager::class.java).getMediaProjection(r.resultCode, r.data!!)!!
                mp.registerCallback(object : MediaProjection.Callback() {
                    override fun onStop() { if (projection === mp) { Log.write("Screen sharing was ended by Android or the user"); stopSession(); ui.post { closeScreen() } } }
                }, ui)
                projection = mp
                screen = ProjectionScreen(this, mp)
            } catch (e: Exception) { Log.write("The screen can't be shared", e) }
            ready.countDown()
        }
        ready.await(10, TimeUnit.SECONDS)
        return p
    }

    override fun openScreen(): ScreenSource? = screen

    private fun closeScreen() {
        screen?.close(); screen = null
        val p = projection
        projection = null
        try { p?.stop() } catch (_: Exception) {}
    }

    override fun onOnline(v: Boolean) { ui.post { HostState.online = v } }

    override fun onSession(s: HostSession?) {
        files?.close()
        files = if (s == null) null else FileAgent(true, Storage.folder, { engine?.sendJson(it) }, { engine?.send(Kind.FILE, it) }, { Storage.roots() }) { f, arrived -> if (arrived) Storage.announce(f) }
        ui.post {
            clip?.stop(); clip = null
            audio?.close(); audio = null
            HostState.micOn = false
            HostState.peerName = s?.peer?.peerName
            HostState.permissions = s?.permissions ?: 0
            TouchService.instance?.showBar(HostState.peerName)
            val e = engine ?: return@post
            if (s != null) {
                HostState.chat.clear()
                getSystemService(NotificationManager::class.java).cancel(ID_END)
                HostState.unread = 0
                audio = AudioHub { e.send(Kind.VOICE, it) }
                if (s.permissions and Permission.CLIPBOARD != 0) clip = ClipboardSync { m -> thread(isDaemon = true) { e.sendJson(m) } }.also { it.start() }
                getSystemService(NotificationManager::class.java).notify(ID_ON, notification())
            } else {
                getSystemService(NotificationManager::class.java).notify(ID_ON, notification())
                tellEnd(e.lastEnd, e.lastName)
                // the same person may come back for a minute after a dropped line; then the sharing ends
                fun later() {
                    if (engine?.session != null || engine !== e) return
                    if (e.mayReturn()) ui.postDelayed({ later() }, 2000) else { closeScreen(); try { foreground(false) } catch (_: Exception) {} }
                }
                later()
            }
        }
    }

    /** Tells the user that nobody is connected any more. Nothing when they pressed Stop themselves. */
    private fun tellEnd(kind: String, name: String) {
        val title = when (kind) {
            "left" -> name + L(" disconnected", ": αποσυνδέθηκε")
            "lost" -> L("The connection with $name was lost", "Χάθηκε η σύνδεση με: $name")
            else -> return
        }
        val text = if (kind == "left") L("Nobody can see this phone now.", "Κανείς δεν βλέπει πια αυτό το κινητό.")
            else L("Sharing stops in a minute if they don't come back.", "Η κοινή χρήση σταματά σε ένα λεπτό, αν δεν ξανασυνδεθεί.")
        getSystemService(NotificationManager::class.java).notify(ID_END, Notification.Builder(this, CH_ASK).setSmallIcon(R.drawable.ic_mono).setAutoCancel(true).setTimeoutAfter(600_000)
            .setContentTitle(title).setContentText(text).setContentIntent(PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)).build())
        android.widget.Toast.makeText(this, title, android.widget.Toast.LENGTH_LONG).show()
    }

    override fun onCompanion(kind: Int, data: ByteArray, json: JSONObject?) {
        when (kind) {
            Kind.FILE -> files?.onData(data)
            Kind.VOICE -> audio?.playVoice(data)
            Kind.JSON -> when (Json.str(json, "t")) {
                "chat" -> ui.post { gotChat(Json.str(json, "text").take(4000)) }
                "clip" -> ui.post { clip?.receive(json!!) }
                "snd", "mic" -> {}
                else -> files?.onJson(json!!)
            }
        }
    }

    private fun gotChat(text: String) {
        val name = HostState.peerName ?: return
        HostState.chat.add(ChatLine(name, text, false))
        if (MainActivity.visible) return
        HostState.unread++
        getSystemService(NotificationManager::class.java).notify(ID_CHAT, Notification.Builder(this, CH_ASK).setSmallIcon(R.drawable.ic_mono).setAutoCancel(true)
            .setContentTitle(name).setContentText(text).setContentIntent(PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)).build())
    }

    override fun onDestroy() {
        me = null
        HostState.request?.answer(null)
        val e = engine
        engine = null
        thread(isDaemon = true) { e?.close() }
        files?.close(); clip?.stop(); audio?.close()
        closeScreen()
        TouchService.instance?.showBar(null)
        HostState.on = false; HostState.online = false; HostState.peerName = null; HostState.request = null
        super.onDestroy()
    }
}
