package com.polemarxos.deskreach.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.OffsetMapping
import androidx.compose.ui.text.input.TransformedText
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.polemarxos.deskreach.ChatLine
import com.polemarxos.deskreach.L
import com.polemarxos.deskreach.SavedDevice
import com.polemarxos.deskreach.core.DeskId
import com.polemarxos.deskreach.core.Permission

/** Everything the home screen shows; plain values, so it can be drawn in tests. */
class HomeState(
    val address: String, val on: Boolean, val online: Boolean, val touch: Boolean, val peer: String?, val permissions: Int, val micOn: Boolean, val unread: Int, val devices: List<SavedDevice>)

interface HomeActions {
    fun connect(id: String) {}
    fun switchHost(v: Boolean) {}
    fun copyAddress() {}
    fun shareAddress() {}
    fun touchSettings() {}
    fun stop() {}
    fun openChat() {}
    fun mic() {}
    fun settings() {}
    fun windowsApp() {}
    fun rename(d: SavedDevice, name: String) {}
    fun remove(d: SavedDevice) {}
}

/** Shows 12345678 as 1234 5678. */
private val Grouped = VisualTransformation { t ->
    val s = t.text
    if (s.length <= 4) TransformedText(t, OffsetMapping.Identity)
    else TransformedText(AnnotatedString(s.substring(0, 4) + " " + s.substring(4)), object : OffsetMapping {
        override fun originalToTransformed(offset: Int) = if (offset <= 4) offset else offset + 1
        override fun transformedToOriginal(offset: Int) = if (offset <= 4) offset else offset - 1
    })
}

@Composable
fun HomeScreen(s: HomeState, a: HomeActions) {
    var target by remember { mutableStateOf("") }
    var note by remember { mutableStateOf("") }
    var edit by remember { mutableStateOf<SavedDevice?>(null) }
    fun go(id: String) {
        val n = DeskId.normalize(id)
        note = if (!DeskId.isValid(n)) L("An address has 8 digits, like 1234 5678.", "Η διεύθυνση έχει 8 ψηφία, όπως 1234 5678.")
            else if (n == s.address) L("This is the address of this phone.", "Αυτή είναι η διεύθυνση αυτού του κινητού.") else ""
        if (note == "") a.connect(n)
    }
    Column(Modifier.fillMaxSize().background(C.Bg).safeDrawingPadding().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Row(Modifier.fillMaxWidth().widthIn(max = 640.dp).padding(vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("DeskReach", Modifier.weight(1f), fontSize = 24.sp, fontWeight = FontWeight.Bold)
            IconButton({ a.settings() }) { Icon(Icons.Default.Settings, L("Settings", "Ρυθμίσεις")) }
        }
        Column(Modifier.widthIn(max = 640.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            if (s.peer != null) Connected(s, a)
            Panel {
                Text(L("Help another device", "Βοήθησε άλλη συσκευή"), style = MaterialTheme.typography.titleLarge)
                Text(L("Address of the PC or phone", "Διεύθυνση του PC ή του κινητού"), Modifier.padding(top = 2.dp, bottom = 10.dp), color = C.Muted)
                OutlinedTextField(target, { target = it.filter { c -> c in '0'..'9' }.take(8); note = "" }, Modifier.fillMaxWidth(), placeholder = { Text("1234 5678", fontFamily = FontFamily.Monospace) }, singleLine = true,
                    textStyle = LocalTextStyle.current.copy(fontFamily = FontFamily.Monospace, fontSize = 20.sp, fontWeight = FontWeight.Bold), shape = RoundedCornerShape(12.dp), colors = fieldColors(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number, imeAction = ImeAction.Go), visualTransformation = Grouped, keyboardActions = KeyboardActions(onGo = { go(target) }))
                if (note != "") Text(note, Modifier.padding(top = 6.dp), color = C.Amber, style = MaterialTheme.typography.bodySmall)
                Big(L("Connect", "Σύνδεση"), { go(target) }, Modifier.fillMaxWidth().padding(top = 10.dp), icon = Icons.Default.Link)
                for (d in s.devices) Row(Modifier.fillMaxWidth().padding(top = 8.dp).clip(RoundedCornerShape(12.dp)).background(C.Surface2).clickable { go(d.id) }.padding(start = 14.dp, top = 4.dp, bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(d.label.ifEmpty { d.id }, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(d.id, color = C.Muted, style = MaterialTheme.typography.bodySmall, fontFamily = FontFamily.Monospace)
                    }
                    IconButton({ edit = d }) { Icon(Icons.Default.MoreVert, L("Change", "Αλλαγή"), tint = C.Muted) }
                }
                TextButton({ a.windowsApp() }, Modifier.align(Alignment.CenterHorizontally).padding(top = 4.dp)) {
                    Icon(Icons.Default.Computer, null, Modifier.size(18.dp)); Spacer(Modifier.width(8.dp))
                    Text(L("Get DeskReach for Windows", "DeskReach για Windows"))
                }
            }
            Panel {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(L("Get help on this phone", "Βοήθεια σε αυτό το κινητό"), style = MaterialTheme.typography.titleLarge)
                        Text(if (!s.on) L("Off: nobody can connect", "Κλειστό: κανείς δεν συνδέεται") else if (s.online) L("Ready", "Έτοιμο") else L("Connecting to the meeting point...", "Σύνδεση με το σημείο συνάντησης..."),
                            color = if (!s.on) C.Muted else if (s.online) C.Green else C.Amber)
                    }
                    Switch(s.on, { a.switchHost(it) })
                }
                Text(L("Give this address to the person who helps you. You still have to allow each connection.", "Δώσε αυτή τη διεύθυνση σε όποιον σε βοηθά. Κάθε σύνδεση χρειάζεται και πάλι την άδειά σου."), Modifier.padding(top = 10.dp), color = C.Muted, style = MaterialTheme.typography.bodyMedium)
                Row(Modifier.padding(top = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(s.address.ifEmpty { "..." }, Modifier.weight(1f), fontFamily = FontFamily.Monospace, fontSize = 25.sp, fontWeight = FontWeight.Bold, maxLines = 1)
                    IconButton({ a.copyAddress() }) { Icon(Icons.Default.ContentCopy, L("Copy", "Αντιγραφή")) }
                    IconButton({ a.shareAddress() }) { Icon(Icons.Default.Share, L("Share", "Κοινοποίηση")) }
                }
                HorizontalDivider(Modifier.padding(vertical = 10.dp), color = C.Border)
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(L("Accessibility permission", "Άδεια προσβασιμότητας"), fontWeight = FontWeight.SemiBold)
                        Text(if (s.touch) L("On: the helper can tap and type here", "Ενεργός: ο βοηθός πατά και γράφει εδώ") else L("Off: the helper can only see this phone", "Ανενεργός: ο βοηθός μόνο βλέπει"), color = C.Muted, style = MaterialTheme.typography.bodySmall)
                    }
                    TextButton({ a.touchSettings() }) { Text(if (s.touch) L("Turn off", "Κλείσιμο") else L("Turn on", "Άνοιγμα")) }
                }
            }
            Spacer(Modifier.height(20.dp))
        }
    }
    edit?.let { d ->
        var name by remember(d) { mutableStateOf(d.label) }
        AlertDialog({ edit = null }, title = { Text(d.id, fontFamily = FontFamily.Monospace) }, text = { OutlinedTextField(name, { name = it.take(40) }, singleLine = true, label = { Text(L("Name", "Όνομα")) }) },
            confirmButton = { TextButton({ a.rename(d, name.trim()); edit = null }) { Text(L("Save", "Αποθήκευση")) } },
            dismissButton = { TextButton({ a.remove(d); edit = null }) { Text(L("Remove", "Αφαίρεση"), color = C.Red) } })
    }
}

