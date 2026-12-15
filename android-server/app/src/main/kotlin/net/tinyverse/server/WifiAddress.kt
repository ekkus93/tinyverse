package net.tinyverse.server

import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import java.net.Inet4Address
import java.net.InetAddress

/** A network as `ConnectivityManager` describes it, reduced to what the choice needs. */
data class NetInfo(val wifi: Boolean, val cellular: Boolean, val addresses: List<InetAddress>)

/**
 * AS3's simple rule: the first private IPv4 address of a network with Wi-Fi transport that is not also mobile
 * data. Never a mobile-data address, never IPv6. (AS4 adds the hotspot interface and following changes.)
 */
object WifiAddress {
    fun pick(networks: List<NetInfo>): String? {
        for (n in networks) {
            if (!n.wifi || n.cellular) continue
            val a = n.addresses.firstOrNull { it is Inet4Address && it.isSiteLocalAddress }
            if (a != null) return a.hostAddress
        }
        return null
    }

    @Suppress("DEPRECATION")
    fun current(cm: ConnectivityManager): String? {
        val nets = cm.allNetworks.mapNotNull { net ->
            val caps = cm.getNetworkCapabilities(net) ?: return@mapNotNull null
            val props = cm.getLinkProperties(net) ?: return@mapNotNull null
            NetInfo(
                wifi = caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI),
                cellular = caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR),
                addresses = props.linkAddresses.map { it.address },
            )
        }
        return pick(nets)
    }
}
