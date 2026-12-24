package com.polemarxos.deskreach.view

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.view.WindowManager
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import com.polemarxos.deskreach.*
import com.polemarxos.deskreach.core.*
import com.polemarxos.deskreach.ui.*
import kotlin.concurrent.thread

/** The other device's screen. */
class ViewerActivity : ComponentActivity() {
    private lateinit var remote: RemoteView
    private var folder by mutableStateOf<RemoteFolder?>(null)
    private var folderError by mutableStateOf("")

    private val micAsk = registerForActivityResult(ActivityResultContracts.RequestPermission()) { if (it) mic() }
    private val pick = registerForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { u ->
        val to = folder?.path ?: ""
        if (u.isNotEmpty()) Viewing.upload(this, u, to) { if (folder?.path == to) openFolder(to) }
    }
    private val saveAsk = registerForActivityResult(ActivityResultContracts.RequestPermission()) {}

    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        if (!Viewing.active && Viewing.message == null) { finish(); return }
        enableEdgeToEdge(SystemBarStyle.dark(0), SystemBarStyle.dark(0))
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        if (Build.VERSION.SDK_INT >= 28) window.attributes = window.attributes.apply { layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES }
        hideBars()
        remote = RemoteView(this)
        Viewing.attach(remote)
        setContent { DeskReachTheme { Content() } }
    }

    private fun hideBars() = WindowCompat.getInsetsController(window, window.decorView).run {
        systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        hide(WindowInsetsCompat.Type.systemBars())
    }

    private fun mic() { if (!Viewing.toggleMic()) Toast.makeText(this, L("The microphone can't be used.", "Το μικρόφωνο δεν είναι διαθέσιμο."), Toast.LENGTH_LONG).show() }

    private fun openFolder(path: String) {
        val f = Viewing.files ?: return
        thread(isDaemon = true) {
            try { val r = f.list(path); ui.post { folder = r; folderError = "" } } catch (e: Exception) { ui.post { folderError = e.message ?: "" } }
        }
    }

    @OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
    @Composable
    private fun Content() {
        var bar by remember { mutableStateOf(true) }
        var sheet by remember { mutableStateOf("") }          // "", "chat", "more"
        var files by remember { mutableStateOf(false) }
        var leaving by remember { mutableStateOf(false) }
        var restart by remember { mutableStateOf(false) }
        var mods by remember { mutableStateOf(setOf<Int>()) }
        var touchpad by remember { mutableStateOf(Prefs.touchpad) }
        val session = Viewing.session
        val perms = session?.permissions ?: 0
        val ime = WindowInsets.ime.getBottom(LocalDensity.current)
        val keys = ime > 0 && sheet == "" && !files && session != null
        var rowHeight by remember { mutableIntStateOf(0) }
        SideEffect { remote.bottomInset = if (keys) ime + (if (session?.isPhone == true) 0 else rowHeight) else 0 }

        Box(Modifier.fillMaxSize().background(Color.Black)) {
            AndroidView({ remote.also { v -> (v.parent as? android.view.ViewGroup)?.removeView(v); v.onModifiersUsed = { mods = emptySet() } } }, Modifier.fillMaxSize())
            if (Viewing.message == null && session != null) {
                Column(Modifier.align(Alignment.TopCenter).fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
                    if (bar) ViewerBar(
                        BarState(Viewing.title, Viewing.status, session.isPhone, session.mayControl, Viewing.companion && perms and Permission.FILES != 0, Viewing.companion && perms and Permission.SOUND != 0,
                            Viewing.companion, Viewing.soundOn, Viewing.micOn, Viewing.unread, keys),
                        { remote.showKeyboard(!keys) }, {
                            if (!Storage.canSave()) saveAsk.launch(Manifest.permission.WRITE_EXTERNAL_STORAGE)
                            files = true; if (folder == null) openFolder("")
                        }, { sheet = "chat"; Viewing.unread = 0 }, { Viewing.toggleSound() },
                        { if (ContextCompat.checkSelfPermission(this@ViewerActivity, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) mic() else micAsk.launch(Manifest.permission.RECORD_AUDIO) },
                        { sheet = "more" }, { bar = false }, { leaving = true })
                    else Box(Modifier.windowInsetsPadding(WindowInsets.displayCutout).padding(top = 2.dp).clip(RoundedCornerShape(bottomStart = 14.dp, bottomEnd = 14.dp)).background(C.Surface.copy(alpha = 0.6f)).clickable { bar = true }.padding(horizontal = 22.dp, vertical = 3.dp)) {
                        Icon(Icons.Default.KeyboardArrowDown, L("Show the buttons", "Εμφάνιση κουμπιών"), tint = C.Text)
                    }
                    if (Viewing.hint != "") Text(Viewing.hint, Modifier.fillMaxWidth().background(C.Amber).clickable { Viewing.hint = "" }.padding(10.dp), color = Color.Black, style = MaterialTheme.typography.bodySmall)
                }
                Column(Modifier.align(Alignment.BottomCenter).imePadding()) {
                    if (keys && !session.isPhone) Box(Modifier.onSizeChanged { rowHeight = it.height }) {
                        KeyRow(mods, { k -> mods = if (k in mods) mods - k else mods + k; remote.modifiers = mods.toMutableSet() }) { remote.key(it) }
                    }
                    if (session.isPhone && session.mayControl && !keys) Row(Modifier.fillMaxWidth().background(C.Surface.copy(alpha = 0.85f)), horizontalArrangement = Arrangement.SpaceEvenly) {
                        for ((n, icon, name) in listOf(Triple(3, Icons.Default.CropSquare, L("Recent apps", "Πρόσφατα")), Triple(2, Icons.Default.RadioButtonUnchecked, L("Home", "Αρχική")), Triple(1, Icons.Default.ChevronLeft, L("Back", "Πίσω"))))
                            IconButton({ session.input(InputStep.phone(n)) }) { Icon(icon, name) }
                    }
                }
            }
            Viewing.message?.let { MessageScreen(it, Viewing.working, Viewing.mayRetry, { Viewing.retry() }, { Viewing.close(); finish() }) }
        }

        if (files) {
            val c = Viewing.copy
            BackHandler { files = false }
            FilesScreen(Viewing.title, folder, folderError, c?.name, c?.text ?: "", c?.part ?: 0f, c?.done == true, { openFolder(it) }, { Viewing.download(it) }, { pick.launch(arrayOf("*/*")) }, { c?.cancelled = true }) { files = false }
            if (session == null) files = false
        } else BackHandler { if (Viewing.session == null) { Viewing.close(); finish() } else leaving = true }
        LaunchedEffect(session) { folder = null }
        // the other person ended it and the few seconds are over
        LaunchedEffect(Viewing.active, Viewing.message) { if (!Viewing.active && Viewing.message == null) finish() }

        if (sheet == "chat") {
            LaunchedEffect(Viewing.chat.size) { Viewing.unread = 0 }
            BackHandler { sheet = "" }
            Column(Modifier.fillMaxSize().background(C.Bg).safeDrawingPadding()) {
                TopBar(Viewing.title, { sheet = "" })
                ChatPane(Viewing.chat, { Viewing.sendChat(it) }, Modifier.weight(1f))
            }
        }
        if (sheet == "more" && session != null) ModalBottomSheet({ sheet = "" }, containerColor = C.Surface) {
            Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 18.dp).padding(bottom = 72.dp)) {
                if (session.mayControl && !session.isPhone) {
                    Text(L("How touch works", "Πώς λειτουργεί η αφή"), color = C.Muted, style = MaterialTheme.typography.labelLarge)
                    fun set(v: Boolean) { touchpad = v; Prefs.touchpad = v; remote.touchpad = v }
                    Choice(L("Like a touchpad", "Σαν touchpad"), L("The finger moves the pointer, a tap clicks", "Το δάχτυλο κινεί τον δείκτη, το άγγιγμα κάνει κλικ"), touchpad) { set(true) }
                    Choice(L("Direct touch", "Απευθείας αφή"), L("A tap clicks where you touch, hold and move to drag", "Κλικ εκεί που αγγίζεις, κράτα και σύρε για μετακίνηση"), !touchpad) { set(false) }
                    Text(L("Two fingers scroll, a pinch zooms, a two-finger tap is a right click.", "Δύο δάχτυλα: κύλιση. Τσίμπημα: μεγέθυνση. Άγγιγμα με δύο δάχτυλα: δεξί κλικ."), color = C.Muted, style = MaterialTheme.typography.bodySmall)
                    HorizontalDivider(Modifier.padding(vertical = 10.dp), color = C.Border)
                }
                if (Viewing.screens.size > 1) {
                    Text(L("Screen", "Οθόνη"), color = C.Muted, style = MaterialTheme.typography.labelLarge)
                    Viewing.screens.forEachIndexed { i, s -> Choice(L("Screen ", "Οθόνη ") + (i + 1), "${Json.int(s, "w")} x ${Json.int(s, "h")}", i == Viewing.currentScreen) { Viewing.pickScreen(i); sheet = "" } }
                    HorizontalDivider(Modifier.padding(vertical = 10.dp), color = C.Border)
                }
                Text(L("Picture", "Εικόνα"), color = C.Muted, style = MaterialTheme.typography.labelLarge)
                listOf(L("Automatic quality", "Αυτόματη ποιότητα"), L("Sharper", "Πιο καθαρά"), L("Faster", "Πιο γρήγορα")).forEachIndexed { i, t -> Choice(t, null, Viewing.quality == i) { Viewing.pickQuality(i) } }
                var h264 by remember { mutableStateOf(Prefs.useH264) }
                Toggle(L("Smooth video (H.264)", "Ομαλό βίντεο (H.264)"), null, h264) { h264 = it; Viewing.setH264(it) }
                if (perms and Permission.CLIPBOARD != 0) { var clip by remember { mutableStateOf(Prefs.clipboard) }; Toggle(L("Same clipboard on both", "Κοινό πρόχειρο"), null, clip) { clip = it; Viewing.setClipboard(it) } }
                if (session.mayControl && !session.isPhone) {
                    HorizontalDivider(Modifier.padding(vertical = 10.dp), color = C.Border)
                    if (session.admin) {
                        Quiet("Ctrl + Alt + Del", { session.command("cad"); sheet = "" }, Modifier.fillMaxWidth())
                        Quiet(L("Restart that PC...", "Επανεκκίνηση εκείνου του PC..."), { restart = true; sheet = "" }, Modifier.fillMaxWidth().padding(top = 8.dp))
                    } else Text(L("Ctrl+Alt+Del and restart need Administrator windows on that PC.", "Για Ctrl+Alt+Del και επανεκκίνηση χρειάζονται τα Παράθυρα διαχειριστή εκεί."), color = C.Muted, style = MaterialTheme.typography.bodySmall)
                }
            }
        }
        if (leaving) AlertDialog({ leaving = false }, title = { Text(L("End the connection?", "Τερματισμός σύνδεσης;")) }, confirmButton = { TextButton({ leaving = false; Viewing.close(); finish() }) { Text(L("End", "Τέλος"), color = C.Red) } },
            dismissButton = { TextButton({ leaving = false }) { Text(L("Stay", "Παραμονή")) } })
        if (restart) AlertDialog({ restart = false }, title = { Text(L("Restart the other PC?", "Επανεκκίνηση στο άλλο PC;")) },
            text = { Text(L("Programs there close, and unsaved work is lost. The connection comes back by itself.", "Τα προγράμματα εκεί κλείνουν και ό,τι δεν αποθηκεύτηκε χάνεται. Η σύνδεση επανέρχεται μόνη της.")) },
            confirmButton = { TextButton({ restart = false; session?.command("restart") }) { Text(L("Restart", "Επανεκκίνηση"), color = C.Red) } }, dismissButton = { TextButton({ restart = false }) { Text(L("Cancel", "Ακύρωση")) } })
        Viewing.askPassword?.let { why -> PasswordDialog(why, Viewing.askWait, { Viewing.answerPassword(null) }, { Viewing.answerPassword(Credential("ask")) }) { Viewing.answerPassword(Credential("password", it)) } }
    }

    @Composable
    private fun Choice(title: String, text: String?, on: Boolean, pick: () -> Unit) = Row(Modifier.fillMaxWidth().clickable(onClick = pick), verticalAlignment = Alignment.CenterVertically) {
        RadioButton(on, pick)
        Column { Text(title); if (text != null) Text(text, color = C.Muted, style = MaterialTheme.typography.bodySmall) }
    }

    override fun onWindowFocusChanged(v: Boolean) { super.onWindowFocusChanged(v); if (v) { hideBars(); Viewing.focused() } }
    override fun onStart() { super.onStart(); if (!Viewing.active && Viewing.message == null) finish() else Viewing.paused(false) }
    override fun onStop() { super.onStop(); if (::remote.isInitialized) remote.release(); if (!isChangingConfigurations) Viewing.paused(true) }
    override fun onDestroy() { if (::remote.isInitialized && Viewing.view === remote) Viewing.view = null; super.onDestroy() }
}
