package net.tinyverse.server

import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import java.net.Inet4Address
import java.net.NetworkInterface

/** Gathers the inputs of [NetworkChoice] from the system. Cheap, but blocking-ish: call it off the main thread. */
object NetworkScan {
    fun interfaces(): List<IfaceInfo> = try {
        NetworkInterface.getNetworkInterfaces()?.toList().orEmpty().mapNotNull { ni ->
            try {
                IfaceInfo(
                    ni.name,
                    ni.isUp,
                    ni.inetAddresses.toList().map { if (it is Inet4Address) it.hostAddress.orEmpty() else "v6" },
                )
            } catch (_: Throwable) {
                null
            }
        }
    } catch (_: Throwable) {
        emptyList()
    }

    @Suppress("DEPRECATION")
    fun names(cm: ConnectivityManager): NetworkNames {
        val wifi = HashSet<String>()
        val cell = HashSet<String>()
        val vpn = HashSet<String>()
        for (net in cm.allNetworks) {
            val caps = cm.getNetworkCapabilities(net) ?: continue
            val name = cm.getLinkProperties(net)?.interfaceName ?: continue
            if (caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) wifi.add(name)
            if (caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)) cell.add(name)
            if (caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) vpn.add(name)
        }
        return NetworkNames(wifi, cell, vpn)
    }

    fun choose(cm: ConnectivityManager): List<ListenAddress> = NetworkChoice.choose(interfaces(), names(cm))
}
