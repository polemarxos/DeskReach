package com.polemarxos.deskreach.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.InsertDriveFile
import androidx.compose.material.icons.automirrored.filled.VolumeUp
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.polemarxos.deskreach.L
import com.polemarxos.deskreach.core.RemoteFolder
import com.polemarxos.deskreach.core.RemoteItem

class BarState(val title: String, val status: String, val phone: Boolean, val control: Boolean, val files: Boolean, val sound: Boolean, val companion: Boolean, val soundOn: Boolean, val micOn: Boolean, val unread: Int, val keyboard: Boolean)

/** The row of buttons over the picture. */
@Composable
fun ViewerBar(s: BarState, onKeyboard: () -> Unit, onFiles: () -> Unit, onChat: () -> Unit, onSound: () -> Unit, onMic: () -> Unit, onMore: () -> Unit, onHide: () -> Unit, onEnd: () -> Unit) {
    Column(Modifier.fillMaxWidth().background(C.Surface.copy(alpha = 0.94f)).windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal)).padding(horizontal = 6.dp, vertical = 2.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f).padding(start = 8.dp)) {
                Text(s.title, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.titleSmall)
                Text(s.status, maxLines = 1, color = C.Muted, style = MaterialTheme.typography.labelSmall)
            }
            IconButton(onHide) { Icon(Icons.Default.KeyboardArrowUp, L("Hide the buttons", "Απόκρυψη κουμπιών"), tint = C.Muted) }
            Button(onEnd, contentPadding = PaddingValues(horizontal = 14.dp), modifier = Modifier.height(36.dp), colors = ButtonDefaults.buttonColors(containerColor = C.Red, contentColor = Color.White)) { Text(L("End", "Τέλος")) }
        }
        Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(2.dp)) {
            if (s.control) Tool(Icons.Default.Keyboard, L("Keyboard", "Πλήκτρα"), s.keyboard, true, onKeyboard)
            Tool(Icons.Default.Folder, L("Files", "Αρχεία"), false, s.files, onFiles)
            Tool(Icons.Default.ChatBubbleOutline, if (s.unread > 0) "Chat (${s.unread})" else "Chat", s.unread > 0, s.companion, onChat)
            if (!s.phone) Tool(Icons.AutoMirrored.Filled.VolumeUp, L("Sound", "Ήχος"), s.soundOn, s.sound, onSound)
            Tool(if (s.micOn) Icons.Default.Mic else Icons.Default.MicOff, L("Voice", "Φωνή"), s.micOn, s.companion, onMic)
            Tool(Icons.Default.MoreHoriz, L("More", "Άλλα"), false, true, onMore)
        }
    }
}

@Composable
private fun Tool(icon: ImageVector, text: String, on: Boolean, enabled: Boolean, onClick: () -> Unit) {
    val col = if (!enabled) C.Muted.copy(alpha = 0.4f) else if (on) Color.White else C.Text
    Column(Modifier.clip(RoundedCornerShape(10.dp)).background(if (on) C.Blue else Color.Transparent).clickable(enabled, onClick = onClick).padding(horizontal = 10.dp, vertical = 5.dp).widthIn(min = 44.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Icon(icon, null, Modifier.size(22.dp), tint = col)
        Text(text, color = col, fontSize = 11.sp, maxLines = 1)
    }
}

/** Keys a phone keyboard doesn't have; sits on top of the keyboard. */
@Composable
fun KeyRow(mods: Set<Int>, onMod: (Int) -> Unit, onKey: (Int) -> Unit) {
    var fn by remember { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth().background(C.Surface).horizontalScroll(rememberScrollState()).padding(5.dp), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
        for ((n, vk) in listOf("Ctrl" to 0x11, "Alt" to 0x12, "Shift" to 0x10, "Win" to 0x5B)) Key(n, vk in mods) { onMod(vk) }
        for ((n, vk) in listOf("Esc" to 0x1B, "Tab" to 0x09, "←" to 0x25, "↑" to 0x26, "↓" to 0x28, "→" to 0x27, "Del" to 0x2E, "Home" to 0x24, "End" to 0x23, "PgUp" to 0x21, "PgDn" to 0x22)) Key(n, false) { onKey(vk) }
        Key("F1-F12", fn) { fn = !fn }
        if (fn) for (i in 1..12) Key("F$i", false) { onKey(0x6F + i) }
    }
}

@Composable
private fun Key(text: String, on: Boolean, onClick: () -> Unit) = Box(
    Modifier.heightIn(min = 40.dp).widthIn(min = 44.dp).clip(RoundedCornerShape(9.dp)).background(if (on) C.Blue else C.Surface2).clickable(onClick = onClick).padding(horizontal = 11.dp), contentAlignment = Alignment.Center) { Text(text, fontSize = 14.sp, maxLines = 1) }

/** Text over the whole picture while connecting or after the end. */
@Composable
fun MessageScreen(text: String, working: Boolean, retry: Boolean, onRetry: () -> Unit, onClose: () -> Unit) = Column(
    Modifier.fillMaxSize().background(C.Bg).safeDrawingPadding().padding(28.dp), verticalArrangement = Arrangement.Center, horizontalAlignment = Alignment.CenterHorizontally) {
    if (working) CircularProgressIndicator(Modifier.padding(bottom = 26.dp))
    Text(text, Modifier.widthIn(max = 460.dp), textAlign = TextAlign.Center, style = MaterialTheme.typography.titleMedium)
    Spacer(Modifier.height(26.dp))
    if (retry) Big(L("Try again", "Δοκίμασε ξανά"), onRetry, Modifier.widthIn(min = 200.dp))
    TextButton(onClose, Modifier.padding(top = 6.dp)) { Text(if (working) L("Cancel", "Ακύρωση") else L("Close", "Κλείσιμο")) }
}

@Composable
fun PasswordDialog(why: String, wait: Int, onCancel: () -> Unit, onAsk: () -> Unit, onPassword: (String) -> Unit) {
    var p by remember { mutableStateOf("") }
    AlertDialog(onCancel, title = { Text(L("How do you want to connect?", "Πώς θέλεις να συνδεθείς;")) }, text = {
        Column {
            Text(L("That PC has a permanent password. Type it, or ask the person sitting there.", "Εκείνο το PC έχει μόνιμο κωδικό. Γράψε τον ή ζήτησε έγκριση από όποιον κάθεται εκεί."), color = C.Muted)
            OutlinedTextField(p, { p = it }, Modifier.fillMaxWidth().padding(top = 12.dp), enabled = wait == 0, singleLine = true, label = { Text(L("Password", "Κωδικός")) }, visualTransformation = PasswordVisualTransformation(),
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = ImeAction.Go), keyboardActions = KeyboardActions(onGo = { if (p != "") onPassword(p) }))
            if (wait > 0) Text(L("Locked for $wait s after wrong passwords", "Κλειδωμένο για $wait δευτ. μετά από λάθος κωδικούς"), color = C.Amber)
            else if (why == "password") Text(L("Wrong password.", "Λάθος κωδικός."), color = C.Red)
        }
    }, confirmButton = { TextButton({ onPassword(p) }, enabled = p != "" && wait == 0) { Text(L("Connect", "Σύνδεση")) } },
        dismissButton = { TextButton(onAsk) { Text(L("Ask for approval", "Ζήτησε έγκριση")) } })
}

