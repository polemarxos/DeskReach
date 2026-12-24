package com.polemarxos.deskreach.core

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.HttpURLConnection
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.net.URL

/**
 * Asks the home router (UPnP Internet Gateway Device) to forward a TCP port to this phone, so the other device can connect
 * without anyone opening ports by hand. The forward is removed when the connection ends.
 */
class UpnpPortMapper {
    companion object {
        val SERVICE_TYPES = listOf(
            "urn:schemas-upnp-org:service:WANIPConnection:2",
            "urn:schemas-upnp-org:service:WANIPConnection:1",
            "urn:schemas-upnp-org:service:WANPPPConnection:1",
        )

        fun headerValue(response: String, name: String): String? {
            for (line in response.split("\r\n", "\n")) {
                val i = line.indexOf(':')
                if (i > 0 && line.substring(0, i).trim().equals(name, ignoreCase = true)) return line.substring(i + 1).trim()
            }
            return null
        }

        /** Every internet-connection service in a device description, in the order they are listed. */
        fun findServices(xml: String, location: String): List<Pair<String, String>> {
            val list = ArrayList<Pair<String, String>>()
            val base = Regex("<(?:\\w+:)?URLBase>\\s*([^<]+?)\\s*</(?:\\w+:)?URLBase>").find(xml)?.groupValues?.get(1)
            val baseUrl = URL(base ?: location)
            for (m in Regex("<(?:\\w+:)?service>(.*?)</(?:\\w+:)?service>", RegexOption.DOT_MATCHES_ALL).findAll(xml)) {
                val body = m.groupValues[1]
                val st = Regex("<(?:\\w+:)?serviceType>\\s*([^<]+?)\\s*</").find(body)?.groupValues?.get(1)
                val ctrl = Regex("<(?:\\w+:)?controlURL>\\s*([^<]*?)\\s*</").find(body)?.groupValues?.get(1)
                if (st != null && st in SERVICE_TYPES && !ctrl.isNullOrEmpty()) list.add(URL(baseUrl, ctrl).toString() to st)
            }
            return list
        }

        private fun soapError(text: String?): String {
            val m = Regex("<errorDescription>([^<]*)</errorDescription>").find(text ?: "")
            return m?.groupValues?.get(1) ?: if (text.isNullOrEmpty()) "no answer" else "error"
        }
    }

    private var controlUrl: String? = null
    private var serviceType: String? = null
    @Volatile var mappedPort = 0; private set
    @Volatile var externalAddress: InetAddress? = null; private set

    /** "" when it worked, otherwise why not. Tries every router that answered and every connection it offers. */
    fun map(internalPort: Int, cancelled: () -> Boolean = { false }): String {
        try {
            val locations = discoverAll()
            if (locations.isEmpty()) return "No router answered (UPnP may be switched off in the router)."
            val lan = NetUtil.primaryLanAddress() ?: return "No local network address."
            var lastError = ""
            var anyService = false
            for (location in locations) {
                if (cancelled()) return "cancelled"
                val services = try {
                    findServices(Signaling.httpGet(location, 6000), location)
                } catch (e: Exception) {
                    Log.write("UPnP: can't read $location", e)
                    continue
                }
                for ((ctrl, st) in services) {
                    anyService = true
                    controlUrl = ctrl
                    serviceType = st
                    val ipr = trySoap("GetExternalIPAddress", "")
                    var ext: InetAddress? = null
                    if (ipr.first) {
                        val m = Regex("<NewExternalIPAddress>\\s*([^<\\s]*)\\s*</NewExternalIPAddress>").find(ipr.second)
                        ext = m?.groupValues?.get(1)?.let { NetUtil.parseEndpoint("$it:1")?.address }
                    }
                    if (ext == null || ext.isAnyLocalAddress) {
                        Log.write("UPnP: $st at $ctrl has no internet address, skipped")
                        lastError = "the router's active connection was not found"
                        continue
                    }
                    outer@ for (lease in listOf(0, 3600)) {
                        for (port in listOf(internalPort, internalPort + 1, internalPort + 7, internalPort + 13, internalPort + 101)) {
                            val body = "<NewRemoteHost></NewRemoteHost>" +
                                "<NewExternalPort>$port</NewExternalPort>" +
                                "<NewProtocol>TCP</NewProtocol>" +
                                "<NewInternalPort>$internalPort</NewInternalPort>" +
                                "<NewInternalClient>${lan.hostAddress}</NewInternalClient>" +
                                "<NewEnabled>1</NewEnabled>" +
                                "<NewPortMappingDescription>DeskReach</NewPortMappingDescription>" +
                                "<NewLeaseDuration>$lease</NewLeaseDuration>"
                            val r = trySoap("AddPortMapping", body)
                            if (r.first) {
                                mappedPort = port
                                externalAddress = ext
                                Log.write("UPnP: port $port forwarded by $st (lease $lease)")
                                if (NetUtil.isPrivateV4(ext)) {
                                    return "The port is open on your router, but your internet provider puts the router behind its own network (CGNAT), so it can't be reached from outside."
                                }
                                return ""
                            }
                            lastError = soapError(r.second)
                            if (!lastError.lowercase().contains("conflict") && !r.second.contains("<errorCode>718</errorCode>")) continue@outer
                        }
                    }
                    Log.write("UPnP: $st refused ($lastError)")
                }
            }
            if (!anyService) return "The router does not offer port forwarding over UPnP."
            return "The router refused the port forward ($lastError)."
        } catch (e: Exception) {
            Log.write("UPnP failed", e)
            return "UPnP failed: " + (e.message ?: e.javaClass.simpleName)
        }
    }

