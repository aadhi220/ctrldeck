package app.ctrldeck.panel

import android.webkit.JavascriptInterface

/**
 * `window.CtrlDeckNative` (PROTOCOL.md section 8). WebView calls these on its JavaBridge thread;
 * [Host] implementations marshal anything that touches the window or views to the UI thread.
 */
class CtrlDeckBridge(private val host: Host) {

    interface Host {
        fun vibrate(ms: Long)
        fun setBrightness(value: Float)
        fun setKeepScreenOnDesired(on: Boolean)
        fun info(): String
        fun openLauncherChooser()
    }

    @JavascriptInterface
    fun vibrate(ms: Double) = host.vibrate(DeckLogic.clampVibrateMs(ms))

    @JavascriptInterface
    fun setBrightness(level: Double) = host.setBrightness(DeckLogic.brightnessFor(level))

    @JavascriptInterface
    fun keepScreenOn(on: Boolean) = host.setKeepScreenOnDesired(on)

    @JavascriptInterface
    fun getInfo(): String = host.info()

    @JavascriptInterface
    fun openLauncherChooser() = host.openLauncherChooser()

    companion object {
        const val JS_NAME = "CtrlDeckNative"
    }
}
