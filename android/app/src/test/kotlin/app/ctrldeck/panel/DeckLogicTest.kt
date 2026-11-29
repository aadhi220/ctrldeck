package app.ctrldeck.panel

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class DeckLogicTest {

    @Test
    fun vibrateIsClampedTo1To100() {
        assertEquals(1L, DeckLogic.clampVibrateMs(0.0))
        assertEquals(1L, DeckLogic.clampVibrateMs(-50.0))
        assertEquals(15L, DeckLogic.clampVibrateMs(15.0))
        assertEquals(12L, DeckLogic.clampVibrateMs(12.9))
        assertEquals(100L, DeckLogic.clampVibrateMs(5000.0))
        assertEquals(100L, DeckLogic.clampVibrateMs(Double.POSITIVE_INFINITY))
        assertEquals(1L, DeckLogic.clampVibrateMs(Double.NaN))
    }

    @Test
    fun brightnessMinusOneAndNegativesMeanSystemDefault() {
        assertEquals(-1f, DeckLogic.brightnessFor(-1.0), 0f)
        assertEquals(-1f, DeckLogic.brightnessFor(-0.5), 0f)
        assertEquals(-1f, DeckLogic.brightnessFor(Double.NaN), 0f)
    }

    @Test
    fun brightnessIsClampedToRange() {
        assertEquals(DeckLogic.BRIGHTNESS_MIN, DeckLogic.brightnessFor(0.0), 0f)
        assertEquals(0.5f, DeckLogic.brightnessFor(0.5), 1e-6f)
        assertEquals(1f, DeckLogic.brightnessFor(1.0), 0f)
        assertEquals(1f, DeckLogic.brightnessFor(7.0), 0f)
        assertEquals(1f, DeckLogic.brightnessFor(Double.POSITIVE_INFINITY), 0f)
    }

    @Test
    fun keepScreenOnDecisionTable() {
        assertTrue(DeckLogic.shouldKeepScreenOn(desired = true, charging = true))
        assertFalse(DeckLogic.shouldKeepScreenOn(desired = true, charging = false))
        assertFalse(DeckLogic.shouldKeepScreenOn(desired = false, charging = true))
        assertFalse(DeckLogic.shouldKeepScreenOn(desired = false, charging = false))
    }

    @Test
    fun chargingFromBatteryExtras() {
        assertTrue(DeckLogic.isCharging(status = 2, plugged = 0)) // charging
        assertTrue(DeckLogic.isCharging(status = 5, plugged = 0)) // full
        assertTrue(DeckLogic.isCharging(status = 4, plugged = 1)) // not charging but on AC (charge limit)
        assertFalse(DeckLogic.isCharging(status = 3, plugged = 0)) // discharging
        assertFalse(DeckLogic.isCharging(status = -1, plugged = 0))
    }

    @Test
    fun batteryPercent() {
        assertEquals(30, DeckLogic.batteryPercent(30, 100))
        assertEquals(50, DeckLogic.batteryPercent(128, 256))
        assertEquals(100, DeckLogic.batteryPercent(300, 100))
        assertEquals(-1, DeckLogic.batteryPercent(-1, 100))
        assertEquals(-1, DeckLogic.batteryPercent(50, 0))
    }

    @Test
    fun infoJsonMatchesContract() {
        val json = DeckLogic.infoJson("0.1.0", "16", "Phone 1", charging = true, battery = 87)
        assertEquals(
            "{\"appVersion\":\"0.1.0\",\"android\":\"16\",\"model\":\"Phone 1\",\"charging\":true,\"battery\":87}",
            json,
        )
    }

    @Test
    fun infoJsonEscapesStrings() {
        val json = DeckLogic.infoJson("1\"2", "a\\b", "x\ny\u0001", charging = false, battery = -1)
        assertEquals(
            "{\"appVersion\":\"1\\\"2\",\"android\":\"a\\\\b\",\"model\":\"x\\ny\\u0001\",\"charging\":false,\"battery\":-1}",
            json,
        )
    }

    @Test
    fun eventScripts() {
        assertEquals(
            "window.dispatchEvent(new CustomEvent('ctrldeck-native',{detail:{\"type\":\"charging\",\"charging\":false}}));",
            DeckLogic.eventScript(DeckLogic.chargingDetail(false)),
        )
        assertEquals(
            "window.dispatchEvent(new CustomEvent('ctrldeck-native',{detail:{\"type\":\"resume\"}}));",
            DeckLogic.eventScript(DeckLogic.RESUME_DETAIL),
        )
    }

    @Test
    fun urlNormalization() {
        assertEquals(DeckLogic.DEFAULT_URL, DeckLogic.normalizeUrl(null))
        assertEquals(DeckLogic.DEFAULT_URL, DeckLogic.normalizeUrl("   "))
        assertEquals("http://127.0.0.1:7700/", DeckLogic.normalizeUrl(" http://127.0.0.1:7700/ "))
        assertEquals("http://localhost:7701/?debug=1", DeckLogic.normalizeUrl("localhost:7701/?debug=1"))
        assertEquals("https://deck.example/", DeckLogic.normalizeUrl("HTTPS://deck.example/"))
        assertNull(DeckLogic.normalizeUrl("javascript:alert(1)"))
        assertNull(DeckLogic.normalizeUrl("file:///sdcard/x.html"))
        assertNull(DeckLogic.normalizeUrl("http://"))
        assertNull(DeckLogic.normalizeUrl("http://a b"))
    }
}
