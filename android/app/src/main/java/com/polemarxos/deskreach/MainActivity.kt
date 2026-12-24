package com.polemarxos.deskreach

import android.Manifest
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import androidx.lifecycle.lifecycleScope
import com.polemarxos.deskreach.core.Log
import com.polemarxos.deskreach.core.Signaling
import com.polemarxos.deskreach.host.HostService
import com.polemarxos.deskreach.host.HostState
import com.polemarxos.deskreach.ui.*
import com.polemarxos.deskreach.view.Viewing
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import kotlin.concurrent.thread

class MainActivity : ComponentActivity() {
    companion object { @Volatile var visible = false }

    private var page by mutableStateOf("home")
    private var address by mutableStateOf("")
    private var devices by mutableStateOf(emptyList<SavedDevice>())
    private var version by mutableIntStateOf(0)            // settings changed
    private var windows by mutableStateOf(false)
    private var touchHelp by mutableStateOf(false)
    private var update by mutableStateOf<Updater.Release?>(null)
    private var updateText by mutableStateOf<String?>(null)

    private val notifyAsk = registerForActivityResult(ActivityResultContracts.RequestPermission()) { HostService.turnOn(this) }
    private val micAsk = registerForActivityResult(ActivityResultContracts.RequestPermission()) { if (it) mic() }
    private val storageAsk = registerForActivityResult(ActivityResultContracts.RequestPermission()) { version++ }

    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        enableEdgeToEdge(SystemBarStyle.dark(0), SystemBarStyle.dark(0))
        thread(isDaemon = true) { val a = Prefs.address; ui.post { address = a } }
        setContent { DeskReachTheme { Content() } }
        if (Prefs.checkUpdates && !BuildConfig.DEBUG && Updater.autoCheckDue(Prefs.lastCheck, System.currentTimeMillis())) lookForUpdate(false)
    }

    override fun onResume() { super.onResume(); visible = true; HostState.unread = 0; devices = Prefs.devices; version++ }
    override fun onPause() { super.onPause(); visible = false }
    override fun onWindowFocusChanged(v: Boolean) { super.onWindowFocusChanged(v); if (v) HostService.checkClipboard() }

    private fun mic() { if (!HostService.toggleMic()) toast(L("The microphone can't be used.", "Το μικρόφωνο δεν είναι διαθέσιμο.")) }
    private fun toast(t: String) = Toast.makeText(this, t, Toast.LENGTH_LONG).show()
    private fun has(p: String) = ContextCompat.checkSelfPermission(this, p) == PackageManager.PERMISSION_GRANTED

    private val home = object : HomeActions {
        override fun connect(id: String) = Viewing.open(this@MainActivity, id)
        override fun switchHost(v: Boolean) {
            if (!v) HostService.turnOff(this@MainActivity)
            else if (Build.VERSION.SDK_INT >= 33 && !has(Manifest.permission.POST_NOTIFICATIONS)) notifyAsk.launch(Manifest.permission.POST_NOTIFICATIONS)
            else HostService.turnOn(this@MainActivity)
        }
        override fun copyAddress() { getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("DeskReach", address)); if (Build.VERSION.SDK_INT < 33) toast(L("Copied", "Αντιγράφηκε")) }
        override fun shareAddress() = startActivity(Intent.createChooser(Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, L("My DeskReach address: ", "Η διεύθυνσή μου στο DeskReach: ") + address), null))
        override fun touchSettings() { if (HostState.touch) startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)) else touchHelp = true }
        override fun stop() = HostService.stopSession()
        override fun openChat() { page = "chat" }
        override fun mic() { if (has(Manifest.permission.RECORD_AUDIO)) this@MainActivity.mic() else micAsk.launch(Manifest.permission.RECORD_AUDIO) }
        override fun settings() { page = "settings" }
        override fun windowsApp() { windows = true }
        override fun rename(d: SavedDevice, name: String) { Prefs.devices = Prefs.devices.map { if (it.id == d.id) it.copy(label = name) else it }; devices = Prefs.devices }
        override fun remove(d: SavedDevice) { Prefs.devices = Prefs.devices.filter { it.id != d.id }; devices = Prefs.devices }
    }

    private val settings = object : SettingsActions {
        override fun name(v: String) { Prefs.name = v }
        override fun language(v: String) { Prefs.language = v; Lang.use(v); recreate() }
        override suspend fun server(v: String): String? {
            val url = Signaling.normalizeServer(v) ?: return L("This is not a valid address.", "Δεν είναι σωστή διεύθυνση.")
            val why = withContext(Dispatchers.IO) { try { if (Signaling.httpGet("$url/v1/health", 8000).contains("healthy")) null else "?" } catch (e: Exception) { e.message ?: "?" } }
            if (why != null) return L("No ntfy server answered there: ", "Δεν απάντησε διακομιστής ntfy: ") + why
            Prefs.server = url
            if (HostState.on && HostState.peerName == null) { HostService.turnOff(this@MainActivity); ui.postDelayed({ HostService.turnOn(this@MainActivity) }, 600) }
            return null
        }
        override fun h264(v: Boolean) { Prefs.useH264 = v; version++ }
        override fun clipboard(v: Boolean) { Prefs.clipboard = v; version++ }
        override fun updates(v: Boolean) { Prefs.checkUpdates = v; version++ }
        override fun allFiles() { if (Build.VERSION.SDK_INT >= 30) startActivity(Storage.allFilesIntent()) else storageAsk.launch(Manifest.permission.WRITE_EXTERNAL_STORAGE) }
        override fun checkNow() = lookForUpdate(true)
        override fun shareLog() {
            val f = File(File(cacheDir, "log").apply { mkdirs() }, "DeskReach-log.txt")
            f.writeText("DeskReach ${BuildConfig.VERSION_NAME}, Android ${Build.VERSION.RELEASE}, ${Build.MANUFACTURER} ${Build.MODEL}\n\n" + Log.text() + (if (Prefs.lastCrash != "") "\n\nLast crash:\n" + Prefs.lastCrash else ""))
            val u = FileProvider.getUriForFile(this@MainActivity, "$packageName.files", f)
            startActivity(Intent.createChooser(Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_STREAM, u).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION), null))
        }
        override fun back() { page = "home" }
    }

    private fun lookForUpdate(tell: Boolean) {
        lifecycleScope.launch {
            try {
                update = Updater.check()
                Prefs.lastCheck = System.currentTimeMillis()
                if (update == null && tell) toast(L("You have the newest version.", "Έχεις τη νεότερη έκδοση."))
            } catch (e: Exception) { Log.write("Update check failed", e); if (tell) toast(L("The check failed: ", "Ο έλεγχος απέτυχε: ") + e.message) }
        }
    }

    private fun installUpdate(r: Updater.Release) {
        if (!Updater.canInstall(this)) { startActivity(Updater.allowInstallIntent(this)); return }
        lifecycleScope.launch {
            try {
                updateText = "0%"
                val f = Updater.download(this@MainActivity, r) { updateText = "${(it * 100).toInt()}%" }
                Updater.install(this@MainActivity, f)
                update = null
            } catch (e: Exception) { Log.write("Update failed", e); toast(L("The update failed: ", "Η ενημέρωση απέτυχε: ") + e.message) }
            updateText = null
        }
    }

    @Composable
    private fun Content() {
        version
        if (page != "home") BackHandler { page = "home" }
        if (page == "chat" && HostState.peerName == null) page = "home"
        when (page) {
            "settings" -> SettingsScreen(SettingsState(Prefs.name, Prefs.language, Prefs.server, Prefs.useH264, Prefs.clipboard, Prefs.checkUpdates, Storage.all(), BuildConfig.VERSION_NAME), settings)
            "chat" -> Column(Modifier.fillMaxSize().background(C.Bg).safeDrawingPadding()) {
                TopBar(HostState.peerName ?: "Chat", { page = "home" })
                ChatPane(HostState.chat, { HostService.sendChat(it) }, Modifier.weight(1f))
            }
            else -> HomeScreen(HomeState(address, HostState.on, HostState.online, HostState.touch, HostState.peerName, HostState.permissions, HostState.micOn, HostState.unread, devices), home)
        }
        if (touchHelp) AlertDialog({ touchHelp = false }, title = { Text(L("Accessibility permission", "Άδεια προσβασιμότητας")) }, text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                Text(L("Lets the person you have allowed tap and type here, only while they are connected.", "Επιτρέπει σε όποιον έχεις αποδεχτεί να πατά και να γράφει εδώ, μόνο όσο είναι συνδεδεμένος."), color = C.Muted)
                Text(L("1. Open Accessibility, then Downloaded apps (or Installed apps), DeskReach, and turn it on.", "1. Άνοιξε την Προσβασιμότητα, μετά Ληφθείσες (ή Εγκατεστημένες) εφαρμογές, DeskReach, και ενεργοποίησέ το."), Modifier.padding(top = 14.dp))
                Big(L("Open Accessibility", "Άνοιγμα Προσβασιμότητας"), { startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)) }, Modifier.fillMaxWidth().padding(top = 8.dp))
                Text(L("2. Is it grey, or does Android refuse? Try once, then open App info, press the three dots at the top right and choose \"Allow restricted settings\". Then do step 1 again.", "2. Είναι γκρι ή το Android αρνείται; Δοκίμασε μία φορά, μετά άνοιξε τις Πληροφορίες εφαρμογής, πάτησε τις τρεις τελείες πάνω δεξιά και διάλεξε «Να επιτρέπονται οι περιορισμένες ρυθμίσεις». Μετά κάνε ξανά το βήμα 1."), Modifier.padding(top = 16.dp))
                Big(L("Open App info", "Πληροφορίες εφαρμογής"), { startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName"))) }, Modifier.fillMaxWidth().padding(top = 8.dp), color = C.Border)
                Text(L("If someone is already connected, they must connect again to get control.", "Αν κάποιος είναι ήδη συνδεδεμένος, πρέπει να συνδεθεί ξανά για να αποκτήσει χειρισμό."), Modifier.padding(top = 14.dp), color = C.Muted, style = MaterialTheme.typography.bodySmall)
            }
        }, confirmButton = { TextButton({ touchHelp = false }) { Text(L("Close", "Κλείσιμο")) } })
        if (HostState.touch) touchHelp = false
        if (windows) {
            val site = "polemarxos.github.io/app/deskreach"
            AlertDialog({ windows = false }, title = { Text(L("DeskReach for Windows", "DeskReach για Windows")) }, text = {
                Column {
                    Text(L("Open this address on the PC, or send it to the person you want to help:", "Άνοιξε αυτή τη διεύθυνση στο PC ή στείλ' την σε όποιον θέλεις να βοηθήσεις:"))
                    androidx.compose.foundation.text.selection.SelectionContainer { Text(site, Modifier.padding(top = 12.dp), color = C.BlueSoft, style = MaterialTheme.typography.titleMedium) }
                }
            }, confirmButton = { TextButton({
                windows = false
                startActivity(Intent.createChooser(Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, "https://$site/"), null))
            }) { Text(L("Send", "Αποστολή")) } }, dismissButton = { TextButton({ windows = false; startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://$site/"))) }) { Text(L("Open here", "Άνοιγμα εδώ")) } })
        }
        update?.let { r ->
            AlertDialog({ if (updateText == null) update = null }, title = { Text("DeskReach ${r.version}") }, text = { Text(updateText ?: L("A new version is ready.", "Υπάρχει νέα έκδοση.")) },
                confirmButton = { TextButton({ installUpdate(r) }, enabled = updateText == null) { Text(L("Update", "Ενημέρωση")) } }, dismissButton = { if (updateText == null) TextButton({ update = null }) { Text(L("Later", "Αργότερα")) } })
        }
    }
}
