package com.polemarxos.deskreach.core

/**
 * KCP – a reliable, ordered stream over UDP (port of ikcp.c by skywind3000, the protocol KcpSharp speaks).
 * Packet: conv(4) cmd(1) frg(1) wnd(2) ts(4) sn(4) una(4) len(4) data, little endian. Not thread-safe: the owner
 * locks around every call.
 */
class Kcp(private val conv: Int, private val output: (ByteArray, Int) -> Unit) {
    companion object {
        const val RTO_NDL = 30
        const val RTO_MIN = 100
        const val RTO_DEF = 200
        const val RTO_MAX = 60000
        const val CMD_PUSH = 81
        const val CMD_ACK = 82
        const val CMD_WASK = 83
        const val CMD_WINS = 84
        const val ASK_SEND = 1
        const val ASK_TELL = 2
        const val WND_SND = 32
        const val WND_RCV = 128
        const val MTU_DEF = 1400
        const val INTERVAL = 100
        const val OVERHEAD = 24
        const val THRESH_INIT = 2
        const val THRESH_MIN = 2
        const val PROBE_INIT = 7000
        const val PROBE_LIMIT = 120000
        const val FASTACK_LIMIT = 5

        fun diff(later: Int, earlier: Int): Int = later - earlier

        fun readConv(b: ByteArray, off: Int): Int = le32(b, off)

        private fun le32(b: ByteArray, o: Int): Int =
            (b[o].toInt() and 0xff) or ((b[o + 1].toInt() and 0xff) shl 8) or ((b[o + 2].toInt() and 0xff) shl 16) or ((b[o + 3].toInt() and 0xff) shl 24)

        private fun le16(b: ByteArray, o: Int): Int = (b[o].toInt() and 0xff) or ((b[o + 1].toInt() and 0xff) shl 8)
    }

    private class Seg(size: Int) {
        var conv = 0; var cmd = 0; var frg = 0; var wnd = 0; var ts = 0; var sn = 0; var una = 0
        var resendts = 0; var rto = 0; var fastack = 0; var xmit = 0
        var data: ByteArray = ByteArray(size)
        val len: Int get() = data.size
    }

    var mtu = MTU_DEF; private set
    var mss = MTU_DEF - OVERHEAD; private set
    private var state = 0
    private var sndUna = 0; private var sndNxt = 0; private var rcvNxt = 0
    private var tsRecent = 0; private var tsLastack = 0; private var ssthresh = THRESH_INIT
    private var rxRttval = 0; private var rxSrtt = 0; private var rxRto = RTO_DEF; private var rxMinrto = RTO_MIN
    private var sndWnd = WND_SND; private var rcvWnd = WND_RCV; private var rmtWnd = WND_RCV; private var cwnd = 0; private var probe = 0
    private var current = 0; private var interval = INTERVAL; private var tsFlush = INTERVAL; private var xmit = 0
    private var nodelay = 0; private var updated = false
    private var tsProbe = 0; private var probeWait = 0
    private var deadLink = 20; private var incr = 0
    private val sndQueue = ArrayDeque<Seg>()
    private val rcvQueue = ArrayDeque<Seg>()
    private val sndBuf = ArrayList<Seg>()
    private val rcvBuf = ArrayList<Seg>()
    private val acklist = ArrayList<Int>()     // sn, ts pairs
    private var buffer = ByteArray((MTU_DEF + OVERHEAD) * 3)
    private var fastresend = 0
    private var fastlimit = FASTACK_LIMIT
    private var nocwnd = 0
    var stream = false

    // ---------- user side ----------

    /** Bytes available to read now (stream mode: everything queued). */
    fun peekSize(): Int {
        val seg = rcvQueue.firstOrNull() ?: return -1
        if (stream) return rcvQueue.sumOf { it.len }
        if (seg.frg == 0) return seg.len
        if (rcvQueue.size < seg.frg + 1) return -1
        var length = 0
        for (s in rcvQueue) {
            length += s.len
            if (s.frg == 0) break
        }
        return length
    }

    /** Reads up to len bytes into buf (stream mode); returns the count, or -1 when nothing is there. */
    fun recv(buf: ByteArray, off: Int, len: Int): Int {
        if (rcvQueue.isEmpty()) return -1
        val recover = rcvQueue.size >= rcvWnd
        var n = 0
        while (n < len && rcvQueue.isNotEmpty()) {
            val seg = rcvQueue.first()
            val take = minOf(seg.len, len - n)
            System.arraycopy(seg.data, 0, buf, off + n, take)
            n += take
            if (take < seg.len) {
                seg.data = seg.data.copyOfRange(take, seg.len)      // stream mode: keep the rest
                break
            }
            rcvQueue.removeFirst()
            if (!stream && seg.frg == 0) break
        }
        moveRcvBufToQueue()
        if (rcvQueue.size < rcvWnd && recover) probe = probe or ASK_TELL
        return n
    }