    fun unmap() {
        if (mappedPort == 0 || controlUrl == null) return
        try {
            soap("DeletePortMapping", "<NewRemoteHost></NewRemoteHost><NewExternalPort>$mappedPort</NewExternalPort><NewProtocol>TCP</NewProtocol>", 3000)
        } catch (e: Exception) {
            Log.write("UPnP unmap failed", e)
        }
        mappedPort = 0
    }

    private fun trySoap(action: String, body: String): Pair<Boolean, String> = try {
        soap(action, body, 6000)
    } catch (e: Exception) {
        false to (e.message ?: "")
    }

    private fun soap(action: String, body: String, timeoutMs: Int): Pair<Boolean, String> {
        val envelope = "<?xml version=\"1.0\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
            "<s:Body><u:$action xmlns:u=\"$serviceType\">$body</u:$action></s:Body></s:Envelope>"
        val c = URL(controlUrl).openConnection() as HttpURLConnection
        c.connectTimeout = timeoutMs
        c.readTimeout = timeoutMs
        c.requestMethod = "POST"
        c.doOutput = true
        c.setRequestProperty("Content-Type", "text/xml; charset=utf-8")
        c.setRequestProperty("SOAPAction", "\"$serviceType#$action\"")
        try {
            c.outputStream.use { it.write(envelope.toByteArray(Charsets.UTF_8)) }
            val code = c.responseCode
            val text = try { (if (code < 400) c.inputStream else c.errorStream)?.bufferedReader()?.use { it.readText() } ?: "" } catch (e: Exception) { "" }
            return (code in 200..299) to text
        } finally {
            c.disconnect()
        }
    }

    /** SSDP M-SEARCH on the LAN; every device description that answered, internet gateways first. */
    private fun discoverAll(): List<String> {
        val gateways = ArrayList<String>()
        val others = ArrayList<String>()
        val lan = NetUtil.primaryLanAddress()
        DatagramSocket(InetSocketAddress(lan ?: InetAddress.getByName("0.0.0.0"), 0)).use { udp ->
            val target = InetSocketAddress(InetAddress.getByName("239.255.255.250"), 1900)
            for (st in listOf("urn:schemas-upnp-org:device:InternetGatewayDevice:1", "urn:schemas-upnp-org:device:InternetGatewayDevice:2",
                "urn:schemas-upnp-org:service:WANIPConnection:1", "urn:schemas-upnp-org:service:WANPPPConnection:1", "upnp:rootdevice")) {
                val msg = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: $st\r\n\r\n"
                val b = msg.toByteArray(Charsets.US_ASCII)
                try { udp.send(DatagramPacket(b, b.size, target)) } catch (_: Exception) {}
            }
            val until = System.currentTimeMillis() + 3000
            val buf = ByteArray(2048)
            while (true) {
                val left = until - System.currentTimeMillis()
                if (left <= 0) break
                udp.soTimeout = left.toInt()
                val p = DatagramPacket(buf, buf.size)
                try { udp.receive(p) } catch (e: SocketTimeoutException) { break }
                val text = String(buf, 0, p.length, Charsets.US_ASCII)
                val loc = headerValue(text, "LOCATION") ?: continue
                if (loc in gateways || loc in others) continue
                val st = headerValue(text, "ST") ?: ""
                if (st.contains("InternetGatewayDevice") || st.contains("WANIPConnection") || st.contains("WANPPPConnection")) gateways.add(loc) else others.add(loc)
            }
        }
        // the router is usually x.x.x.1 on our network: its descriptions first among the rest
        val gw = (lan as? Inet4Address)?.address?.let { "${it[0].toInt() and 0xff}.${it[1].toInt() and 0xff}.${it[2].toInt() and 0xff}.1" } ?: ""
        val sorted = others.sortedBy { if (gw != "" && it.contains("//$gw:")) 0 else 1 }
        gateways.addAll(sorted)
        Log.write("UPnP devices: " + if (gateways.isEmpty()) "none" else gateways.joinToString(", "))
        return gateways
    }
}
