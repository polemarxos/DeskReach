package com.polemarxos.deskreach.core

/** What the connected person may do. */
object Permission {
    const val CONTROL = 1
    const val FILES = 2
    const val CLIPBOARD = 4
    const val SOUND = 8
}

/** One step of mouse, keyboard or phone input, as sent on the line: op(1) | a(2) | b(2) | c(2), little endian. */
class InputStep(val op: Int, val a: Int, val b: Int = 0, val c: Int = 0) {
    fun bytes(): ByteArray = byteArrayOf(op.toByte(), a.toByte(), (a shr 8).toByte(), b.toByte(), (b shr 8).toByte(), c.toByte(), (c shr 8).toByte())

    companion object {
        const val MOVE = 1
        const val BUTTON = 2
        const val WHEEL = 3
        const val KEY = 4
        /** A letter as text (one UTF-16 unit), whatever keyboard language the other side has. */
        const val CHAR = 5
        /** Phone buttons: 1 back, 2 home, 3 recent apps, 4 notifications. */
        const val PHONE = 6

        fun move(x: Int, y: Int) = InputStep(MOVE, x, y)
        fun button(n: Int, down: Boolean) = InputStep(BUTTON, n, if (down) 1 else 0)
        fun wheel(delta: Int, horizontal: Boolean = false) = InputStep(WHEEL, delta and 0xffff, if (horizontal) 1 else 0)
        fun key(vk: Int, down: Boolean) = InputStep(KEY, vk, 0, (if (down) 1 else 0) or (if (vk in EXTENDED) 2 else 0))
        fun char(ch: Char) = InputStep(CHAR, ch.code)
        fun phone(action: Int) = InputStep(PHONE, action)

        /** Arrows, Insert, Delete, Home, End, Page Up/Down, Windows keys. */
        private val EXTENDED = setOf(0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C)

        fun read(m: ByteArray): InputStep? {
            if (m.size != 7 || m[0] !in 1..6) return null
            fun u(i: Int) = (m[i].toInt() and 255) or ((m[i + 1].toInt() and 255) shl 8)
            return InputStep(m[0].toInt(), u(1), u(3), u(5))
        }
    }

    /** Wheel steps come as signed 16 bits. */
    val signedA: Int get() = a.toShort().toInt()
}

/** Which permission a message for files, clipboard, chat or sound needs; null = not one of those. */
fun neededPermission(kind: Int, type: String): Int? = when (kind) {
    Kind.FILE -> Permission.FILES
    Kind.VOICE -> 0
    Kind.SOUND -> Permission.SOUND
    Kind.JSON -> when (type) {
        "chat", "mic" -> 0
        "clip" -> Permission.CLIPBOARD
        "snd" -> Permission.SOUND
        "ls", "lsr", "mk", "put", "pok", "get", "gok", "fack", "fend", "fdone", "ferr", "fcancel" -> Permission.FILES
        else -> null
    }
    else -> null
}