    private fun moveRcvBufToQueue() {
        while (rcvBuf.isNotEmpty()) {
            val seg = rcvBuf[0]
            if (seg.sn == rcvNxt && rcvQueue.size < rcvWnd) {
                rcvBuf.removeAt(0)
                rcvQueue.addLast(seg)
                rcvNxt++
            } else break
        }
    }

    /** Queues data for sending. */
    fun send(buf: ByteArray, off: Int, len: Int): Int {
        var offset = off
        var left = len
        if (stream && sndQueue.isNotEmpty()) {
            val old = sndQueue.last()
            if (old.len < mss) {
                val capacity = mss - old.len
                val extend = minOf(left, capacity)
                val seg = Seg(old.len + extend)
                System.arraycopy(old.data, 0, seg.data, 0, old.len)
                System.arraycopy(buf, offset, seg.data, old.len, extend)
                seg.frg = 0
                sndQueue.removeLast()
                sndQueue.addLast(seg)
                offset += extend
                left -= extend
            }
            if (left <= 0) return 0
        }
        val count = if (left <= mss) 1 else (left + mss - 1) / mss
        if (count >= WND_RCV && !stream) return -2
        for (i in 0 until maxOf(count, 1)) {
            val size = minOf(left, mss)
            val seg = Seg(size)
            if (size > 0) System.arraycopy(buf, offset, seg.data, 0, size)
            seg.frg = if (!stream) count - i - 1 else 0
            sndQueue.addLast(seg)
            offset += size
            left -= size
            if (left <= 0) break
        }
        return 0
    }

    private fun updateAck(rtt: Int) {
        if (rxSrtt == 0) {
            rxSrtt = rtt
            rxRttval = rtt / 2
        } else {
            var delta = rtt - rxSrtt
            if (delta < 0) delta = -delta
            rxRttval = (3 * rxRttval + delta) / 4
            rxSrtt = (7 * rxSrtt + rtt) / 8
            if (rxSrtt < 1) rxSrtt = 1
        }
        val rto = rxSrtt + maxOf(interval, 4 * rxRttval)
        rxRto = rto.coerceIn(rxMinrto, RTO_MAX)
    }

    private fun shrinkBuf() {
        sndUna = if (sndBuf.isNotEmpty()) sndBuf[0].sn else sndNxt
    }

    private fun parseAck(sn: Int) {
        if (diff(sn, sndUna) < 0 || diff(sn, sndNxt) >= 0) return
        val it = sndBuf.iterator()
        while (it.hasNext()) {
            val seg = it.next()
            if (sn == seg.sn) { it.remove(); break }
            if (diff(sn, seg.sn) < 0) break
        }
    }

    private fun parseUna(una: Int) {
        val it = sndBuf.iterator()
        while (it.hasNext()) {
            val seg = it.next()
            if (diff(una, seg.sn) > 0) it.remove() else break
        }
    }

    private fun parseFastack(sn: Int, ts: Int) {
        if (diff(sn, sndUna) < 0 || diff(sn, sndNxt) >= 0) return
        for (seg in sndBuf) {
            if (diff(sn, seg.sn) < 0) break
            else if (sn != seg.sn) seg.fastack++
        }
    }

    private fun parseData(newseg: Seg) {
        val sn = newseg.sn
        if (diff(sn, rcvNxt + rcvWnd) >= 0 || diff(sn, rcvNxt) < 0) return
        var insertAt = rcvBuf.size
        var repeat = false
        for (i in rcvBuf.indices.reversed()) {
            val seg = rcvBuf[i]
            if (seg.sn == sn) { repeat = true; break }
            if (diff(sn, seg.sn) > 0) { insertAt = i + 1; break }
            insertAt = i
        }
        if (!repeat) rcvBuf.add(insertAt, newseg)
        moveRcvBufToQueue()
    }

