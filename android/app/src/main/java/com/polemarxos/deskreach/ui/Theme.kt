package com.polemarxos.deskreach.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.polemarxos.deskreach.L

/** The colours of the Windows app. */
object C {
    val Bg = Color(0xFF0B0E14)
    val Surface = Color(0xFF141821)
    val Surface2 = Color(0xFF1B2030)
    val Border = Color(0xFF2A3142)
    val Red = Color(0xFFEF4444)
    val Blue = Color(0xFF2563EB)
    val BlueSoft = Color(0xFF60A5FA)
    val Green = Color(0xFF22C55E)
    val Amber = Color(0xFFF59E0B)
    val Text = Color(0xFFF1F5F9)
    val Muted = Color(0xFF94A3B8)
}

private val scheme = darkColorScheme(
    primary = Color(0xFF3B82F6), onPrimary = Color.White, primaryContainer = Color(0xFF1E3A8A), onPrimaryContainer = Color(0xFFDBEAFE),
    secondary = C.BlueSoft, secondaryContainer = Color(0xFF1E3A8A), onSecondaryContainer = Color(0xFFDBEAFE), tertiary = C.BlueSoft,
    background = C.Bg, onBackground = C.Text, surface = C.Bg, onSurface = C.Text, surfaceVariant = C.Surface2, onSurfaceVariant = C.Muted,
    surfaceContainerLowest = C.Bg, surfaceContainerLow = C.Surface, surfaceContainer = C.Surface, surfaceContainerHigh = C.Surface2, surfaceContainerHighest = Color(0xFF232A3B),
    outline = C.Border, outlineVariant = Color(0xFF222838), error = C.Red, onError = Color.White,
)

@Composable
fun DeskReachTheme(content: @Composable () -> Unit) = MaterialTheme(colorScheme = scheme) {
    CompositionLocalProvider(LocalContentColor provides C.Text, content = content)
}

@Composable
fun Panel(modifier: Modifier = Modifier, content: @Composable ColumnScope.() -> Unit) = Column(
    modifier.fillMaxWidth().clip(RoundedCornerShape(18.dp)).background(C.Surface).border(1.dp, C.Border, RoundedCornerShape(18.dp)).padding(18.dp), content = content)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TopBar(title: String, onBack: () -> Unit, actions: @Composable RowScope.() -> Unit = {}) = TopAppBar(
    title = { Text(title, maxLines = 1, overflow = TextOverflow.Ellipsis) },
    navigationIcon = { IconButton(onBack) { Icon(Icons.AutoMirrored.Filled.ArrowBack, L("Back", "Πίσω")) } },
    actions = actions, colors = TopAppBarDefaults.topAppBarColors(containerColor = C.Bg))

@Composable
fun Big(text: String, onClick: () -> Unit, modifier: Modifier = Modifier, enabled: Boolean = true, icon: ImageVector? = null, color: Color = C.Blue) =
    Button(onClick, modifier.heightIn(min = 50.dp), enabled, shape = RoundedCornerShape(14.dp), colors = ButtonDefaults.buttonColors(containerColor = color, contentColor = Color.White),
        contentPadding = PaddingValues(horizontal = 16.dp, vertical = 8.dp)) {
        if (icon != null) { Icon(icon, null, Modifier.size(20.dp)); Spacer(Modifier.width(8.dp)) }
        Text(text, fontWeight = FontWeight.SemiBold)
    }

@Composable
fun Quiet(text: String, onClick: () -> Unit, modifier: Modifier = Modifier, icon: ImageVector? = null, enabled: Boolean = true) =
    Big(text, onClick, modifier, enabled, icon, C.Surface2)

@Composable
fun Toggle(title: String, text: String?, checked: Boolean, enabled: Boolean = true, onChange: (Boolean) -> Unit) = Row(
    Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).clickable(enabled) { onChange(!checked) }.padding(vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
    Column(Modifier.weight(1f).padding(end = 12.dp)) {
        Text(title, color = if (enabled) C.Text else C.Muted)
        if (text != null) Text(text, style = MaterialTheme.typography.bodySmall, color = C.Muted)
    }
    Switch(checked, onChange, enabled = enabled)
}

@Composable
fun Note(text: String, color: Color = C.Amber) = Text(text, Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).background(color.copy(alpha = 0.12f)).padding(12.dp),
    color = color, style = MaterialTheme.typography.bodyMedium)

@Composable
fun fieldColors() = OutlinedTextFieldDefaults.colors(focusedContainerColor = C.Surface2, unfocusedContainerColor = C.Surface2, unfocusedBorderColor = C.Border)
