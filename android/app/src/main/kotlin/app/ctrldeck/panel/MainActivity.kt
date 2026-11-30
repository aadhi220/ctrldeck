package app.ctrldeck.panel

import android.annotation.SuppressLint
import android.app.Activity
import android.app.ActivityManager
import android.app.AlertDialog
import android.content.ActivityNotFoundException
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.SharedPreferences
import android.graphics.Color
import android.net.Uri
import android.os.BatteryManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.VibrationEffect
import android.os.Vibrator
import android.os.VibratorManager
import android.provider.Settings
import android.text.InputType
import android.util.Log
import android.util.TypedValue
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.ViewGroup
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.Button
import android.widget.CheckBox
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import android.window.OnBackInvokedDispatcher
import kotlin.math.abs

/**
 * The deck: a full-screen, immersive WebView on the local hub, with a native waiting screen while
 * the hub is unreachable and a native settings dialog behind a 3 s long-press in the top-left corner.
 */
class MainActivity : Activity(), CtrlDeckBridge.Host {

    private val ui = Handler(Looper.getMainLooper())
    private lateinit var prefs: SharedPreferences
    private lateinit var root: FrameLayout
    private lateinit var waitingView: View
    private lateinit var waitingUrlText: TextView
    private var webView: WebView? = null
    private var settingsDialog: AlertDialog? = null

    /** True until this launch has offered to pin (see onWindowFocusChanged). */
    private var pinOnFocus = true

    private var hubUrl = DeckLogic.DEFAULT_URL

    // Page state, UI thread only.
    private var pageLoaded = false
    private var loading = false
    private var loadFailed = false

    // Read from the JavaBridge thread by getInfo(), written on the UI thread.
    @Volatile private var charging = false
    @Volatile private var batteryPercent = -1
    private var chargingKnown = false

    /** What the UI asked for via keepScreenOn(); applied only while charging. */
    @Volatile private var keepScreenOnDesired = true

    // Corner long-press.
    private var cornerArmed = false
    private var cornerDownX = 0f
    private var cornerDownY = 0f
    private var cornerSizePx = 0f
    private var touchSlop = 0

    private val retryLoad = Runnable { loadDeck() }
    private val loadTimeout = Runnable {
        if (loading && !pageLoaded) {
            Log.w(TAG, "load timed out")
            webView?.stopLoading()
            onLoadFailed()
        }
    }
    private val cornerLongPress = Runnable {
        cornerArmed = false
        showSettings()
    }