    /** A packet from the other side; returns <0 when it isn't valid for this conversation. */
    fun input(data: ByteArray, size: Int): Int {
        val prevUna = sndUna
        var maxack = 0
        var latestTs = 0
        var flag = false
        if (size < OVERHEAD) return -1
        var off = 0
        var left = size
        while (true) {
            if (left < OVERHEAD) break
            val conv = le32(data, off)
            if (conv != this.conv) return -1
            val cmd = data[off + 4].toInt() and 0xff
            val frg = data[off + 5].toInt() and 0xff
            val wnd = le16(data, off + 6)
            val ts = le32(data, off + 8)
            val sn = le32(data, off + 12)
            val una = le32(data, off + 16)
            val len = le32(data, off + 20)
            off += OVERHEAD
            left -= OVERHEAD
            if (left < len || len < 0) return -2
            if (cmd != CMD_PUSH && cmd != CMD_ACK && cmd != CMD_WASK && cmd != CMD_WINS) return -3
            rmtWnd = wnd
            parseUna(una)
            shrinkBuf()
            when (cmd) {
                CMD_ACK -> {
                    if (diff(current, ts) >= 0) updateAck(diff(current, ts))
                    parseAck(sn)
                    shrinkBuf()
                    if (!flag) {
                        flag = true
                        maxack = sn
                        latestTs = ts
                    } else if (diff(sn, maxack) > 0) {
                        maxack = sn
                        latestTs = ts
                    }
                }
                CMD_PUSH -> {
                    if (diff(sn, rcvNxt + rcvWnd) < 0) {
                        acklist.add(sn); acklist.add(ts)
                        if (diff(sn, rcvNxt) >= 0) {
                            val seg = Seg(len)
                            seg.conv = conv; seg.cmd = cmd; seg.frg = frg; seg.wnd = wnd; seg.ts = ts; seg.sn = sn; seg.una = una
                            if (len > 0) System.arraycopy(data, off, seg.data, 0, len)
                            parseData(seg)
                        }
                    }
                }
                CMD_WASK -> probe = probe or ASK_TELL
                CMD_WINS -> {}
            }
            off += len
            left -= len
        }
        if (flag) parseFastack(maxack, latestTs)
        if (diff(sndUna, prevUna) > 0) {
            if (cwnd < rmtWnd) {
                val mss = this.mss
                if (cwnd < ssthresh) {
                    cwnd++
                    incr += mss
                } else {
                    if (incr < mss) incr = mss
                    incr += (mss * mss) / incr + (mss / 16)
                    if ((cwnd + 1) * mss <= incr) cwnd = (incr + mss - 1) / if (mss > 0) mss else 1
                }
                if (cwnd > rmtWnd) {
                    cwnd = rmtWnd
                    incr = rmtWnd * mss
                }
            }
        }
        return 0
    }

    private fun wndUnused(): Int = if (rcvQueue.size < rcvWnd) rcvWnd - rcvQueue.size else 0

    private fun encode(seg: Seg, buf: ByteArray, o: Int): Int {
        fun w32(v: Int, at: Int) { buf[at] = v.toByte(); buf[at + 1] = (v ushr 8).toByte(); buf[at + 2] = (v ushr 16).toByte(); buf[at + 3] = (v ushr 24).toByte() }
        w32(conv, o)
        buf[o + 4] = seg.cmd.toByte()
        buf[o + 5] = seg.frg.toByte()
        buf[o + 6] = seg.wnd.toByte(); buf[o + 7] = (seg.wnd ushr 8).toByte()
        w32(seg.ts, o + 8); w32(seg.sn, o + 12); w32(seg.una, o + 16); w32(seg.len, o + 20)
        return o + OVERHEAD
    }

