package app.ctrldeck.panel

/**
 * Pure decisions behind the bridge, free of Android types so they run in JVM unit tests.
 */
object DeckLogic {
    const val DEFAULT_URL = "http://127.0.0.1:7700/"
    const val VIBRATE_MIN_MS = 1L
    const val VIBRATE_MAX_MS = 100L

    /** Mirrors WindowManager.LayoutParams.BRIGHTNESS_OVERRIDE_NONE: follow the system brightness. */
    const val BRIGHTNESS_SYSTEM = -1f

    /** Lowest override we apply; 0 turns some LCD panels fully dark, which looks like a crash. */
    const val BRIGHTNESS_MIN = 0.01f

    /** Haptic length in ms, clamped to 1..100. NaN or infinite input falls back to the minimum. */
    fun clampVibrateMs(ms: Double): Long {
        if (ms.isNaN()) return VIBRATE_MIN_MS
        return ms.coerceIn(VIBRATE_MIN_MS.toDouble(), VIBRATE_MAX_MS.toDouble()).toLong()
    }

    /**
     * Window brightness for a bridge level. Any negative value (the contract uses -1) or NaN means
     * "system default"; everything else is clamped to [BRIGHTNESS_MIN, 1].
     */
    fun brightnessFor(level: Double): Float {
        if (level.isNaN() || level < 0.0) return BRIGHTNESS_SYSTEM
        return level.coerceIn(BRIGHTNESS_MIN.toDouble(), 1.0).toFloat()
    }

    /** The UI asks for keep-screen-on; the wrapper only honours it while on a charger. */
    fun shouldKeepScreenOn(desired: Boolean, charging: Boolean): Boolean = desired && charging

    /**
     * Charging state from an ACTION_BATTERY_CHANGED intent: plugged into any source, or the battery
     * reports charging/full. [plugged] is EXTRA_PLUGGED (0 = on battery); [status] is EXTRA_STATUS.
     */
    fun isCharging(status: Int, plugged: Int): Boolean =
        plugged != 0 || status == BATTERY_STATUS_CHARGING || status == BATTERY_STATUS_FULL

    /** Battery percent 0..100 from EXTRA_LEVEL/EXTRA_SCALE, or -1 when unknown. */
    fun batteryPercent(level: Int, scale: Int): Int {
        if (level < 0 || scale <= 0) return -1
        return ((level * 100.0) / scale).let { Math.round(it).toInt() }.coerceIn(0, 100)
    }

    /**
     * Hub URL from user input: trimmed, http or https only, with a host. Returns null when invalid so
     * callers can keep the previous value. Blank input resets to [DEFAULT_URL].
     */
    fun normalizeUrl(input: String?): String? {
        val s = input?.trim().orEmpty()
        if (s.isEmpty()) return DEFAULT_URL
        val withScheme = if ("://" in s) s else "http://$s"
        val m = URL_RE.matchEntire(withScheme) ?: return null
        val scheme = m.groupValues[1].lowercase()
        if (scheme != "http" && scheme != "https") return null
        val rest = m.groupValues[2]
        val authority = rest.substringBefore('/').substringBefore('?').substringBefore('#')
        if (!AUTHORITY_RE.matches(authority)) return null
        return "$scheme://$rest"
    }

    /** The JSON returned by CtrlDeckNative.getInfo() (PROTOCOL.md section 8). */
    fun infoJson(appVersion: String, android: String, model: String, charging: Boolean, battery: Int): String =
        buildString {
            append("{\"appVersion\":").append(jsonString(appVersion))
            append(",\"android\":").append(jsonString(android))
            append(",\"model\":").append(jsonString(model))
            append(",\"charging\":").append(charging)
            append(",\"battery\":").append(battery)
            append('}')
        }

    /** The script that dispatches a `ctrldeck-native` CustomEvent with a pre-built JSON detail. */
    fun eventScript(detailJson: String): String =
        "window.dispatchEvent(new CustomEvent('ctrldeck-native',{detail:$detailJson}));"

    fun chargingDetail(charging: Boolean): String = "{\"type\":\"charging\",\"charging\":$charging}"

    const val RESUME_DETAIL = "{\"type\":\"resume\"}"

    fun jsonString(s: String): String = buildString(s.length + 2) {
        append('"')
        for (c in s) {
            when {
                c == '"' -> append("\\\"")
                c == '\\' -> append("\\\\")
                c == '\n' -> append("\\n")
                c == '\r' -> append("\\r")
                c == '\t' -> append("\\t")
                c < ' ' || c == ' ' || c == ' ' -> append("\\u%04x".format(c.code))
                else -> append(c)
            }
        }
        append('"')
    }

    // BatteryManager.BATTERY_STATUS_* values, copied so this file has no Android imports.
    private const val BATTERY_STATUS_CHARGING = 2
    private const val BATTERY_STATUS_FULL = 5

    private val URL_RE = Regex("^([A-Za-z][A-Za-z0-9+.-]*)://(\\S*)$")

    /** host or [ipv6], optional :port. */
    private val AUTHORITY_RE = Regex("^([A-Za-z0-9.-]+|\\[[0-9A-Fa-f:.]+])(:[0-9]{1,5})?$")
}
