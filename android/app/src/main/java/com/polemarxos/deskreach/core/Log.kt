package com.polemarxos.deskreach.core

import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/** The app's log: in memory only (Settings > Log shows and shares it). */
object Log {
    private const val MAX = 600
    private val lines = ArrayDeque<String>()
    private val fmt = SimpleDateFormat("HH:mm:ss.SSS", Locale.US)
    /** Tests set this to see the log on the console. */
    @Volatile var echo = false

    fun write(text: String, ex: Throwable? = null) {
        val line = synchronized(fmt) { fmt.format(Date()) } + "  " + text +
            (if (ex != null) " | " + ex.javaClass.simpleName + ": " + (ex.message ?: "") else "")
        synchronized(lines) {
            lines.addLast(line)
            while (lines.size > MAX) lines.removeFirst()
        }
        if (echo) println(line)
    }

    fun text(): String = synchronized(lines) { lines.joinToString("\n") }
}