    /** Sends what is due now. */
    fun flush() {
        if (!updated) return
        val current = this.current
        var ptr = 0
        var change = false
        var lost = false
        val seg = Seg(0)
        seg.conv = conv
        seg.cmd = CMD_ACK
        seg.wnd = wndUnused()
        seg.una = rcvNxt

        // acknowledges
        var i = 0
        while (i < acklist.size) {
            if (ptr + OVERHEAD > mtu) { output(buffer, ptr); ptr = 0 }
            seg.sn = acklist[i]; seg.ts = acklist[i + 1]
            ptr = encode(seg, buffer, ptr)
            i += 2
        }
        acklist.clear()

        // window probing
        if (rmtWnd == 0) {
            if (probeWait == 0) {
                probeWait = PROBE_INIT
                tsProbe = current + probeWait
            } else if (diff(current, tsProbe) >= 0) {
                if (probeWait < PROBE_INIT) probeWait = PROBE_INIT
                probeWait += probeWait / 2
                if (probeWait > PROBE_LIMIT) probeWait = PROBE_LIMIT
                tsProbe = current + probeWait
                probe = probe or ASK_SEND
            }
        } else {
            tsProbe = 0
            probeWait = 0
        }
        if ((probe and ASK_SEND) != 0) {
            seg.cmd = CMD_WASK
            if (ptr + OVERHEAD > mtu) { output(buffer, ptr); ptr = 0 }
            ptr = encode(seg, buffer, ptr)
        }
        if ((probe and ASK_TELL) != 0) {
            seg.cmd = CMD_WINS
            if (ptr + OVERHEAD > mtu) { output(buffer, ptr); ptr = 0 }
            ptr = encode(seg, buffer, ptr)
        }
        probe = 0

        // move data from the send queue into the send buffer
        var cwnd = minOf(sndWnd, rmtWnd)
        if (nocwnd == 0) cwnd = minOf(this.cwnd, cwnd)
        while (diff(sndNxt, sndUna + cwnd) < 0) {
            val newseg = sndQueue.removeFirstOrNull() ?: break
            newseg.conv = conv
            newseg.cmd = CMD_PUSH
            newseg.wnd = seg.wnd
            newseg.ts = current
            newseg.sn = sndNxt++
            newseg.una = rcvNxt
            newseg.resendts = current
            newseg.rto = rxRto
            newseg.fastack = 0
            newseg.xmit = 0
            sndBuf.add(newseg)
        }

        val resent = if (fastresend > 0) fastresend else Int.MAX_VALUE
        val rtomin = if (nodelay == 0) rxRto shr 3 else 0

        for (segment in sndBuf) {
            var needsend = false
            if (segment.xmit == 0) {
                needsend = true
                segment.xmit++
                segment.rto = rxRto
                segment.resendts = current + segment.rto + rtomin
            } else if (diff(current, segment.resendts) >= 0) {
                needsend = true
                segment.xmit++
                xmit++
                if (nodelay == 0) segment.rto += maxOf(segment.rto, rxRto)
                else {
                    val step = if (nodelay < 2) segment.rto else rxRto
                    segment.rto += step / 2
                }
                segment.resendts = current + segment.rto
                lost = true
            } else if (segment.fastack >= resent) {
                if (segment.xmit <= fastlimit || fastlimit <= 0) {
                    needsend = true
                    segment.xmit++
                    segment.fastack = 0
                    segment.resendts = current + segment.rto
                    change = true
                }
            }
            if (needsend) {
                segment.ts = current
                segment.wnd = seg.wnd
                segment.una = rcvNxt
                val need = OVERHEAD + segment.len
                if (ptr + need > mtu) { output(buffer, ptr); ptr = 0 }
                ptr = encode(segment, buffer, ptr)
                if (segment.len > 0) {
                    System.arraycopy(segment.data, 0, buffer, ptr, segment.len)
                    ptr += segment.len
                }
                if (segment.xmit >= deadLink) state = -1
            }
        }
        if (ptr > 0) output(buffer, ptr)

        if (change) {
            val inflight = sndNxt - sndUna
            ssthresh = maxOf(inflight / 2, THRESH_MIN)
            this.cwnd = ssthresh + resent
            incr = this.cwnd * mss
        }
        if (lost) {
            ssthresh = maxOf(cwnd / 2, THRESH_MIN)
            this.cwnd = 1
            incr = mss
        }
        if (this.cwnd < 1) {
            this.cwnd = 1
            incr = mss
        }
    }

    /** Call every few ms with the current time in ms. */
    fun update(currentMs: Int) {
        current = currentMs
        if (!updated) {
            updated = true
            tsFlush = current
        }
        var slap = diff(current, tsFlush)
        if (slap >= 10000 || slap < -10000) {
            tsFlush = current
            slap = 0
        }
        if (slap >= 0) {
            tsFlush += interval
            if (diff(current, tsFlush) >= 0) tsFlush = current + interval
            flush()
        }
    }

    fun setMtu(mtu: Int) {
        require(mtu >= 50)
        buffer = ByteArray((mtu + OVERHEAD) * 3)
        this.mtu = mtu
        mss = mtu - OVERHEAD
    }

    fun setNodelay(nodelay: Int, interval: Int, resend: Int, nc: Int) {
        if (nodelay >= 0) {
            this.nodelay = nodelay
            rxMinrto = if (nodelay != 0) RTO_NDL else RTO_MIN
        }
        if (interval >= 0) this.interval = interval.coerceIn(10, 5000)
        if (resend >= 0) fastresend = resend
        if (nc >= 0) nocwnd = nc
    }

    fun setWndSize(snd: Int, rcv: Int) {
        if (snd > 0) sndWnd = snd
        if (rcv > 0) rcvWnd = maxOf(rcv, WND_RCV)
    }

    /** Segments queued but not yet sent (not in flight). */
    fun queued(): Int = sndQueue.size

    /** Segments waiting to be sent or acknowledged. */
    fun waitSnd(): Int = sndBuf.size + sndQueue.size

    /** Ask the other side to tell its window (used as a keep-alive). */
    fun requestTell() {
        probe = probe or ASK_TELL
    }

    val isDead: Boolean get() = state != 0
}
