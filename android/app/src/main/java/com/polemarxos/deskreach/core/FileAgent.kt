package com.polemarxos.deskreach.core

import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStream
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.thread
import kotlin.concurrent.withLock

class RemoteItem(val name: String, val path: String, val isFolder: Boolean, val size: Long, val modified: Long)
class RemoteFolder(val path: String, val parent: String?, val items: List<RemoteItem>)

/** Folders the phone offers when the other side asks for "" (serving only). */
class Root(val name: String, val folder: File)

/**
 * File copies between two devices, the same messages as on Windows. Files are written under a temporary name and
 * renamed when complete; an existing file is never overwritten. Calls are blocking.
 */
class FileAgent(
    private val serve: Boolean,
    private val downloads: File,
    private val json: (JSONObject) -> Unit,
    private val data: (ByteArray) -> Unit,
    /** Serving: what may be browsed. Everything asked for must be inside one of these. */
    private val roots: () -> List<Root> = { emptyList() },
    /** Serving: a file arrived (true) or was taken (false). */
    private val onDone: (File, Boolean) -> Unit = { _, _ -> },
) {
    companion object {
        private const val CHUNK = 60 * 1024
        private const val WINDOW = 2L * 1024 * 1024
        const val PART = ".deskreach-part"

        /** Folder + relative name, refusing anything that would leave the folder. */
        fun safeTarget(folder: File, relative: String): File {
            val parts = relative.replace('\\', '/').split('/')
            for (p in parts) if (p.isBlank() || p == "." || p == ".." || p.any { it in ":*?\"<>|" || it.code < 32 }) throw IOException("Bad file name: $relative")
            return parts.fold(folder) { f, p -> File(f, p) }
        }

        fun freeName(t: File): File {
            if (!t.exists()) return t
            val ext = if (t.name.lastIndexOf('.') > 0) t.name.substring(t.name.lastIndexOf('.')) else ""
            val base = t.name.removeSuffix(ext)
            var i = 2
            while (true) { val n = File(t.parentFile, "$base ($i)$ext"); if (!n.exists()) return n; i++ }
        }
    }

    private class Outgoing {
        val lock = ReentrantLock()
        val changed = lock.newCondition()
        var confirmed = 0L
        var done: String? = null
        var error: String? = null
        fun update(f: Outgoing.() -> Unit) = lock.withLock { f(); changed.signalAll() }
    }

    private class Incoming(val folder: File, val name: String, val progress: ((Long) -> Unit)?) {
        var out: FileOutputStream? = null
        var part: File? = null
        var size = 0L
        var modified = 0L
        var received = 0L
        var reported = 0L
        val finished = CountDownLatch(1)
        @Volatile var result: File? = null
        @Volatile var error: String? = null
    }

    private val next = AtomicInteger()
    private val outs = ConcurrentHashMap<Int, Outgoing>()
    private val ins = ConcurrentHashMap<Int, Incoming>()
    private val asks = ConcurrentHashMap<Int, Pair<CountDownLatch, Array<JSONObject?>>>()
    @Volatile private var closed = false

    // ---------- questions ----------

    private fun ask(m: JSONObject): JSONObject {
        val r = next.incrementAndGet()
        val slot = CountDownLatch(1) to arrayOfNulls<JSONObject>(1)
        asks[r] = slot
        try {
            json(m.put("r", r))
            if (!slot.first.await(60, TimeUnit.SECONDS)) throw IOException("No answer.")
            val a = slot.second[0] ?: throw IOException("The connection ended.")
            Json.str(a, "err").takeIf { it != "" }?.let { throw IOException(it) }
            return a
        } finally { asks.remove(r) }
    }

    /** "" lists the drives and the usual folders; tree = every file below, with relative names. */
    fun list(path: String, tree: Boolean = false): RemoteFolder {
        val a = ask(Json.msg("ls").put("path", path).put("tree", tree))
        val arr = a.optJSONArray("items") ?: JSONArray()
        return RemoteFolder(Json.str(a, "path"), if (a.has("up")) Json.str(a, "up") else null, (0 until arr.length()).mapNotNull { arr.optJSONObject(it) }.map {
            RemoteItem(Json.str(it, "n"), Json.str(it, "p"), Json.bool(it, "d"), Json.int(it, "s"), Json.int(it, "m") * 1000)
        })
    }

    // ---------- sending ----------

    /** Sends a file ("" = the other side's Downloads). Returns the name it got there. */
    fun upload(input: InputStream, size: Long, modifiedMs: Long, remoteFolder: String, name: String, progress: (Long) -> Unit, cancelled: () -> Boolean): String {
        val x = next.incrementAndGet()
        val o = Outgoing()
        outs[x] = o
        try {
            json(Json.msg("put").put("x", x).put("path", remoteFolder).put("n", name).put("s", size).put("m", modifiedMs / 1000))
            return sendBody(x, o, input, size, progress, cancelled)
        } finally { outs.remove(x) }
    }

    private fun sendBody(x: Int, o: Outgoing, input: InputStream, size: Long, progress: ((Long) -> Unit)?, cancelled: () -> Boolean): String {
        try {
            var sent = 0L
            val buf = ByteArray(CHUNK)
            fun check() {
                if (cancelled()) throw InterruptedException("cancelled")
                if (closed) throw IOException("The connection ended.")
                o.error?.let { throw IOException(it) }
            }
            while (sent < size) {
                o.lock.withLock { while (sent - o.confirmed >= WINDOW) { check(); o.changed.await(200, TimeUnit.MILLISECONDS) }; check() }
                val n = input.read(buf, 0, minOf(buf.size.toLong(), size - sent).toInt())
                if (n < 0) throw IOException("The file got shorter while it was being sent.")
                val m = ByteArray(4 + n)
                for (i in 0..3) m[i] = (x shr (8 * i)).toByte()
                System.arraycopy(buf, 0, m, 4, n)
                data(m)
                sent += n
                progress?.invoke(o.confirmed)
            }
            o.lock.withLock { while (o.done == null) { check(); o.changed.await(200, TimeUnit.MILLISECONDS) } }
            return o.done!!
        } catch (e: Exception) {
            if (o.error == null) json(Json.msg("fcancel").put("x", x))
            throw e
        }
    }

    // ---------- receiving ----------

    fun download(remoteFile: String, folder: File, name: String, progress: (Long) -> Unit, cancelled: () -> Boolean): File {
        val x = next.incrementAndGet()
        val i = Incoming(folder, name, progress)
        ins[x] = i
        json(Json.msg("get").put("x", x).put("path", remoteFile))
        while (!i.finished.await(200, TimeUnit.MILLISECONDS)) if (cancelled()) { cancelIn(x, "cancelled", true); throw InterruptedException("cancelled") }
        return i.result ?: throw IOException(i.error ?: "The copy failed.")
    }

    private fun openIn(i: Incoming) {
        val t = safeTarget(i.folder, i.name)
        t.parentFile?.mkdirs()
        if (i.size < 0 || i.size > (t.parentFile?.usableSpace ?: Long.MAX_VALUE)) throw IOException("Not enough free space.")
        val p = freeName(File(t.path + PART))
        i.part = p
        i.out = FileOutputStream(p)
    }

    fun onData(m: ByteArray) {
        if (m.size < 5) return
        val x = (m[0].toInt() and 255) or ((m[1].toInt() and 255) shl 8) or ((m[2].toInt() and 255) shl 16) or (m[3].toInt() shl 24)
        val i = ins[x] ?: return
        val out = i.out ?: return
        try {
            val n = m.size - 4
            if (i.received + n > i.size) throw IOException("More data than announced.")
            out.write(m, 4, n)
            i.received += n
            if (i.received - i.reported >= 256 * 1024) { i.reported = i.received; json(Json.msg("fack").put("x", x).put("b", i.received)) }
            i.progress?.invoke(i.received)
            if (i.received == i.size) finishIn(x, i)
        } catch (e: Exception) { cancelIn(x, e.message ?: "The copy failed.", true) }
    }

    private fun finishIn(x: Int, i: Incoming) {
        i.out!!.close()
        val final = freeName(safeTarget(i.folder, i.name))
        if (!i.part!!.renameTo(final)) throw IOException("The file could not be saved.")
        final.setLastModified(i.modified * 1000)
        ins.remove(x)
        json(Json.msg("fdone").put("x", x).put("n", final.name))
        i.result = final
        i.finished.countDown()
        if (serve) onDone(final, true)
    }

    private fun cancelIn(x: Int, why: String, tell: Boolean) {
        val i = ins.remove(x) ?: return
        try { i.out?.close() } catch (_: Exception) {}
        i.part?.delete()
        if (tell) json(Json.msg("ferr").put("x", x).put("err", why))
        i.error = why
        i.finished.countDown()
    }

    // ---------- messages ----------

    fun onJson(m: JSONObject) {
        val x = Json.int(m, "x").toInt()
        when (Json.str(m, "t")) {
            "ls", "mk" -> if (serve) thread(isDaemon = true) { answer(m) }
            "lsr" -> asks[Json.int(m, "r").toInt()]?.let { it.second[0] = m; it.first.countDown() }
            "put" -> if (serve && !ins.containsKey(x)) try {
                val path = Json.str(m, "path")
                val i = Incoming(if (path == "") downloads else allowed(path), Json.str(m, "n"), null)
                i.size = Json.int(m, "s"); i.modified = Json.int(m, "m")
                openIn(i)
                ins[x] = i
                if (i.size == 0L) finishIn(x, i)
            } catch (e: Exception) { json(Json.msg("ferr").put("x", x).put("err", e.message ?: "error")) }
            "get" -> if (serve) thread(isDaemon = true) { serveFile(x, Json.str(m, "path")) }
            "gok" -> ins[x]?.let { i ->
                if (i.out != null) return
                i.size = Json.int(m, "s"); i.modified = Json.int(m, "m")
                try { openIn(i); if (i.size == 0L) finishIn(x, i) } catch (e: Exception) { cancelIn(x, e.message ?: "error", true) }
            }
            "fack" -> outs[x]?.update { confirmed = Json.int(m, "b") }
            "fdone" -> outs[x]?.update { done = Json.str(m, "n") }
            "ferr" -> { val o = outs[x]; if (o != null) o.update { error = Json.str(m, "err") } else cancelIn(x, Json.str(m, "err"), false) }
            "fcancel" -> cancelIn(x, "The copy was cancelled.", false)
        }
    }

    // ---------- serving ----------

    private fun allowed(path: String): File {
        val f = File(path).canonicalFile
        for (r in roots()) {
            val root = r.folder.canonicalFile
            if (f == root || f.path.startsWith(root.path + "/")) return f
        }
        throw IOException("This folder can't be opened from here.")
    }

    private fun serveFile(x: Int, path: String) {
        val o = Outgoing()
        if (outs.putIfAbsent(x, o) != null) return
        try {
            val f = allowed(path)
            f.inputStream().use { s ->
                json(Json.msg("gok").put("x", x).put("s", f.length()).put("m", f.lastModified() / 1000))
                sendBody(x, o, s, f.length(), null) { false }
            }
            onDone(f, false)
        } catch (e: Exception) {
            json(Json.msg("ferr").put("x", x).put("err", e.message ?: "error"))
        } finally { outs.remove(x) }
    }

    private fun item(f: File, name: String) = JSONObject().put("n", name).put("p", f.path).put("d", f.isDirectory)
        .put("s", if (f.isDirectory) 0L else f.length()).put("m", f.lastModified() / 1000)

    private fun answer(m: JSONObject) {
        val a = Json.msg("lsr").put("r", Json.int(m, "r"))
        try {
            val path = Json.str(m, "path")
            if (Json.str(m, "t") == "mk") {
                val t = safeTarget(allowed(path), Json.str(m, "n"))
                if (!t.isDirectory && !t.mkdirs()) throw IOException("The folder could not be made.")
                json(a)
                return
            }
            val items = JSONArray()
            if (path == "") {
                for (r in roots()) items.put(item(r.folder, r.name))
            } else {
                val dir = allowed(path)
                if (Json.bool(m, "tree")) {
                    for (f in dir.walkTopDown().onEnter { !it.name.startsWith(".") }) if (f.isFile && !f.name.startsWith(".")) {
                        items.put(item(f, f.relativeTo(dir).path))
                        if (items.length() > 10_000) throw IOException("This folder has more than 10,000 files. Copy its subfolders one by one.")
                    }
                } else {
                    val list = dir.listFiles() ?: throw IOException("This folder can't be read.")
                    for (f in list.filter { !it.name.startsWith(".") }.sortedWith(compareBy({ !it.isDirectory }, { it.name.lowercase() })).take(10_000)) items.put(item(f, f.name))
                }
                a.put("up", if (roots().any { it.folder.canonicalFile == dir }) "" else dir.parent)
                a.put("path", dir.path)
            }
            if (path == "") a.put("path", "")
            a.put("items", items)
        } catch (e: Exception) { a.put("err", e.message ?: "error") }
        json(a)
    }

    /** The line is gone: every copy stops and half-written files are removed. */
    fun close() {
        closed = true
        for (x in ins.keys.toList()) cancelIn(x, "The connection ended.", false)
        for (o in outs.values) o.update {}
        for (q in asks.values) q.first.countDown()
    }
}
