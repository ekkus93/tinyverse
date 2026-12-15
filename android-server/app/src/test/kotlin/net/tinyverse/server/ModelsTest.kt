package net.tinyverse.server

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Test

class ModelsTest {
    @Test
    fun parsesWorlds() {
        val w = parseWorlds("""[{"name":"a","dir":"/x/a","template":"town","has_password":false},{"name":"b","dir":"/x/b","template":null,"has_password":true}]""")
        assertEquals(listOf(WorldEntry("a", "town", false), WorldEntry("b", null, true)), w)
        assertEquals(emptyList<WorldEntry>(), parseWorlds("[]"))
    }

    @Test
    fun pickerLabelIsTheTitleElseTheName() {
        assertEquals("Flat", TemplateEntry("flat", "Flat", "d").pickerLabel())
        assertEquals("flat", TemplateEntry("flat", "", "d").pickerLabel())
        val t = parseTemplates("[{\"name\":\"flat\",\"title\":\"Flat\",\"description\":\"\"}]")
        assertEquals("Flat", t[0].pickerLabel())
    }

    @Test
    fun parsesTemplates() {
        val t = parseTemplates("""[{"name":"town","title":"Town","description":"A small town"},{"name":"empty","title":"Empty","description":""}]""")
        assertEquals(listOf("town", "empty"), t.map { it.name })
        assertEquals("A small town", t[0].description)
    }

    @Test
    fun parsesUsers() {
        val u = parseUsers(
            """[{"id":"u1","name":"Ann","role":"owner","banned":false,"ban_reason":null,"online":true},
                {"id":"u2","name":"Bob","role":"visitor","banned":true,"ban_reason":"rude","online":false}]""",
        )
        assertEquals(UserEntry("u1", "Ann", "owner", false, null, true), u[0])
        assertEquals(UserEntry("u2", "Bob", "visitor", true, "rude", false), u[1])
    }

    @Test
    fun parsesLogLines() {
        val b = parseLogLines("""{"lines":[{"seq":3,"line":"hello"},{"seq":4,"line":"world"}],"next":5}""")
        assertEquals(listOf("hello", "world"), b.lines)
        assertEquals(5L, b.next)
        assertEquals(LogBatch(emptyList(), 5), parseLogLines("""{"lines":[],"next":5}"""))
    }

    @Test
    fun logBufferKeepsTheNewestLines() {
        val buf = LogBuffer(3)
        buf.add(LogBatch(listOf("1", "2"), 2))
        buf.add(LogBatch(listOf("3", "4", "5"), 5))
        assertEquals("3\n4\n5", buf.text())
        assertEquals(3, buf.size)
        assertEquals(5L, buf.next)
    }

    @Test
    fun portValidation() {
        assertEquals(7878, PortSetting.parse("7878"))
        assertEquals(7878, PortSetting.parse(" 7878 "))
        assertEquals(1024, PortSetting.parse("1024"))
        assertEquals(65535, PortSetting.parse("65535"))
        assertNull(PortSetting.parse("1023"))
        assertNull(PortSetting.parse("65536"))
        assertNull(PortSetting.parse("0"))
        assertNull(PortSetting.parse(""))
        assertNull(PortSetting.parse("78a8"))
        assertNull(PortSetting.parse("-7878"))
        assertNull(PortSetting.parse("999999999999"))
        assertFalse(PortSetting.DEFAULT !in PortSetting.MIN..PortSetting.MAX)
        assertEquals(7878, PortSetting.parse("07878"))
    }
}
