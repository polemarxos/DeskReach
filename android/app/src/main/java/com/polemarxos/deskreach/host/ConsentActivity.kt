package com.polemarxos.deskreach.host

import android.app.Activity
import android.content.Intent
import android.media.projection.MediaProjectionConfig
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import com.polemarxos.deskreach.ui.ConsentScreen
import com.polemarxos.deskreach.ui.DeskReachTheme

/** Asks the user, then Android asks about the screen. */
class ConsentActivity : ComponentActivity() {
    private var chosen = 0
    private var asked: AskRequest? = null

    private val capture = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { r ->
        asked?.answer(if (r.resultCode == Activity.RESULT_OK) chosen else null, r.resultCode, r.data)
        finish()
    }

    override fun onResume() { super.onResume(); HostState.request?.seen = true; getSystemService(android.app.NotificationManager::class.java).cancel(HostService.ID_ASK) }

    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        enableEdgeToEdge(SystemBarStyle.dark(0), SystemBarStyle.dark(0))
        // no other app may draw over the question
        if (Build.VERSION.SDK_INT >= 31) window.setHideOverlayWindows(true)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        window.decorView.filterTouchesWhenObscured = true
        setContent {
            DeskReachTheme {
                val r = HostState.request ?: asked
                if (r == null || !r.open) { finish(); return@DeskReachTheme }
                asked = r
                BackHandler { refuse(r) }
                ConsentScreen(r.name, r.id, HostState.touch, { startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)) }, { refuse(r) }) { p ->
                    chosen = p
                    val m = getSystemService(MediaProjectionManager::class.java)
                    capture.launch(if (Build.VERSION.SDK_INT >= 34) m.createScreenCaptureIntent(MediaProjectionConfig.createConfigForDefaultDisplay()) else m.createScreenCaptureIntent())
                }
            }
        }
    }

    private fun refuse(r: AskRequest) { r.answer(null); finish() }
}
