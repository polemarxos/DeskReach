package com.polemarxos.deskreach

import android.graphics.Bitmap
import android.graphics.Canvas
import androidx.activity.ComponentActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import com.polemarxos.deskreach.core.Permission
import com.polemarxos.deskreach.core.RemoteFolder
import com.polemarxos.deskreach.core.RemoteItem
import com.polemarxos.deskreach.ui.*
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.File

/** Pictures of the screens, in both languages and with large text, into build/screens. */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [34], application = android.app.Application::class, qualifiers = "w400dp-h866dp-xhdpi")
class Shots {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    private val devices = listOf(SavedDevice("K7P-Q2X-MDA", "Μαμά, laptop", 1), SavedDevice("H3R-T9C-VAB", "Office PC", 2))
    private fun home(on: Boolean, peer: String?) = HomeState("W4N-8TK-R2E", on, on, peer != null, peer, 7, false, if (peer != null) 2 else 0, devices)
    private val folder = RemoteFolder("C:\\Users\\Maria\\Documents", "C:\\Users\\Maria", listOf(
        RemoteItem("Photos 2026", "a", true, 0, 1_780_000_000_000), RemoteItem("Τιμολόγια", "b", true, 0, 1_770_000_000_000), RemoteItem("budget.xlsx", "c", false, 48_213, 1_781_000_000_000),
        RemoteItem("A very long file name that somebody forgot to shorten before saving it.pdf", "d", false, 12_482_133, 1_765_000_000_000)))

    @Composable private fun Desk() = Box(Modifier.fillMaxWidth().aspectRatio(16 / 9f).background(Brush.linearGradient(listOf(Color(0xFF1E40AF), Color(0xFF0EA5E9), Color(0xFF134E4A)))))

    private fun bar(phone: Boolean) = BarState("Μαμά, laptop", "24 ms  UDP  H.264 GPU", phone, true, true, true, true, true, false, 1, !phone)

    private val screens: List<Pair<String, @Composable () -> Unit>> = listOf(
        "home" to { HomeScreen(home(true, null), object : HomeActions {}) },
        "home-connected" to { HomeScreen(home(true, "Νίκος"), object : HomeActions {}) },
        "consent" to { ConsentScreen("Νίκος", "K7P-Q2X-MDA", true, {}, {}) {} },
        "consent-no-touch" to { ConsentScreen("Νίκος", "K7P-Q2X-MDA", false, {}, {}) {} },
        "viewer" to { Box(Modifier.fillMaxSize().background(Color.Black)) { Box(Modifier.align(Alignment.Center)) { Desk() }; ViewerBar(bar(false), {}, {}, {}, {}, {}, {}, {}, {}); Box(Modifier.align(Alignment.BottomCenter)) { KeyRow(setOf(0x11), {}) {} } } },
        "files" to { FilesScreen("Μαμά, laptop", folder, "", "x", "2/5  budget.xlsx", 0.4f, false, {}, {}, {}, {}) {} },
        "settings" to { SettingsScreen(SettingsState("Νίκος", "", "https://ntfy.sh", true, true, true, false, "1.2.0"), object : SettingsActions {}) },
        "message" to { MessageScreen(L("Looking for the other device...", "Αναζήτηση της άλλης συσκευής..."), true, false, {}) {} },
        "failed" to { MessageScreen(explain("offline", ""), false, true, {}) {} },
        "chat" to { Column(Modifier.fillMaxSize().background(C.Bg)) { TopBar("Νίκος", {}); ChatPane(listOf(ChatLine("Νίκος", "Γεια! Βλέπω την οθόνη σου.", false), ChatLine("Εσύ", "Ωραία, άνοιξε τις ρυθμίσεις", true)), {}, Modifier.weight(1f)) } },
    )

    @Test fun shots() {
        val dir = File(System.getProperty("outDir") ?: "build/screens").apply { mkdirs() }
        var now by mutableStateOf<Triple<Int, Float, Boolean>?>(null)
        rule.mainClock.autoAdvance = false
        rule.setContent {
            now?.let { (i, font, greek) ->
                key(i, font, greek) {
                    CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, font)) { DeskReachTheme { Box(Modifier.fillMaxSize().background(C.Bg)) { screens[i].second() } } }
                }
            }
        }
        for ((g, font) in listOf(false to 1f, true to 1f, true to 1.5f)) for (i in screens.indices) {
            Lang.greek = g
            now = Triple(i, font, g)
            androidx.compose.runtime.snapshots.Snapshot.sendApplyNotifications()
            repeat(3) { rule.mainClock.advanceTimeBy(400); rule.waitForIdle() }
            rule.runOnIdle {
                val v = rule.activity.window.decorView
                val b = Bitmap.createBitmap(v.width, v.height, Bitmap.Config.ARGB_8888)
                v.draw(Canvas(b))
                File(dir, "${if (g) "el" else "en"}${if (font > 1) "-big" else ""}-${screens[i].first}.png").outputStream().use { b.compress(Bitmap.CompressFormat.PNG, 90, it) }
            }
        }
        Lang.greek = false
    }
}
