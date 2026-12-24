package com.polemarxos.deskreach.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.polemarxos.deskreach.L
import com.polemarxos.deskreach.core.Permission

/** "Someone wants to connect". */
@Composable
fun ConsentScreen(name: String, id: String, touch: Boolean, onTouchSettings: () -> Unit, onRefuse: () -> Unit, onAllow: (Int) -> Unit) {
    var control by remember(touch) { mutableStateOf(touch) }
    var files by remember { mutableStateOf(true) }
    var clip by remember { mutableStateOf(true) }
    Column(Modifier.fillMaxSize().background(C.Bg).safeDrawingPadding().verticalScroll(rememberScrollState()).padding(20.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Column(Modifier.widthIn(max = 560.dp)) {
            Text(L("Let this person connect?", "Να συνδεθεί αυτό το άτομο;"), fontSize = 24.sp, fontWeight = FontWeight.Bold)
            Text(name, Modifier.padding(top = 18.dp), fontSize = 20.sp, fontWeight = FontWeight.SemiBold)
            Text(L("Address ", "Διεύθυνση ") + id, Modifier.padding(bottom = 14.dp), color = C.Muted)
            Note(L("Allow only someone you know and asked for help. Banks, Microsoft and shops never ask for this. If a stranger called you, refuse.",
                "Δέξου μόνο κάποιον που ξέρεις και του ζήτησες βοήθεια. Τράπεζες, Microsoft και καταστήματα δεν το ζητούν ποτέ. Αν σε κάλεσε άγνωστος, αρνήσου."))
            Spacer(Modifier.height(10.dp))
            Toggle(L("Tap and type on this phone", "Να πατά και να γράφει εδώ"), if (touch) null else L("Needs the Accessibility permission, which is off", "Θέλει την Άδεια προσβασιμότητας, που είναι κλειστή"), control && touch, touch) { control = it }
            if (!touch) TextButton(onTouchSettings) { Text(L("Open Accessibility settings", "Ρυθμίσεις προσβασιμότητας")) }
            Toggle(L("Copy files", "Αντιγραφή αρχείων"), null, files) { files = it }
            Toggle(L("Share the clipboard", "Κοινό πρόχειρο"), null, clip) { clip = it }
            Text(L("Android asks once more about sharing the screen: choose the whole screen. Close what the other person shouldn't see.", "Το Android θα ρωτήσει ξανά για την κοινή χρήση οθόνης: διάλεξε ολόκληρη την οθόνη. Κλείσε ό,τι δεν πρέπει να δει ο άλλος."), Modifier.padding(vertical = 12.dp), color = C.Muted, style = MaterialTheme.typography.bodyMedium)
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Quiet(L("Refuse", "Άρνηση"), onRefuse, Modifier.weight(1f))
                Big(L("Allow", "Αποδοχή"), { onAllow((if (control && touch) Permission.CONTROL else 0) or (if (files) Permission.FILES else 0) or (if (clip) Permission.CLIPBOARD else 0)) }, Modifier.weight(1f))
            }
        }
    }
}
