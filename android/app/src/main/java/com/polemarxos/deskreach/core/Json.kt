package com.polemarxos.deskreach.core

import org.json.JSONArray
import org.json.JSONObject

/** Reading DeskReach messages leniently (numbers may arrive as text, missing fields get defaults). */
object Json {
    fun str(o: JSONObject?, name: String, def: String = ""): String {
        if (o == null || !o.has(name) || o.isNull(name)) return def
        val v = o.opt(name)
        return if (v is String) v else v.toString()
    }

    fun num(o: JSONObject?, name: String, def: Double = 0.0): Double {
        if (o == null || !o.has(name) || o.isNull(name)) return def
        return when (val v = o.opt(name)) {
            is Number -> v.toDouble()
            is String -> v.trim().toDoubleOrNull() ?: def
            else -> def
        }
    }

    fun int(o: JSONObject?, name: String, def: Long = 0): Long {
        if (o == null || !o.has(name) || o.isNull(name)) return def
        return when (val v = o.opt(name)) {
            is Int -> v.toLong()
            is Long -> v
            is Number -> {
                val d = v.toDouble()
                if (d.isNaN() || Math.abs(d) >= 9.0e18) def else Math.round(d)
            }
            is String -> v.trim().toLongOrNull() ?: v.trim().toDoubleOrNull()?.let { if (it.isNaN()) def else Math.round(it) } ?: def
            else -> def
        }
    }

    fun bool(o: JSONObject?, name: String, def: Boolean = false): Boolean {
        if (o == null || !o.has(name)) return def
        return when (val v = o.opt(name)) {
            is Boolean -> v
            else -> def
        }
    }

    fun msg(type: String): JSONObject = JSONObject().put("t", type)

    fun strings(a: Any?): List<String> {
        val arr = a as? JSONArray ?: return emptyList()
        val list = ArrayList<String>()
        for (i in 0 until arr.length()) {
            val v = arr.opt(i)
            if (v is String) list.add(v)
        }
        return list
    }

    fun array(items: Iterable<String>): JSONArray {
        val a = JSONArray()
        for (s in items) a.put(s)
        return a
    }

    /** JSON numbers for doubles: whole numbers without ".0" (like .NET writes them). */
    fun d(v: Double): Any = if (!v.isNaN() && !v.isInfinite() && v == Math.floor(v) && Math.abs(v) < 1e15) v.toLong() else v
}
