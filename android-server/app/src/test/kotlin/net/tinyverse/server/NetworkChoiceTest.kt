package net.tinyverse.server

import net.tinyverse.server.ListenAddress.Kind.HOTSPOT
import net.tinyverse.server.ListenAddress.Kind.WIFI
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class NetworkChoiceTest {
    private fun i(name: String, vararg a: String, up: Boolean = true) = IfaceInfo(name, up, a.toList())
    private val lo = i("lo", "127.0.0.1", "::1")
    private val v6 = "2a00:1450:4001:81b::200e"

    @Test
    fun wifiKeptAndRmnetWithTenDroppedEvenWithPublicIpv6() {
        val r = NetworkChoice.choose(
            listOf(lo, i("wlan0", "192.168.1.20", "fe80::1"), i("rmnet1", "10.55.3.9", v6)),
            NetworkNames(wifi = setOf("wlan0"), cellular = setOf("rmnet1")),
        )
        assertEquals(listOf(ListenAddress("192.168.1.20", "wlan0", WIFI)), r)
    }

    @Test
    fun hotspotSwlan0KeptRmnetDataDropped() {
        val r = NetworkChoice.choose(
            listOf(lo, i("swlan0", "192.168.43.1", "fe80::2"), i("rmnet_data0", "10.1.2.3")),
            NetworkNames(cellular = setOf("rmnet_data0")),
        )
        assertEquals(listOf(ListenAddress("192.168.43.1", "swlan0", HOTSPOT)), r)
    }

    @Test
    fun hotspotAp0WithTenAddressAndMobileDataTenDropped() {
        // Both are 10.x; only the interface tells them apart.
        val ifaces = listOf(i("ap0", "10.0.0.1"), i("rmnet_data0", "10.0.0.2"))
        assertEquals(
            listOf(ListenAddress("10.0.0.1", "ap0", HOTSPOT)),
            NetworkChoice.choose(ifaces, NetworkNames(cellular = setOf("rmnet_data0"))),
        )
        // Even if ConnectivityManager reported nothing, the name pattern drops the mobile interface.
        assertEquals(listOf(ListenAddress("10.0.0.1", "ap0", HOTSPOT)), NetworkChoice.choose(ifaces, NetworkNames()))
    }

    @Test
    fun cellularInterfaceWithAnUnusualNameIsDroppedWhenConnectivityManagerSaysSo() {
        val r = NetworkChoice.choose(listOf(i("modem7", "10.9.9.9"), i("wlan0", "192.168.0.5")),
            NetworkNames(wifi = setOf("wlan0"), cellular = setOf("modem7")))
        assertEquals(listOf("192.168.0.5"), r.map { it.address })
    }

    @Test
    fun mobileNamePatternsAreDroppedWithoutHelp() {
        for (n in listOf("rmnet0", "rmnet_data2", "ccmni1", "pdp0", "wwan0", "v4-rmnet_data1")) {
            assertTrue(n, NetworkChoice.choose(listOf(i(n, "10.1.1.1")), NetworkNames()).isEmpty())
        }
    }

    @Test
    fun wifiAlsoReportedAsCellularIsDropped() {
        assertTrue(NetworkChoice.choose(listOf(i("wlan0", "192.168.1.2")), NetworkNames(wifi = setOf("wlan0"), cellular = setOf("wlan0"))).isEmpty())
    }

    @Test
    fun ipv6OnlyWifiGivesNothing() {
        val r = NetworkChoice.choose(listOf(lo, i("wlan0", "fe80::1", v6)), NetworkNames(wifi = setOf("wlan0")))
        assertTrue(r.isEmpty())
    }

    @Test
    fun sharedRangeIsKeptOnWifi() {
        val r = NetworkChoice.choose(
            listOf(lo, i("wlan0", "100.64.1.1", "100.127.255.254", "100.63.255.255", "100.128.0.0")),
            NetworkNames(wifi = setOf("wlan0")),
        )
        assertEquals(listOf("100.64.1.1", "100.127.255.254"), r.map { it.address })
    }

    @Test
    fun sharedRangeIsDroppedOnMobileDataHotspotAndVpn() {
        val a = "100.64.1.1"
        assertTrue(NetworkChoice.choose(listOf(i("rmnet0", a)), NetworkNames()).isEmpty())
        assertTrue(NetworkChoice.choose(listOf(i("eth9", a)), NetworkNames(wifi = setOf("eth9"), cellular = setOf("eth9"))).isEmpty())
        assertTrue(NetworkChoice.choose(listOf(i("swlan0", a)), NetworkNames(wifi = setOf("swlan0"))).isEmpty())
        assertTrue(NetworkChoice.choose(listOf(i("tun0", a)), NetworkNames(vpn = setOf("tun0"))).isEmpty())
        assertTrue(NetworkChoice.choose(listOf(i("unknown0", a)), NetworkNames()).isEmpty())
    }

    @Test
    fun linkLocalPublicAndLoopbackAreDropped() {
        val r = NetworkChoice.choose(
            listOf(lo, i("wlan0", "169.254.7.7", "8.8.8.8", "172.32.0.1", "172.15.0.1", "0.0.0.0", "192.169.0.1")),
            NetworkNames(wifi = setOf("wlan0")),
        )
        assertTrue(r.toString(), r.isEmpty())
    }

    @Test
    fun privateRangesBoundariesAreKept() {
        val r = NetworkChoice.choose(listOf(i("wlan0", "172.16.0.1", "172.31.255.1", "10.255.0.1", "192.168.255.1")), NetworkNames(wifi = setOf("wlan0")))
        assertEquals(listOf("10.255.0.1", "172.16.0.1", "172.31.255.1", "192.168.255.1"), r.map { it.address })
    }

    @Test
    fun vpnIsDroppedByTransportAndByName() {
        val ifaces = listOf(i("tun0", "10.8.0.2"), i("odd-vpn", "10.9.0.2"), i("wg0", "10.7.0.2"), i("wlan0", "192.168.1.9"))
        val r = NetworkChoice.choose(ifaces, NetworkNames(wifi = setOf("wlan0"), vpn = setOf("odd-vpn")))
        assertEquals(listOf("192.168.1.9"), r.map { it.address })
    }

    @Test
    fun interfaceThatIsDownIsDropped() {
        assertTrue(NetworkChoice.choose(listOf(i("swlan0", "192.168.43.1", up = false)), NetworkNames()).isEmpty())
    }

    @Test
    fun wifiAndHotspotTogetherWifiFirstAndOrderIsStable() {
        val a = listOf(i("swlan0", "192.168.43.1"), i("wlan0", "192.168.1.20", "10.0.0.5"), lo)
        val b = a.reversed()
        val names = NetworkNames(wifi = setOf("wlan0"))
        val r = NetworkChoice.choose(a, names)
        assertEquals(r, NetworkChoice.choose(b, names))
        assertEquals(listOf("10.0.0.5" to WIFI, "192.168.1.20" to WIFI, "192.168.43.1" to HOTSPOT), r.map { it.address to it.kind })
    }

    @Test
    fun duplicatesAreRemoved() {
        val r = NetworkChoice.choose(listOf(i("wlan0", "192.168.1.2", "192.168.1.2"), i("ap0", "192.168.1.2")), NetworkNames(wifi = setOf("wlan0")))
        assertEquals(1, r.size)
    }

    @Test
    fun emptyGivesNothingAndJsonIsAnArray() {
        assertTrue(NetworkChoice.choose(emptyList(), NetworkNames()).isEmpty())
        assertEquals("[]", NetworkChoice.toJson(emptyList()))
        assertEquals("[\"192.168.1.2\",\"10.0.0.1\"]",
            NetworkChoice.toJson(listOf(ListenAddress("192.168.1.2", "w", WIFI), ListenAddress("10.0.0.1", "a", HOTSPOT))))
        assertEquals("none (loopback only)", NetworkChoice.describe(emptyList()))
    }

    @Test
    fun changeDetectorAppliesOnlyOnChangeAndRetriesAfterFailure() {
        val d = ChangeDetector<String>()
        val a = listOf("192.168.1.2")
        assertTrue(d.changed(a))
        // setListeners failed: not recorded, so it is tried again.
        assertTrue(d.changed(a))
        d.applied(a)
        assertFalse(d.changed(listOf("192.168.1.2")))
        assertTrue(d.changed(emptyList()))
        d.reset()
        assertTrue(d.changed(a))
    }

    @Test
    fun debouncerRunsOnceAfterTheLastSignal() {
        var now = 0L
        val pending = mutableListOf<Triple<Long, () -> Unit, BooleanArray>>()
        var runs = 0
        val d = Debouncer(1000, { delay, task ->
            val cancelled = BooleanArray(1)
            pending.add(Triple(now + delay, task, cancelled))
            val cancel: () -> Unit = { cancelled[0] = true }
            cancel
        }) { runs++ }
        fun advance(to: Long) {
            now = to
            pending.filter { it.first <= now && !it.third[0] }.forEach { it.second(); it.third[0] = true }
        }
        d.signal(); now = 400; d.signal(); now = 800; d.signal()
        advance(1500); assertEquals(0, runs)
        advance(1800); assertEquals(1, runs)
        d.signal(); d.stop(); advance(5000); assertEquals(1, runs)
    }

    @Test
    fun hotspotInterfacesAreLabelledHotspotEvenWhenReportedAsWifi() {
        for (name in listOf("swlan0", "ap0", "wlan1")) {
            for (nets in listOf(NetworkNames(), NetworkNames(wifi = setOf(name)))) {
                val r = NetworkChoice.choose(listOf(lo, i(name, "10.120.0.123")), nets)
                assertEquals(name, 1, r.size)
                assertEquals(name, HOTSPOT, r[0].kind)
                assertEquals(name, "Hotspot", NetworkChoice.label(r[0].kind))
            }
        }
    }

    @Test
    fun wifiAndHotspotTogetherEachGetTheirLabel() {
        val r = NetworkChoice.choose(
            listOf(lo, i("wlan0", "192.168.1.20"), i("swlan0", "10.120.0.123")),
            NetworkNames(wifi = setOf("wlan0", "swlan0")),
        )
        assertEquals(mapOf("192.168.1.20" to "Wi-Fi", "10.120.0.123" to "Hotspot"), r.associate { it.address to NetworkChoice.label(it.kind) })
    }

    @Test
    fun labelsByKind() {
        assertEquals("Wi-Fi", NetworkChoice.label(WIFI))
        assertEquals("Hotspot", NetworkChoice.label(HOTSPOT))
        assertEquals("On this phone", NetworkChoice.label(ListenAddress.Kind.LOOPBACK))
    }
}