fun sizeText(n: Long): String = when {
    n < 1024 -> "$n B"
    n < 1 shl 20 -> "${n / 1024} KB"
    n < 1 shl 30 -> String.format(java.util.Locale.getDefault(), "%.1f MB", n / 1048576.0)
    else -> String.format(java.util.Locale.getDefault(), "%.2f GB", n / 1073741824.0)
}

@Composable
fun FilesScreen(title: String, folder: RemoteFolder?, error: String, copyName: String?, copyText: String, copyPart: Float, copyDone: Boolean, onOpen: (String) -> Unit, onGet: (List<RemoteItem>) -> Unit, onSend: () -> Unit, onCancel: () -> Unit, onBack: () -> Unit) {
    val picked = remember(folder) { mutableStateListOf<RemoteItem>() }
    Column(Modifier.fillMaxSize().background(C.Bg).safeDrawingPadding()) {
        TopBar(title, onBack)
        Row(Modifier.fillMaxWidth().clickable(folder?.parent != null) { onOpen(folder!!.parent!!) }.padding(horizontal = 14.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Icon(Icons.Default.ArrowUpward, L("Up", "Πάνω"), tint = if (folder?.parent != null) C.BlueSoft else C.Border)
            Text(folder?.path?.ifEmpty { L("Drives and folders", "Δίσκοι και φάκελοι") } ?: "...", Modifier.padding(start = 12.dp), color = C.Muted, maxLines = 1, overflow = TextOverflow.StartEllipsis)
        }
        if (error != "") Box(Modifier.padding(horizontal = 14.dp)) { Note(error) }
        LazyColumn(Modifier.weight(1f)) {
            items(folder?.items ?: emptyList()) { i ->
                val on = i in picked
                Row(Modifier.fillMaxWidth().background(if (on) C.Surface2 else C.Bg).clickable { if (i.isFolder && picked.isEmpty()) onOpen(i.path) else if (on) picked.remove(i) else picked.add(i) }.padding(start = 14.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Icon(if (i.isFolder) Icons.Default.Folder else Icons.AutoMirrored.Filled.InsertDriveFile, null, tint = if (i.isFolder) C.BlueSoft else C.Muted)
                    Column(Modifier.weight(1f).padding(horizontal = 12.dp, vertical = 8.dp)) {
                        Text(i.name, maxLines = 1, overflow = TextOverflow.MiddleEllipsis)
                        val d = if (i.modified > 86_400_000L * 3650) java.text.DateFormat.getDateInstance(java.text.DateFormat.SHORT).format(java.util.Date(i.modified)) else ""
                        val sub = listOf(if (i.isFolder) "" else sizeText(i.size), d).filter { it != "" }.joinToString("   ")
                        if (sub != "") Text(sub, color = C.Muted, style = MaterialTheme.typography.bodySmall)
                    }
                    Checkbox(on, { if (it) picked.add(i) else picked.remove(i) })
                }
            }
        }
        if (copyName != null) Column(Modifier.fillMaxWidth().background(C.Surface).padding(14.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(copyText.ifEmpty { copyName }, Modifier.weight(1f), maxLines = 2, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.bodyMedium)
                if (!copyDone) TextButton(onCancel) { Text(L("Cancel", "Ακύρωση")) }
            }
            if (!copyDone) LinearProgressIndicator({ copyPart }, Modifier.fillMaxWidth().padding(top = 6.dp))
        }
        val free = copyName == null || copyDone
        Row(Modifier.padding(12.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Quiet(L("Send files", "Αποστολή"), onSend, Modifier.weight(1f), Icons.Default.Upload, free)
            Big(if (picked.isEmpty()) L("Get", "Λήψη") else L("Get", "Λήψη") + " (${picked.size})", { onGet(picked.toList()) }, Modifier.weight(1f), free && picked.isNotEmpty(), Icons.Default.Download)
        }
    }
}