    private val vibrator: Vibrator? by lazy {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            getSystemService(VibratorManager::class.java)?.defaultVibrator
        } else {
            getSystemService(Vibrator::class.java)
        }
    }

    private val batteryReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            when (intent.action) {
                Intent.ACTION_BATTERY_CHANGED -> updateFromBatteryIntent(intent)
                Intent.ACTION_POWER_CONNECTED -> setCharging(true)
                Intent.ACTION_POWER_DISCONNECTED -> setCharging(false)
            }
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        prefs = getSharedPreferences(PREFS, MODE_PRIVATE)
        hubUrl = prefs.getString(PREF_URL, null)?.let(DeckLogic::normalizeUrl) ?: DeckLogic.DEFAULT_URL
        takeUrlExtra(intent)
        pinOnFocus = !intent.getBooleanExtra(EXTRA_SYSTEM_PIN, false)

        if (BuildConfig.DEBUG) WebView.setWebContentsDebuggingEnabled(true)

        cornerSizePx = dp(CORNER_DP).toFloat()
        touchSlop = ViewConfiguration.get(this).scaledTouchSlop

        root = FrameLayout(this).apply { setBackgroundColor(Color.BLACK) }
        // Keep the deck out of the display cutout: the bars are hidden, but the notch is not.
        root.setOnApplyWindowInsetsListener { v, insets ->
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                val c = insets.getInsets(WindowInsets.Type.displayCutout())
                v.setPadding(c.left, c.top, c.right, c.bottom)
            } else {
                val c = insets.displayCutout
                v.setPadding(c?.safeInsetLeft ?: 0, c?.safeInsetTop ?: 0, c?.safeInsetRight ?: 0, c?.safeInsetBottom ?: 0)
            }
            insets
        }
        val web = createWebView()
        webView = web
        root.addView(web, matchParent())
        waitingView = createWaitingView()
        root.addView(waitingView, matchParent())
        setContentView(root)

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            // Back does nothing: the deck is the home screen.
            onBackInvokedDispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT) {}
        }

        registerBatteryReceiver()
        applyImmersive()
        loadDeck()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        if (takeUrlExtra(intent)) loadDeck()
        // opened again (launcher icon, or the boot script): offer to pin once more,
        // unless the caller pins the task itself
        pinOnFocus = !intent.getBooleanExtra(EXTRA_SYSTEM_PIN, false)
    }

    override fun onResume() {
        super.onResume()
        webView?.onResume()
        applyImmersive()
        applyKeepScreenOn()
        if (pageLoaded) {
            dispatchNativeEvent(DeckLogic.RESUME_DETAIL)
        } else if (!loading) {
            loadDeck()
        }
    }

    override fun onPause() {
        webView?.onPause()
        super.onPause()
    }

    override fun onDestroy() {
        ui.removeCallbacksAndMessages(null)
        try {
            unregisterReceiver(batteryReceiver)
        } catch (_: IllegalArgumentException) {
        }
        settingsDialog?.dismiss()
        webView?.let {
            root.removeView(it)
            it.destroy()
        }
        webView = null
        super.onDestroy()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) {
            applyImmersive()
            // pin once per launch, when the window has focus (startLockTask needs a focused,
            // resumed activity). Android asks the user to confirm an app's own pin request, so
            // an unattended launcher (the phone's boot script) pins the task itself instead
            // and passes system_pin=true. Unpinning by hand is not undone on the next focus.
            if (pinOnFocus && settingsDialog == null) {
                pinOnFocus = false
                ui.post { pinIfWanted() }
            }
        }
    }

    @Deprecated("Back is handled by OnBackInvokedCallback on API 33+; below that it is ignored here.")
    @SuppressLint("MissingSuperCall", "GestureBackNavigation")
    override fun onBackPressed() {
        // Back does nothing: stay on the deck.
    }

    // ---- Touch: 3 s long-press in the top-left corner opens native settings ----

    override fun dispatchTouchEvent(ev: MotionEvent): Boolean {
        when (ev.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                if (ev.x <= cornerSizePx && ev.y <= cornerSizePx) {
                    cornerArmed = true
                    cornerDownX = ev.x
                    cornerDownY = ev.y
                    ui.postDelayed(cornerLongPress, CORNER_HOLD_MS)
                }
            }
            MotionEvent.ACTION_MOVE -> {
                if (cornerArmed && (abs(ev.x - cornerDownX) > touchSlop || abs(ev.y - cornerDownY) > touchSlop)) {
                    cancelCorner()
                }
            }
            MotionEvent.ACTION_POINTER_DOWN, MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> cancelCorner()
        }
        // Never consume: the deck below gets every touch as normal.
        return super.dispatchTouchEvent(ev)
    }

    private fun cancelCorner() {
        if (cornerArmed) {
            cornerArmed = false
            ui.removeCallbacks(cornerLongPress)
        }
    }

    // ---- WebView ----

    @SuppressLint("SetJavaScriptEnabled")
    private fun createWebView(): WebView = WebView(this).apply {
        setBackgroundColor(Color.BLACK)
        overScrollMode = View.OVER_SCROLL_NEVER
        isVerticalScrollBarEnabled = false
        isHorizontalScrollBarEnabled = false
        isHapticFeedbackEnabled = false
        // No long-press: no text selection, no context menu.
        isLongClickable = false
        setOnLongClickListener { true }
        settings.apply {
            javaScriptEnabled = true
            domStorageEnabled = true
            setSupportZoom(false)
            builtInZoomControls = false
            displayZoomControls = false
            textZoom = 100
            allowFileAccess = false
            allowContentAccess = false
            setGeolocationEnabled(false)
            safeBrowsingEnabled = false // local hub only
        }
        addJavascriptInterface(CtrlDeckBridge(this@MainActivity), CtrlDeckBridge.JS_NAME)
        webViewClient = DeckClient()
    }

    private inner class DeckClient : WebViewClient() {
        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
            // Stay on the hub; the bridge must never be exposed to another origin.
            val target = request.url
            val base = Uri.parse(hubUrl)
            val sameOrigin = target.scheme == base.scheme && target.host == base.host && target.port == base.port
            if (!sameOrigin) Log.w(TAG, "blocked navigation to $target")
            return !sameOrigin
        }

        override fun onPageFinished(view: WebView, url: String?) {
            if (view !== webView || loadFailed) return
            loading = false
            ui.removeCallbacks(loadTimeout)
            if (!pageLoaded) Log.i(TAG, "deck loaded: $url")
            pageLoaded = true
            waitingView.visibility = View.GONE
        }

        override fun onReceivedError(view: WebView, request: WebResourceRequest, error: WebResourceError) {
            if (view !== webView || !request.isForMainFrame) return
            Log.w(TAG, "load error ${error.errorCode}: ${error.description}")
            onLoadFailed()
        }

        override fun onReceivedHttpError(view: WebView, request: WebResourceRequest, errorResponse: WebResourceResponse) {
            if (view !== webView || !request.isForMainFrame) return
            Log.w(TAG, "HTTP ${errorResponse.statusCode} for main frame")
            onLoadFailed()
        }

        override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
            Log.e(TAG, "renderer gone (crashed=${detail.didCrash()}), recreating WebView")
            if (view === webView) {
                recreateWebView()
            } else {
                (view.parent as? ViewGroup)?.removeView(view)
                view.destroy()
            }
            return true
        }
    }

    private fun loadDeck() {
        val web = webView ?: return
        ui.removeCallbacks(retryLoad)
        ui.removeCallbacks(loadTimeout)
        loadFailed = false
        pageLoaded = false
        loading = true
        waitingUrlText.text = hubUrl
        web.loadUrl(hubUrl)
        ui.postDelayed(loadTimeout, LOAD_TIMEOUT_MS)
    }

    private fun onLoadFailed() {
        loadFailed = true
        pageLoaded = false
        loading = false
        waitingView.visibility = View.VISIBLE
        ui.removeCallbacks(loadTimeout)
        ui.removeCallbacks(retryLoad)
        ui.postDelayed(retryLoad, RETRY_MS)
    }

    private fun recreateWebView() {
        webView?.let {
            root.removeView(it)
            it.destroy()
        }
        val web = createWebView()
        webView = web
        root.addView(web, 0, matchParent())
        waitingView.visibility = View.VISIBLE
        loadDeck()
    }

    private fun dispatchNativeEvent(detailJson: String) {
        if (!pageLoaded) return
        webView?.evaluateJavascript(DeckLogic.eventScript(detailJson), null)
    }

    // ---- Battery / keep-screen-on ----

    private fun registerBatteryReceiver() {
        val filter = IntentFilter().apply {
            addAction(Intent.ACTION_BATTERY_CHANGED)
            addAction(Intent.ACTION_POWER_CONNECTED)
            addAction(Intent.ACTION_POWER_DISCONNECTED)
        }
        val sticky = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            registerReceiver(batteryReceiver, filter, Context.RECEIVER_NOT_EXPORTED)
        } else {
            registerReceiver(batteryReceiver, filter)
        }
        sticky?.let(::updateFromBatteryIntent)
    }

    private fun updateFromBatteryIntent(intent: Intent) {
        batteryPercent = DeckLogic.batteryPercent(
            intent.getIntExtra(BatteryManager.EXTRA_LEVEL, -1),
            intent.getIntExtra(BatteryManager.EXTRA_SCALE, -1),
        )
        setCharging(
            DeckLogic.isCharging(
                intent.getIntExtra(BatteryManager.EXTRA_STATUS, -1),
                intent.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0),
            ),
        )
    }

    private fun setCharging(now: Boolean) {
        val changed = chargingKnown && now != charging
        charging = now
        chargingKnown = true
        applyKeepScreenOn()
        if (changed) dispatchNativeEvent(DeckLogic.chargingDetail(now))
    }

    private fun applyKeepScreenOn() {
        if (DeckLogic.shouldKeepScreenOn(keepScreenOnDesired, charging)) {
            window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        } else {
            window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        }
    }

    // ---- CtrlDeckBridge.Host (called on the JavaBridge thread) ----

    override fun vibrate(ms: Long) {
        val v = vibrator ?: return
        if (!v.hasVibrator()) return
        val amplitude = if (v.hasAmplitudeControl()) 255 else VibrationEffect.DEFAULT_AMPLITUDE
        v.vibrate(VibrationEffect.createOneShot(ms, amplitude))
    }

    override fun setBrightness(value: Float) {
        ui.post {
            val lp = window.attributes
            lp.screenBrightness = value
            window.attributes = lp
        }
    }

    override fun setKeepScreenOnDesired(on: Boolean) {
        keepScreenOnDesired = on
        ui.post { applyKeepScreenOn() }
    }

    override fun info(): String = DeckLogic.infoJson(
        appVersion = BuildConfig.VERSION_NAME,
        android = Build.VERSION.RELEASE ?: "",
        model = Build.MODEL ?: "",
        charging = charging,
        battery = batteryPercent,
    )

    /** Bridge name kept from the home-app days: now it means "leave the deck". */
    override fun openLauncherChooser() {
        ui.post { leaveDeck() }
    }

    // ---- Screen pinning ----

    private val pinned: Boolean
        get() = (getSystemService(ACTIVITY_SERVICE) as ActivityManager).lockTaskModeState !=
            ActivityManager.LOCK_TASK_MODE_NONE

    /** Pins the deck (screen pinning) so stray touches and notifications can't leave it. */
    private fun pinIfWanted() {
        if (!prefs.getBoolean(PREF_PIN, true) || pinned || !hasWindowFocus()) return
        try {
            startLockTask()
            Log.i(TAG, "deck pinned")
        } catch (e: IllegalStateException) {
            Log.w(TAG, "screen pinning refused", e)
        } catch (e: SecurityException) {
            Log.w(TAG, "screen pinning not allowed", e)
        }
    }

    /** Unpins and shows the phone's own home screen. Reopening CtrlDeck pins it again. */
    private fun leaveDeck() {
        if (pinned) {
            try {
                stopLockTask()
            } catch (e: IllegalStateException) {
                Log.w(TAG, "could not unpin", e)
            }
        }
        try {
            startActivity(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        } catch (e: ActivityNotFoundException) {
            Log.e(TAG, "no home app", e)
        }
    }

    // ---- Native settings ----

    private fun showSettings() {
        if (settingsDialog?.isShowing == true) return
        val pad = dp(20)
        val input = EditText(this).apply {
            setText(hubUrl)
            hint = DeckLogic.DEFAULT_URL
            isSingleLine = true
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI
        }
        val content = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(pad, dp(8), pad, 0)
            addView(TextView(context).apply { setText(R.string.hub_url) })
            addView(input)
        }
        val dialog = AlertDialog.Builder(this)
            .setTitle(R.string.settings_title)
            .setView(ScrollView(this).apply { addView(content) })
            .setNegativeButton(R.string.close, null)
            .create()

        fun button(label: Int, onClick: () -> Unit) = Button(this).apply {
            setText(label)
            setOnClickListener { onClick() }
            content.addView(this)
        }
        button(R.string.reload) {
            val url = DeckLogic.normalizeUrl(input.text?.toString())
            if (url == null) {
                Toast.makeText(this, R.string.invalid_url, Toast.LENGTH_SHORT).show()
            } else {
                saveUrl(url)
                dialog.dismiss()
                loadDeck()
            }
        }
        content.addView(
            CheckBox(this).apply {
                setText(R.string.pin_deck)
                isChecked = prefs.getBoolean(PREF_PIN, true)
                setOnCheckedChangeListener { _, on -> prefs.edit().putBoolean(PREF_PIN, on).apply() }
            },
        )
        button(R.string.leave_deck) {
            dialog.dismiss()
            leaveDeck()
        }
        button(R.string.exit_to_settings) {
            dialog.dismiss()
            try {
                startActivity(Intent(Settings.ACTION_SETTINGS))
            } catch (e: ActivityNotFoundException) {
                Log.e(TAG, "no settings app", e)
            }
        }
        content.addView(
            TextView(this).apply {
                text = "CtrlDeck ${BuildConfig.VERSION_NAME} · Android ${Build.VERSION.RELEASE} · ${Build.MODEL}"
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f)
                setPadding(0, dp(8), 0, dp(8))
            },
        )
        dialog.setOnDismissListener {
            settingsDialog = null
            applyImmersive()
        }
        settingsDialog = dialog
        dialog.show()
    }

    // ---- Helpers ----

    /** Applies an `url` intent extra (e.g. `am start ... --es url http://...`). True if it changed. */
    private fun takeUrlExtra(intent: Intent?): Boolean {
        val raw = intent?.getStringExtra(EXTRA_URL) ?: return false
        val url = DeckLogic.normalizeUrl(raw)
        if (url == null) {
            Log.w(TAG, "ignoring invalid url extra: $raw")
            return false
        }
        val changed = url != hubUrl
        saveUrl(url)
        return changed
    }

    private fun saveUrl(url: String) {
        hubUrl = url
        prefs.edit().putString(PREF_URL, url).apply()
    }

    private fun applyImmersive() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            // Edge-to-edge is enforced from API 35; below that, opt in explicitly.
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.VANILLA_ICE_CREAM) {
                @Suppress("DEPRECATION")
                window.setDecorFitsSystemWindows(false)
            }
            window.insetsController?.let {
                it.hide(WindowInsets.Type.statusBars() or WindowInsets.Type.navigationBars())
                it.systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
        } else {
            @Suppress("DEPRECATION")
            window.decorView.systemUiVisibility = (
                View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY or
                    View.SYSTEM_UI_FLAG_FULLSCREEN or
                    View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or
                    View.SYSTEM_UI_FLAG_LAYOUT_STABLE or
                    View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION or
                    View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                )
        }
    }

    private fun createWaitingView(): View = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        gravity = Gravity.CENTER
        setBackgroundColor(Color.BLACK)
        // Swallow touches so they never reach the error page underneath.
        isClickable = true
        addView(ProgressBar(context).apply { isIndeterminate = true })
        addView(
            TextView(context).apply {
                setText(R.string.waiting_for_hub)
                setTextColor(getColor(R.color.waiting_text))
                setTextSize(TypedValue.COMPLEX_UNIT_SP, 20f)
                gravity = Gravity.CENTER
                setPadding(0, dp(16), 0, dp(4))
            },
        )
        waitingUrlText = TextView(context).apply {
            setTextColor(getColor(R.color.waiting_text))
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
            alpha = 0.6f
            gravity = Gravity.CENTER
        }
        addView(waitingUrlText)
    }

    private fun matchParent() = FrameLayout.LayoutParams(
        ViewGroup.LayoutParams.MATCH_PARENT,
        ViewGroup.LayoutParams.MATCH_PARENT,
    )

    private fun dp(v: Int): Int = (v * resources.displayMetrics.density).toInt()

    companion object {
        private const val TAG = "CtrlDeck"
        private const val PREFS = "ctrldeck"
        private const val PREF_URL = "hub_url"
        private const val PREF_PIN = "pin_deck"
        private const val EXTRA_URL = "url"
        /** Set by a root launcher that pins the task itself (`am task lock`), so no prompt is shown. */
        private const val EXTRA_SYSTEM_PIN = "system_pin"
        private const val CORNER_DP = 48
        private const val CORNER_HOLD_MS = 3000L
        private const val RETRY_MS = 2000L
        private const val LOAD_TIMEOUT_MS = 15000L
    }
}
