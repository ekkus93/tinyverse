package net.tinyverse.server

/** An interface as `java.net.NetworkInterface` shows it. `addresses` are the textual IPs (IPv4 and IPv6 mixed). */
data class IfaceInfo(val name: String, val up: Boolean, val addresses: List<String>)

/** What `ConnectivityManager` says: the interface names of its Wi-Fi, cellular and VPN networks. */
data class NetworkNames(
    val wifi: Set<String> = emptySet(),
    val cellular: Set<String> = emptySet(),
    val vpn: Set<String> = emptySet(),
)

/** One address to listen on, the interface it came from and what that is. */
data class ListenAddress(val address: String, val iface: String, val kind: Kind) {
    enum class Kind(val label: String) { WIFI("Wi-Fi"), HOTSPOT("Hotspot"), LOOPBACK("On this phone") }
}

/**
 * The network rule (spec section 4), as plain Kotlin so the JVM can test it: listen on private IPv4 addresses
 * of Wi-Fi and hotspot interfaces, never on mobile data, never on IPv6, never on "all addresses".
 *
 * - Wi-Fi: an up interface of a network with Wi-Fi transport that is not also cellular.
 * - Hotspot (and other tethering: USB, Bluetooth, Wi-Fi Direct): any other up interface with a private IPv4
 *   address that is not loopback, not an interface of a cellular network, and not named like mobile data.
 *   The name test is a second guard in case ConnectivityManager misses a network.
 * - A VPN interface (reported with VPN transport, or named `tun*`, `ppp*`, `wg*`, `ipsec*`, `tap*`) is never
 *   used: its address is the far end's idea of this phone, and a listener there would be reachable by the
 *   VPN's peers, who are not on the user's own LAN.
 * - Private means 10/8, 172.16/12, 192.168/16: so not link-local (169.254) and not public. The shared range
 *   100.64/10 is also served on Wi-Fi, because some Wi-Fi networks hand it out, and on nothing else.
 */
object NetworkChoice {
    private val MOBILE_PREFIXES = listOf("rmnet", "v4-rmnet", "ccmni", "pdp", "wwan", "rev_rmnet", "r_rmnet")
    /**
     * Interfaces that are a hotspot or tethering whatever ConnectivityManager says about their transport: Samsung's
     * `swlan0`, `ap0`/`softap0`, a second Wi-Fi interface `wlan1`.. (`wlan0` is the station), Wi-Fi Direct, USB, Bluetooth.
     */
    private val HOTSPOT_PREFIXES = listOf("swlan", "softap", "ap", "p2p", "rndis", "ncm", "usb", "bt-pan", "wlan1", "wlan2", "wlan3")
    private val VPN_PREFIXES = listOf("tun", "ppp", "wg", "ipsec", "tap")

    fun choose(ifaces: List<IfaceInfo>, nets: NetworkNames): List<ListenAddress> {
        val out = LinkedHashSet<ListenAddress>()
        val seen = HashSet<String>()
        val sorted = ifaces.sortedBy { it.name }
        for (kind in listOf(ListenAddress.Kind.WIFI, ListenAddress.Kind.HOTSPOT)) {
            for (i in sorted) {
                if (!i.up || !allowed(i.name, nets)) continue
                val isWifi = i.name in nets.wifi && !isHotspotName(i.name)
                if ((kind == ListenAddress.Kind.WIFI) != isWifi) continue
                val v4 = i.addresses.mapNotNull { parseV4(it) }.filter { isPrivate(it) || (kind == ListenAddress.Kind.WIFI && isShared(it)) }
                    .sortedWith(compareBy({ it[0] }, { it[1] }, { it[2] }, { it[3] }))
                for (a in v4) {
                    val text = a.joinToString(".")
                    if (seen.add(text)) out.add(ListenAddress(text, i.name, kind))
                }
            }
        }
        return out.toList()
    }

    /** True for an interface name that is a hotspot or tethering, even if the system reports it with Wi-Fi transport. */
    internal fun isHotspotName(name: String): Boolean {
        val n = name.lowercase()
        return HOTSPOT_PREFIXES.any { n.startsWith(it) }
    }

    /** The label of an address by its kind: "Wi-Fi", "Hotspot" or "On this phone". */
    fun label(kind: ListenAddress.Kind): String = kind.label

    private fun allowed(name: String, nets: NetworkNames): Boolean {
        val n = name.lowercase()
        if (n == "lo" || n.startsWith("lo:")) return false
        if (name in nets.cellular || name in nets.vpn) return false
        if (MOBILE_PREFIXES.any { n.startsWith(it) } || VPN_PREFIXES.any { n.startsWith(it) }) return false
        return true
    }

    /** Four octets of a dotted-quad IPv4 literal (a `%scope` suffix is ignored), or null for anything else. */
    internal fun parseV4(s: String): List<Int>? {
        val parts = s.substringBefore('%').split('.')
        if (parts.size != 4) return null
        val v = parts.map { p -> if (p.isEmpty() || p.length > 3 || !p.all { it in '0'..'9' }) return null else p.toInt() }
        return if (v.all { it in 0..255 }) v else null
    }

    internal fun isPrivate(a: List<Int>): Boolean =
        a[0] == 10 || (a[0] == 172 && a[1] in 16..31) || (a[0] == 192 && a[1] == 168)

    /** 100.64/10 (RFC 6598), which carriers and some Wi-Fi networks use. */
    internal fun isShared(a: List<Int>): Boolean = a[0] == 100 && a[1] in 64..127

    /** The addresses to pass to `setListeners`, as its JSON array. */
    fun toJson(list: List<ListenAddress>): String = list.joinToString(",", "[", "]") { "\"${it.address}\"" }

    /** A log line naming the interfaces, so a phone's hotspot interface and range can be read off. */
    fun describe(list: List<ListenAddress>): String =
        if (list.isEmpty()) "none (loopback only)" else list.joinToString(", ") { "${it.address} on ${it.iface} (${it.kind.label})" }
}

/** Remembers the last set that was applied; says whether a new one is different. Not advanced on failure. */
class ChangeDetector<T> {
    private var applied: List<T>? = null
    fun changed(now: List<T>): Boolean = applied != now
    fun applied(now: List<T>) { applied = now }
    fun reset() { applied = null }
}

/**
 * Runs `task` once, `delayMs` after the last `signal()`. The scheduler is injected so a test needs no threads:
 * it takes a delay and a task and returns a function that cancels it.
 */
class Debouncer(
    private val delayMs: Long,
    private val schedule: (Long, () -> Unit) -> (() -> Unit),
    private val task: () -> Unit,
) {
    private var cancel: (() -> Unit)? = null
    @Synchronized fun signal() {
        cancel?.invoke()
        cancel = schedule(delayMs) { task() }
    }
    @Synchronized fun stop() { cancel?.invoke(); cancel = null }
}
