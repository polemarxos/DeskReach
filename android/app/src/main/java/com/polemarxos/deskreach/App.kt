package com.polemarxos.deskreach

import android.annotation.SuppressLint
import android.app.Application
import android.content.Context
import com.polemarxos.deskreach.core.DeskId
import com.polemarxos.deskreach.core.Identity
import com.polemarxos.deskreach.core.Log
import com.polemarxos.deskreach.core.SecureChannel
import com.polemarxos.deskreach.core.Signaling
import com.polemarxos.deskreach.core.VideoCodecs
import org.json.JSONArray
import org.json.JSONObject

class App : Application() {
    override fun onCreate() {
        super.onCreate()
        ctx = this
        Lang.use(Prefs.language)
        VideoCodecs.newEncoder = { w, h -> AndroidEncoder.create(w, h) }
        VideoCodecs.newDecoder = { w, h -> AndroidDecoder(w, h) }
        val old = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { t, e -> Log.write("Crash in ${t.name}", e); Prefs.lastCrash = android.util.Log.getStackTraceString(e).take(4000); old?.uncaughtException(t, e) }
    }

    companion object {
        @SuppressLint("StaticFieldLeak") lateinit var ctx: Context
    }
}

/** English or Greek text. */
object Lang {
    @Volatile var greek = false
    fun use(language: String) { greek = if (language == "") java.util.Locale.getDefault().language == "el" else language == "el" }
}

fun L(en: String, el: String): String = if (Lang.greek) el else en

/** A connection error in words for the user. */
fun explain(code: String, fallback: String): String = when (code) {
    "offline" -> L("The other device didn't answer. Check the address, and that DeskReach is open there and shows \"Ready\".", "Η άλλη συσκευή δεν απάντησε. Έλεγξε τη διεύθυνση και ότι εκεί το DeskReach είναι ανοιχτό και γράφει «Έτοιμο».")
    "blocked" -> L("The other device was found, but the two networks don't allow a direct connection. Try from another network, for example Wi-Fi instead of mobile data.", "Η άλλη συσκευή βρέθηκε, αλλά τα δύο δίκτυα δεν επιτρέπουν απευθείας σύνδεση. Δοκίμασε από άλλο δίκτυο, π.χ. Wi-Fi αντί για δεδομένα.")
    "server" -> L("The meeting point can't be reached. Check the internet connection.", "Δεν υπάρχει επικοινωνία με το σημείο συνάντησης. Έλεγξε τη σύνδεση στο ίντερνετ.")
    "identity" -> L("A different device answered for this address, so the connection was stopped for your safety.", "Για αυτή τη διεύθυνση απάντησε άλλη συσκευή, οπότε η σύνδεση σταμάτησε για την ασφάλειά σου.")
    "refused" -> L("The other person refused the connection, or didn't answer.", "Ο άλλος αρνήθηκε τη σύνδεση ή δεν απάντησε.")
    "busy" -> L("Someone else is connected to that device now.", "Κάποιος άλλος είναι συνδεδεμένος τώρα εκεί.")
    "quiet" -> L("That device doesn't accept requests for a few minutes, because several were refused.", "Εκείνη η συσκευή δεν δέχεται αιτήματα για λίγα λεπτά, γιατί απορρίφθηκαν αρκετά.")
    "locked" -> L("Too many wrong passwords. Try again later.", "Πολλοί λάθος κωδικοί. Δοκίμασε ξανά αργότερα.")
    "password" -> L("Wrong password.", "Λάθος κωδικός.")
    "ticket" -> L("The connection can't continue by itself. Connect again.", "Η σύνδεση δεν μπορεί να συνεχιστεί μόνη της. Συνδέσου ξανά.")
    else -> L("The connection failed: ", "Η σύνδεση απέτυχε: ") + fallback
}

data class SavedDevice(val id: String, val label: String, val lastUsed: Long, /** Its key from the first connection. */ val key: String = "")

/** Settings; private to the app and never backed up (the phone's key is here). */
object Prefs {
    private val p by lazy { App.ctx.getSharedPreferences("deskreach", Context.MODE_PRIVATE) }
    private fun str(k: String, d: String) = p.getString(k, d) ?: d
    private fun put(k: String, v: Any) = p.edit().apply { when (v) { is String -> putString(k, v); is Boolean -> putBoolean(k, v); is Long -> putLong(k, v) } }.apply()

    var name: String
        get() = str("name", android.os.Build.MODEL ?: "Android")
        set(v) = put("name", SecureChannel.cleanName(v))
    var language: String get() = str("language", ""); set(v) = put("language", v)
    var server: String get() = str("server", Signaling.DEFAULT_SERVER); set(v) = put("server", v)
    var useH264: Boolean get() = p.getBoolean("h264", true); set(v) = put("h264", v)
    var touchpad: Boolean get() = p.getBoolean("touchpad", true); set(v) = put("touchpad", v)
    var clipboard: Boolean get() = p.getBoolean("clipboard", true); set(v) = put("clipboard", v)
    var checkUpdates: Boolean get() = p.getBoolean("updates", true); set(v) = put("updates", v)
    var lastCheck: Long get() = p.getLong("lastCheck", 0); set(v) = put("lastCheck", v)
    var lastCrash: String get() = str("crash", ""); set(v) { p.edit().putString("crash", v).commit() }

    /** Slow the first time (makes the key and the address): not on the window thread. */
    val identity: Identity by lazy {
        val saved = str("identity", "")
        if (saved != "") Identity.import(saved) else Identity.create().also { put("identity", it.export()) }
    }
    val address: String get() = str("address8", "").ifEmpty { identity.id.also { put("address8", it) } }

    var devices: List<SavedDevice>
        get() = try {
            val a = JSONArray(str("devices", "[]"))
            (0 until a.length()).map { a.getJSONObject(it) }.map { SavedDevice(it.getString("id"), it.getString("label"), it.getLong("used"), it.optString("key")) }.filter { DeskId.isValid(it.id) }
        } catch (_: Exception) { emptyList() }
        set(v) = put("devices", JSONArray().apply { for (d in v) put(JSONObject().put("id", d.id).put("label", d.label).put("used", d.lastUsed).put("key", d.key)) }.toString())

    fun remember(id: String, name: String, key: String) {
        val n = DeskId.normalize(id)
        val old = devices.find { it.id == n }
        devices = (listOf(SavedDevice(n, old?.label?.ifEmpty { null } ?: name, System.currentTimeMillis(), old?.key?.ifEmpty { null } ?: key)) + devices.filter { it.id != n }).take(30)
    }
}
