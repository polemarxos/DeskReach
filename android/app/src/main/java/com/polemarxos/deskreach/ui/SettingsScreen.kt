package com.polemarxos.deskreach.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.polemarxos.deskreach.L
import kotlinx.coroutines.launch

class SettingsState(val name: String, val language: String, val server: String, val h264: Boolean, val clipboard: Boolean, val updates: Boolean, val allFiles: Boolean, val version: String)

interface SettingsActions {
    fun name(v: String) {}
    fun language(v: String) {}
    /** Tests and saves; the result as text. */
    suspend fun server(v: String): String? = null
    fun h264(v: Boolean) {}
    fun clipboard(v: Boolean) {}
    fun updates(v: Boolean) {}
    fun allFiles() {}
    fun checkNow() {}
    fun shareLog() {}
    fun back() {}
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen(s: SettingsState, a: SettingsActions) {
    var name by remember { mutableStateOf(s.name) }
    var server by remember { mutableStateOf(s.server) }
    var result by remember { mutableStateOf<String?>(null) }
    var ok by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    Column(Modifier.fillMaxSize().background(C.Bg).safeDrawingPadding()) {
        TopBar(L("Settings", "Ρυθμίσεις"), { a.back() })
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = 16.dp).widthIn(max = 640.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            Panel {
                Text(L("Your name", "Το όνομά σου"), fontWeight = FontWeight.SemiBold)
                Text(L("The other person sees it", "Το βλέπει ο άλλος"), color = C.Muted, style = MaterialTheme.typography.bodySmall)
                OutlinedTextField(name, { name = it.take(40); a.name(name) }, Modifier.fillMaxWidth().padding(top = 8.dp), singleLine = true, shape = RoundedCornerShape(12.dp), colors = fieldColors())
                Text(L("Language", "Γλώσσα"), Modifier.padding(top = 14.dp, bottom = 6.dp), fontWeight = FontWeight.SemiBold)
                val langs = listOf("" to L("Automatic", "Αυτόματα"), "en" to "English", "el" to "Ελληνικά")
                SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                    langs.forEachIndexed { i, (k, t) -> SegmentedButton(s.language == k, { a.language(k) }, SegmentedButtonDefaults.itemShape(i, 3), icon = {}) { Text(t, maxLines = 1, style = MaterialTheme.typography.labelMedium) } }
                }
            }
            Panel {
                Toggle(L("Smooth video (H.264)", "Ομαλό βίντεο (H.264)"), L("Off: pictures only", "Κλειστό: μόνο εικόνες"), s.h264) { a.h264(it) }
                Toggle(L("Same clipboard while I help", "Κοινό πρόχειρο όσο βοηθάω"), L("Android lets the app read it only while DeskReach is open", "Το Android το επιτρέπει μόνο όσο το DeskReach είναι ανοιχτό"), s.clipboard) { a.clipboard(it) }
                Toggle(L("The helper may browse all my files", "Ο βοηθός βλέπει όλα τα αρχεία μου"), L("Otherwise only the folder Download/DeskReach", "Αλλιώς μόνο τον φάκελο Download/DeskReach"), s.allFiles) { a.allFiles() }
            }
            Panel {
                Text(L("Meeting point", "Σημείο συνάντησης"), fontWeight = FontWeight.SemiBold)
                Text(L("An ntfy server where the two devices find each other; the same on both. Only a few encrypted messages pass through it, never the screen or files.", "Διακομιστής ntfy όπου βρίσκονται οι δύο συσκευές, ίδιος και στις δύο. Περνούν μόνο λίγα κρυπτογραφημένα μηνύματα, ποτέ η οθόνη ή αρχεία."), color = C.Muted, style = MaterialTheme.typography.bodySmall)
                OutlinedTextField(server, { server = it; result = null }, Modifier.fillMaxWidth().padding(top = 8.dp), singleLine = true, shape = RoundedCornerShape(12.dp), colors = fieldColors())
                Row(Modifier.padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Quiet(L("Test and save", "Δοκιμή και αποθήκευση"), { result = "..."; scope.launch { val r = a.server(server); ok = r == null; result = r ?: L("It works. Saved.", "Λειτουργεί. Αποθηκεύτηκε.") } })
                }
                result?.let { Text(it, Modifier.padding(top = 8.dp), color = if (ok) C.Green else C.Amber) }
            }
            Panel {
                Toggle(L("Look for new versions", "Έλεγχος για νέες εκδόσεις"), L("Version ", "Έκδοση ") + s.version, s.updates) { a.updates(it) }
                Row(Modifier.padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Quiet(L("Check now", "Έλεγχος τώρα"), { a.checkNow() }, Modifier.weight(1f))
                    Quiet(L("Share log", "Αποστολή log"), { a.shareLog() }, Modifier.weight(1f))
                }
            }
            Spacer(Modifier.height(16.dp))
        }
    }
}
