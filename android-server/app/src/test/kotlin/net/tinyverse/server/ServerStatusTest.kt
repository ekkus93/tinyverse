package net.tinyverse.server

import java.net.InetAddress
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class ServerStatusTest {
    @Test
    fun parsesARunningStatus() {
        val s = ServerStatus.parse(
            """{"running":true,"world":"My world","port":7878,"users_online":2,"fingerprint":"AB:CD","sha256":"abcd",
               "addresses":[{"kind":"loopback","url":"ws://127.0.0.1:7878/ws"},
               {"kind":"network","url":"wss://192.168.1.5:7878/ws#sha256=abcd"}]}""",
        )
        assertEquals(true, s.running)
        assertEquals("My world", s.world)
        assertEquals(7878, s.port)
        assertEquals(2, s.usersOnline)
        assertEquals(listOf("loopback", "network"), s.addresses.map { it.kind })
    }

    @Test
    fun parsesAStoppedStatus() {
        val s = ServerStatus.parse(
            """{"running":false,"world":null,"port":null,"users_online":0,"fingerprint":null,"sha256":null,"addresses":[]}""",
        )
        assertEquals(false, s.running)
        assertNull(s.world)
        assertNull(s.port)
        assertEquals(emptyList<ShareAddress>(), s.addresses)
    }

    @Test
    fun parsesWorldNames() {
        assertEquals(
            listOf("a", "b"),
            parseWorldNames("""[{"name":"a","dir":"/x/a","template":"town","has_password":false},{"name":"b","dir":"/x/b","template":null,"has_password":true}]"""),
        )
    }

    private fun ip(s: String): InetAddress = InetAddress.getByName(s)

    @Test
    fun picksTheWifiPrivateIpv4() {
        val picked = WifiAddress.pick(
            listOf(
                NetInfo(wifi = false, cellular = true, addresses = listOf(ip("10.20.30.40"), ip("2001:db8::1"))),
                NetInfo(wifi = true, cellular = false, addresses = listOf(ip("fe80::1"), ip("192.168.1.5"))),
            ),
        )
        assertEquals("192.168.1.5", picked)
    }

    @Test
    fun neverPicksMobileDataEvenWithAPrivateAddress() {
        assertNull(WifiAddress.pick(listOf(NetInfo(false, true, listOf(ip("10.20.30.40"))))))
        assertNull(WifiAddress.pick(listOf(NetInfo(true, true, listOf(ip("10.20.30.40"))))))
    }

    @Test
    fun ignoresPublicAndIpv6WifiAddresses() {
        assertNull(WifiAddress.pick(listOf(NetInfo(true, false, listOf(ip("8.8.8.8"), ip("2001:db8::1"))))))
        assertNull(WifiAddress.pick(emptyList()))
    }
}