@Composable
private fun Connected(s: HomeState, a: HomeActions) = Panel {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(10.dp).clip(CircleShape).background(C.Red))
        Text(s.peer + L(" is connected", ": σε σύνδεση"), Modifier.padding(start = 10.dp), fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
    Text(if (s.permissions and Permission.CONTROL != 0) L("Can see and control this phone", "Βλέπει και χειρίζεται αυτό το κινητό") else L("Can see this phone", "Βλέπει αυτό το κινητό"), Modifier.padding(top = 2.dp, bottom = 12.dp), color = C.Muted)
    Big(L("Stop", "Διακοπή"), { a.stop() }, Modifier.fillMaxWidth(), color = C.Red)
    Row(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        Quiet("Chat" + if (s.unread > 0) " (${s.unread})" else "", { a.openChat() }, Modifier.weight(1f), Icons.Default.ChatBubbleOutline)
        Quiet(if (s.micOn) L("Mic on", "Μικρόφωνο") else L("Voice", "Φωνή"), { a.mic() }, Modifier.weight(1f), if (s.micOn) Icons.Default.Mic else Icons.Default.MicOff)
    }
}

@Composable
fun ChatPane(lines: List<ChatLine>, onSend: (String) -> Unit, modifier: Modifier = Modifier) {
    val list = rememberLazyListState()
    LaunchedEffect(lines.size) { if (lines.isNotEmpty()) list.animateScrollToItem(lines.size - 1) }
    Column(modifier) {
        LazyColumn(Modifier.weight(1f).fillMaxWidth(), list, contentPadding = PaddingValues(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            items(lines) { l ->
                Row(Modifier.fillMaxWidth(), horizontalArrangement = if (l.mine) Arrangement.End else Arrangement.Start) {
                    Column(Modifier.widthIn(max = 300.dp).clip(RoundedCornerShape(14.dp)).background(if (l.mine) C.Blue else C.Surface2).padding(horizontal = 12.dp, vertical = 8.dp)) {
                        if (!l.mine) Text(l.name, color = C.Green, style = MaterialTheme.typography.labelMedium)
                        Text(l.text)
                    }
                }
            }
        }
        var t by remember { mutableStateOf("") }
        fun send() { val x = t.trim(); if (x != "") { onSend(x); t = "" } }
        Row(Modifier.padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
            OutlinedTextField(t, { t = it.take(4000) }, Modifier.weight(1f), placeholder = { Text(L("Message", "Μήνυμα")) }, maxLines = 4, shape = RoundedCornerShape(20.dp), colors = fieldColors(),
                keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences, imeAction = ImeAction.Send), keyboardActions = KeyboardActions(onSend = { send() }))
            IconButton({ send() }) { Icon(Icons.AutoMirrored.Filled.Send, L("Send", "Αποστολή"), tint = C.BlueSoft) }
        }
    }
}
