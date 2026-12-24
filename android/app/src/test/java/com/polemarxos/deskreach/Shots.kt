package com.polemarxos.deskreach

import android.graphics.Bitmap
import android.graphics.Canvas
import androidx.activity.ComponentActivity
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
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

    private val mom get() = L("Mom, laptop", "Μαμά, laptop")
    private val nikos get() = L("Nikos", "Νίκος")
    private val devices get() = listOf(SavedDevice("4820 7316", mom, 1), SavedDevice("7391 0452", L("Office PC", "PC γραφείου"), 2))
    private fun home(on: Boolean, peer: String?) = HomeState("6052 9183", on, on, peer != null, peer, 7, false, if (peer != null) 2 else 0, devices)
    private val folder get() = RemoteFolder("C:\\Users\\Maria\\Documents", "C:\\Users\\Maria", listOf(
        RemoteItem(L("Photos 2026", "Φωτογραφίες 2026"), "a", true, 0, 1_780_000_000_000), RemoteItem(L("Invoices", "Τιμολόγια"), "b", true, 0, 1_770_000_000_000), RemoteItem("budget.xlsx", "c", false, 48_213, 1_781_000_000_000),
        RemoteItem(L("Electricity bill, November and December 2026 (copy).pdf", "Λογαριασμός ρεύματος, Νοέμβριος και Δεκέμβριος 2026.pdf"), "d", false, 12_482_133, 1_765_000_000_000)))

    @Composable private fun Desk() {
        val b = remember { android.graphics.BitmapFactory.decodeStream(javaClass.getResourceAsStream("/desk.png")) }
        Image(b.asImageBitmap(), null, Modifier.fillMaxWidth(), contentScale = ContentScale.FillWidth)
    }

    private fun bar(phone: Boolean) = BarState(mom, "24 ms  UDP  H.264 GPU", phone, true, true, true, true, true, false, 1, !phone)

    private val screens: List<Pair<String, @Composable () -> Unit>> = listOf(
        "home" to { HomeScreen(home(true, null), object : HomeActions {}) },
        "home-connected" to { HomeScreen(home(true, nikos), object : HomeActions {}) },
        "consent" to { ConsentScreen(nikos, "4820 7316", true, {}, {}) {} },
        "consent-no-touch" to { ConsentScreen(nikos, "4820 7316", false, {}, {}) {} },
        "viewer" to { Box(Modifier.fillMaxSize().background(Color.Black)) { Box(Modifier.align(Alignment.Center)) { Desk() }; ViewerBar(bar(false), {}, {}, {}, {}, {}, {}, {}, {}); Box(Modifier.align(Alignment.BottomCenter)) { KeyRow(setOf(0x11), {}) {} } } },
        "files" to { FilesScreen(mom, folder, "", "x", "2/5  budget.xlsx", 0.4f, false, {}, {}, {}, {}) {} },
        "settings" to { SettingsScreen(SettingsState(nikos, "", "https://ntfy.sh", true, true, true, false, "1.2.0"), object : SettingsActions {}) },
        "message" to { MessageScreen(L("Looking for the other device...", "Αναζήτηση της άλλης συσκευής..."), true, false, {}) {} },
        "failed" to { MessageScreen(explain("offline", ""), false, true, {}) {} },
        "chat" to { Column(Modifier.fillMaxSize().background(C.Bg)) { TopBar(nikos, {}); ChatPane(listOf(ChatLine(nikos, L("Hi! I can see your screen.", "Γεια! Βλέπω την οθόνη σου."), false), ChatLine(L("You", "Εσύ"), L("Great, open the settings please", "Ωραία, άνοιξε τις ρυθμίσεις"), true)), {}, Modifier.weight(1f)) } },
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
