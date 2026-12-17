package app.caption

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.pm.ActivityInfo
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.Typeface
import android.os.Bundle
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.view.inputmethod.EditorInfo
import android.widget.Button
import android.widget.CheckBox
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.HorizontalScrollView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import com.google.mlkit.nl.translate.TranslateLanguage
import java.io.File

private const val MATCH = ViewGroup.LayoutParams.MATCH_PARENT
private const val WRAP = ViewGroup.LayoutParams.WRAP_CONTENT
private const val LIMIT = 100
private const val RECORD_AUDIO_REQUEST = 1001
// 참가자가 Tailscale을 거쳐 호스트에 붙을 때, 이 기기 127.0.0.1의 어느 포트로 중계할지.
// HostServer 자신의 포트(8765)와 겹치지 않게 다른 번호를 씁니다.
private const val TAILSCALE_LOCAL_PORT = 18765
private val GRAY = Color.rgb(160, 160, 165)

private val SAMPLES = listOf(
    "右边有敌人", "等一下，我马上过去", "快来帮我",
    "잠깐만, 바로 갈게", "오른쪽 조심해", "撤退！撤退！", "打得不错", "nice shot",
)

/** "읽고 싶은 언어"로 고를 수 있는 세 언어 (ML Kit의 언어 코드). */
private val READ_LANGUAGES = listOf(
    TranslateLanguage.KOREAN to "한국어",
    TranslateLanguage.CHINESE to "중국어",
    TranslateLanguage.ENGLISH to "영어",
)
private const val DEFAULT_READ_LANGUAGE = TranslateLanguage.CHINESE // 예전 "한국어→중국어 전담" 역할을 기본값으로 유지

class MainActivity : Activity() {
    private val captions = mutableListOf<Caption>()
    private val glossary by lazy { Glossary.load(applicationContext) }
    private val translator by lazy { DeviceTranslator(glossary) }
    private lateinit var client: CaptionClient
    private lateinit var paraphraser: Paraphraser
    private lateinit var aiStatusView: TextView
    private val settings by lazy { getSharedPreferences("settings", Context.MODE_PRIVATE) }

    // 호스트 모드: 서브컴 없이 이 기기가 서버가 되어, 접속한 참가자가 각자 보낸 말을
    // 받아 번역해 모두에게 뿌립니다(이 기기 자신의 마이크 사용은 선택).
    private val hostServer by lazy {
        HostServer(
            onSpeech = { text, speaker -> add(text, speaker) },
            onStatusChanged = { if (::list.isInitialized) render() },
        )
    }
    // 내 프로필(참가자 또는 자기 마이크를 쓰는 호스트)로서 말할 때 쓰는 받아쓰기.
    private val speech by lazy { SpeechRecognizer(applicationContext) }
    private lateinit var hostStatusView: TextView
    private var recordAudioPermissionDenied = false

    private var modelStatus = ""
    private var isFocusMode = false
    private var isHistoryOpen = false

    // 기본 화면
    private lateinit var mainScreen: LinearLayout
    private lateinit var modelStatusView: TextView
    private lateinit var serverStatusView: TextView
    private lateinit var list: LinearLayout
    private lateinit var listScroll: ScrollView
    private lateinit var samples: View
    private lateinit var readLanguageButton: Button

    // 자막 보기 화면
    private lateinit var focusScreen: FrameLayout
    private lateinit var currentCaption: LinearLayout
    private lateinit var historyButton: Button
    private lateinit var historyPanel: LinearLayout
    private lateinit var historyList: LinearLayout
    private lateinit var historyScroll: ScrollView
    private lateinit var controls: LinearLayout
    private lateinit var focusStatus: TextView
    private lateinit var originalButton: Button

    private var fontSize: Float
        get() = settings.getFloat("focusFontSize", 56f)
        set(value) = settings.edit().putFloat("focusFontSize", value).apply()
    private var showsOriginal: Boolean
        get() = settings.getBoolean("focusShowsOriginal", false)
        set(value) = settings.edit().putBoolean("focusShowsOriginal", value).apply()

    /** 직접 입력하거나 예시를 누를 때 번역해 줄 언어 (ko/zh/en). 서브컴이 맡기는 한↔중 작업에는 안 씁니다. */
    private var readLanguage: String
        get() = settings.getString("readLanguage", DEFAULT_READ_LANGUAGE) ?: DEFAULT_READ_LANGUAGE
        set(value) = settings.edit().putString("readLanguage", value).apply()

    // ---- 호스트 모드 / 내 프로필 설정 ----

    private var isHostModeEnabled: Boolean
        get() = settings.getBoolean("hostModeEnabled", false)
        set(value) = settings.edit().putBoolean("hostModeEnabled", value).apply()
    private var hostPassword: String
        get() = settings.getString("hostPassword", "") ?: ""
        set(value) = settings.edit().putString("hostPassword", value).apply()
    /** 호스트 자신도 참가자처럼 마이크로 말해서 번역에 넣을지 여부. */
    private var hostUsesMic: Boolean
        get() = settings.getBoolean("hostUsesMic", false)
        set(value) = settings.edit().putBoolean("hostUsesMic", value).apply()
    /** 자막에 표시할 닉네임. 호스트 모드와 참가자 모드가 함께 씁니다. */
    private var myNickname: String
        get() = settings.getString("myNickname", "") ?: ""
        set(value) = settings.edit().putString("myNickname", value).apply()
    /** 내가 말하는 언어: "ko" 또는 "zh" (참가자 발화는 아직 영어를 지원하지 않습니다). */
    private var mySpokenLanguage: String
        get() = settings.getString("mySpokenLanguage", "ko") ?: "ko"
        set(value) = settings.edit().putString("mySpokenLanguage", value).apply()
    /** 참가자 모드(호스트 모드가 꺼져 있을 때), 내 마이크로 말한 문장을 호스트로 보낼지 여부. */
    private var sendMyMic: Boolean
        get() = settings.getBoolean("sendMyMic", false)
        set(value) = settings.edit().putBoolean("sendMyMic", value).apply()
    /** 호스트가 발급한 Tailscale reusable auth key. 참가 코드를 만들 때 이걸로 묶습니다. */
    private var tailscaleAuthKey: String
        get() = settings.getString("tailscaleAuthKey", "") ?: ""
        set(value) = settings.edit().putString("tailscaleAuthKey", value).apply()
    /** 호스트 쪽: 같은 와이파이가 아닌 친구도 Tailscale을 거쳐 참가할 수 있게 열지 여부. */
    private var tailscaleRemoteEnabled: Boolean
        get() = settings.getBoolean("tailscaleRemoteEnabled", false)
        set(value) = settings.edit().putBoolean("tailscaleRemoteEnabled", value).apply()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // 앱을 보고 있는 동안 화면이 꺼지지 않게 합니다.
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        TailscaleManager.init(applicationContext)

        Caption.prefersBasic = settings.getBoolean("preferBasic", false)
        client = CaptionClient(
            onCaption = ::receive,
            onHostTranslation = ::receiveHostTranslation,
            onStatus = { if (::list.isInitialized) render() },
        )
        paraphraser = Paraphraser(
            applicationContext,
            glossary,
            onStatus = { if (!isDestroyed) render() },
            onResult = { caption ->
                if (!isDestroyed) {
                    forwardOrBroadcast(caption)
                    render()
                }
            },
        )
        val root = FrameLayout(this).apply { setBackgroundColor(Color.BLACK) }
        mainScreen = buildMainScreen()
        focusScreen = buildFocusScreen().apply { visibility = View.GONE }
        root.addView(mainScreen, FrameLayout.LayoutParams(MATCH, MATCH))
        root.addView(focusScreen, FrameLayout.LayoutParams(MATCH, MATCH))
        setContentView(root)

        prepareModels()
        connectSaved()
        resumeAi()
        if (isHostModeEnabled && hostPassword.isNotEmpty()) hostServer.start(password = hostPassword)
        if (tailscaleRemoteEnabled && tailscaleAuthKey.isNotEmpty()) startTailscaleHost()
        updateSpeechHandler()
        render()
    }

    override fun onStart() {
        super.onStart()
        paraphraser.setActive(true)
        syncSpeech()
    }

    override fun onStop() {
        paraphraser.setActive(false)
        // 화면 밖에서는 마이크를 계속 쓰지 않습니다(배터리/정책). 서버(호스트 모드)는 켜둔 채 둡니다.
        speech.stop()
        super.onStop()
    }

    override fun onLowMemory() {
        super.onLowMemory()
        if (settings.getBoolean("aiEnabled", false)) {
            settings.edit().putBoolean("aiEnabled", false).apply()
            paraphraser.stop("메모리가 부족해 AI 의역을 껐습니다")
        }
    }

    override fun onDestroy() {
        client.disconnect()
        hostServer.stop()
        speech.stop()
        paraphraser.shutdown()
        translator.close()
        if (TailscaleManager.isRunning) {
            TailscaleManager.stopForwarding()
            TailscaleManager.stop()
        }
        super.onDestroy()
    }

    override fun onRequestPermissionsResult(
        requestCode: Int,
        permissions: Array<out String>,
        grantResults: IntArray,
    ) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == RECORD_AUDIO_REQUEST) {
            recordAudioPermissionDenied = grantResults.isEmpty() ||
                grantResults[0] != PackageManager.PERMISSION_GRANTED
            syncSpeech()
        }
    }

    // ---- AI 의역 ----

    private val aiModel: AiModel
        get() = AiModel.values().firstOrNull { it.name == settings.getString("aiModel", null) }
            ?: AiModel.QWEN35

    /** 켜 둔 상태였다면 다시 불러옵니다. 불러오다 종료된 적이 있으면 반복되지 않게 끕니다. */
    private fun resumeAi() {
        val interrupted = paraphraser.consumeInterruptedLoad()
        if (!settings.getBoolean("aiEnabled", false)) return
        if (interrupted) {
            settings.edit().putBoolean("aiEnabled", false).apply()
            paraphraser.stop("모델을 불러오다 앱이 종료되어 AI 의역을 껐습니다")
        } else {
            paraphraser.start(aiModel)
        }
    }

    private fun showAiDialog() {
        // AI가 뜻을 바꾸는 경우를 대비해, 어느 번역을 크게 볼지 고릅니다.
        val preferBasic = CheckBox(this).apply {
            text = "기본 번역을 크게 보기 (AI 의역은 작게)"
            isChecked = Caption.prefersBasic
            setPadding(dp(8), dp(8), dp(8), dp(8))
            setOnCheckedChangeListener { _, checked ->
                Caption.prefersBasic = checked
                settings.edit().putBoolean("preferBasic", checked).apply()
                render()
            }
        }
        val builder = AlertDialog.Builder(this)
            .setNegativeButton("닫기", null)
            .setView(preferBasic)
        if (settings.getBoolean("aiEnabled", false)) {
            builder.setTitle("AI 의역")
                .setMessage("${paraphraser.status}\n\n모델을 바꾸려면 먼저 끄세요.")
                .setPositiveButton("끄기") { _, _ ->
                    settings.edit().putBoolean("aiEnabled", false).apply()
                    paraphraser.stop()
                }
                .setNeutralButton("다시 불러오기") { _, _ -> paraphraser.start(aiModel) }
        } else {
            var selected = aiModel.ordinal
            // 목록과 설명을 함께 보여줄 수 없어, 안내는 제목에 짧게 적습니다.
            builder.setTitle("AI 모델 (Wi-Fi 권장, 받는 동안 앱을 열어 두세요)")
                .setSingleChoiceItems(
                    AiModel.values().map { it.title }.toTypedArray(),
                    selected,
                ) { _, which -> selected = which }
                .setPositiveButton("내려받고 켜기") { _, _ ->
                    val model = AiModel.values()[selected]
                    settings.edit()
                        .putString("aiModel", model.name)
                        .putBoolean("aiEnabled", true)
                        .apply()
                    paraphraser.start(model)
                }
        }
        builder.show()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) applySystemBars()
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        when {
            isHistoryOpen -> setHistory(false)
            isFocusMode -> setFocusMode(false)
            else -> {
                @Suppress("DEPRECATION")
                super.onBackPressed()
            }
        }
    }

    // ---- 자막 처리 ----

    /** 서버에서 온 문장. 방금 만든 번역문이 이름 없이 되돌아온 것이면 무시합니다. */
    private fun receive(text: String, speaker: String?, requestId: String?) {
        val trimmed = text.trim()
        val echoed = speaker.isNullOrBlank() &&
            captions.takeLast(10).any { it.translated?.trim() == trimmed || it.refined == trimmed }
        if (!echoed) add(trimmed, speaker, requestId)
    }

    /**
     * 호스트 모드 기기(iOS/안드로이드)가 이미 번역해 모두에게 뿌린 문장입니다. 서브컴의
     * "caption"과 달리 다시 번역하지 않고 받은 그대로 보여줍니다.
     */
    private fun receiveHostTranslation(original: String, translated: String, speaker: String?, direction: String?) {
        val caption = Caption(original, speaker)
        caption.translated = translated
        captions.add(caption)
        while (captions.size > LIMIT) captions.removeAt(0)
        render()
    }

    private fun add(text: String, speaker: String? = null, requestId: String? = null) {
        val trimmed = text.trim()
        if (trimmed.isEmpty()) return
        val caption = Caption(trimmed, speaker, requestId, readLanguage)
        captions.add(caption)
        while (captions.size > LIMIT) captions.removeAt(0)
        render()
        translate(caption)
    }

    private fun translate(caption: Caption) {
        translator.translate(caption) { done ->
            if (isDestroyed) return@translate
            forwardOrBroadcast(done)
            render()
            // AI 의역은 한중만 지원합니다. 기본 번역이 끝난 뒤(실패해도) 시작합니다.
            val isKoZh = done.direction == Direction.ZH_KO || done.direction == Direction.KO_ZH
            if (done.refined == null && isKoZh) paraphraser.enqueue(done)
        }
    }

    /**
     * 번역이 끝난 문장을 내보냅니다. 호스트 모드가 켜져 실행 중이면 접속한 참가자 전원에게
     * 직접 뿌리고(HostServer), 아니면 기존처럼 서브컴으로 보냅니다(본 PC 전달은 기본 화면에서만).
     */
    private fun forwardOrBroadcast(caption: Caption) {
        val text = caption.best ?: return
        if (isHostModeEnabled && hostServer.isRunning) {
            hostServer.broadcast(caption.original, text, caption.speaker, caption.direction.code)
        } else {
            client.send(caption, forward = !isFocusMode)
        }
    }

    private fun prepareModels() {
        translator.prepare { status ->
            modelStatus = status
            if (!isDestroyed) render()
        }
    }

    private fun connectSaved() {
        val address = settings.getString("serverAddress", "").orEmpty()
        val password = settings.getString("serverPassword", "").orEmpty()
        if (address.isNotEmpty() && password.isNotEmpty()) client.connect(address, password)
    }

    // ---- 내 마이크 (호스트 자신 또는 참가자) ----

    /** 내가 받아쓴 문장이 끝날 때마다 호출될 동작을 지금의 프로필 값으로 다시 묶습니다. */
    private fun updateSpeechHandler() {
        speech.onUtterance = { text ->
            if (isHostModeEnabled) {
                add(text, myNickname.ifBlank { null })
            } else {
                client.sendSpeech(text, myNickname, mySpokenLanguage)
            }
        }
    }

    /**
     * 지금 내 마이크를 켜야 하는지(호스트는 "내 마이크도 사용"일 때만, 참가자는 연결 중이고
     * "내 마이크 보내기"일 때만) 판단해 받아쓰기를 시작·중지합니다. 권한이 없으면 먼저 요청합니다.
     */
    private fun syncSpeech() {
        val shouldListen = if (isHostModeEnabled) {
            hostServer.isRunning && hostUsesMic
        } else {
            client.isConnected && sendMyMic
        }
        if (!shouldListen) {
            speech.stop()
            recordAudioPermissionDenied = false
            return
        }
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            if (!recordAudioPermissionDenied) {
                // 응답이 오기 전까지 render()가 다시 불려도 다이얼로그를 또 띄우지 않습니다.
                recordAudioPermissionDenied = true
                requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), RECORD_AUDIO_REQUEST)
            }
            return
        }
        if (speech.state != SpeechState.LISTENING) {
            speech.start(if (mySpokenLanguage == "zh") "zh-CN" else "ko-KR")
        }
    }

    // ---- 화면 만들기 ----

    private fun dp(value: Int) = (value * resources.displayMetrics.density).toInt()

    private fun label(text: String, size: Float, color: Int = Color.WHITE, bold: Boolean = false) =
        TextView(this).apply {
            this.text = text
            textSize = size
            setTextColor(color)
            if (bold) typeface = Typeface.DEFAULT_BOLD
        }

    private fun button(text: String, action: () -> Unit) = Button(this).apply {
        this.text = text
        isAllCaps = false
        setOnClickListener { action() }
    }

    private fun column() = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }

    private fun row() = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL
        gravity = Gravity.CENTER_VERTICAL
    }

    private fun buildMainScreen(): LinearLayout {
        val screen = column().apply { setPadding(dp(16), dp(8), dp(16), dp(8)) }

        val header = row()
        val titles = column()
        titles.addView(label("한국어 · 중국어 · 영어", 20f, bold = true))
        modelStatusView = label("", 13f, GRAY)
        serverStatusView = label("", 13f, GRAY)
        hostStatusView = label("", 13f, GRAY)
        aiStatusView = label("", 13f, GRAY)
        titles.addView(modelStatusView)
        titles.addView(serverStatusView)
        titles.addView(hostStatusView)
        titles.addView(aiStatusView)
        header.addView(titles, LinearLayout.LayoutParams(0, WRAP, 1f))
        header.addView(button("연결") { showConnectionDialog() })
        header.addView(button("호스트") { showHostModeDialog() })
        readLanguageButton = button("") { showReadLanguageDialog() }
        header.addView(readLanguageButton)
        header.addView(button("AI") { showAiDialog() })
        header.addView(button("다시 시도") {
            prepareModels()
            captions.filter { it.translated == null }.forEach { translate(it) }
        })
        header.addView(button("지우기") {
            captions.clear()
            render()
        })
        screen.addView(header)
        screen.addView(button("자막 보기 모드") { setFocusMode(true) }, MATCH, WRAP)

        list = column()
        listScroll = ScrollView(this).apply { addView(list) }
        screen.addView(listScroll, LinearLayout.LayoutParams(MATCH, 0, 1f))

        val sampleRow = row()
        SAMPLES.forEach { sample -> sampleRow.addView(button(sample) { add(sample) }) }
        samples = HorizontalScrollView(this).apply { addView(sampleRow) }
        screen.addView(samples)

        val input = EditText(this).apply {
            hint = "한국어·중국어·영어 입력"
            setTextColor(Color.WHITE)
            setHintTextColor(GRAY)
            inputType = InputType.TYPE_CLASS_TEXT
            imeOptions = EditorInfo.IME_ACTION_SEND
        }
        val submit = {
            add(input.text.toString())
            input.text.clear()
        }
        input.setOnEditorActionListener { _, action, _ ->
            if (action == EditorInfo.IME_ACTION_SEND) {
                submit()
                true
            } else {
                false
            }
        }
        val inputRow = row()
        inputRow.addView(input, LinearLayout.LayoutParams(0, WRAP, 1f))
        inputRow.addView(button("번역") { submit() })
        screen.addView(inputRow)
        return screen
    }

    private fun buildFocusScreen(): FrameLayout {
        val screen = FrameLayout(this).apply {
            setBackgroundColor(Color.BLACK)
            setOnClickListener {
                controls.visibility =
                    if (controls.visibility == View.VISIBLE) View.GONE else View.VISIBLE
            }
        }

        currentCaption = column().apply {
            gravity = Gravity.CENTER
            setPadding(dp(32), dp(48), dp(32), dp(64))
        }
        screen.addView(currentCaption, FrameLayout.LayoutParams(MATCH, MATCH))

        // 내역은 평소에 숨어 있고, 열면 화면 전체를 덮습니다.
        historyButton = button("▲ 내역") { setHistory(true) }.apply { alpha = 0.6f }
        screen.addView(
            historyButton,
            FrameLayout.LayoutParams(WRAP, WRAP, Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL),
        )

        focusStatus = label("", 13f, Color.rgb(255, 159, 10))
        screen.addView(
            focusStatus,
            FrameLayout.LayoutParams(WRAP, WRAP, Gravity.TOP or Gravity.CENTER_HORIZONTAL),
        )

        controls = row().apply {
            setBackgroundColor(Color.argb(220, 0, 0, 0))
            setPadding(dp(12), dp(8), dp(12), dp(8))
            visibility = View.GONE
        }
        controls.addView(button("닫기") { setFocusMode(false) })
        controls.addView(View(this), LinearLayout.LayoutParams(0, 1, 1f))
        controls.addView(button("글자 −") {
            fontSize = (fontSize - 8f).coerceAtLeast(24f)
            render()
        })
        controls.addView(button("글자 +") {
            fontSize = (fontSize + 8f).coerceAtMost(128f)
            render()
        })
        originalButton = button("원문 보기") {
            showsOriginal = !showsOriginal
            render()
        }
        controls.addView(originalButton)
        screen.addView(controls, FrameLayout.LayoutParams(MATCH, WRAP, Gravity.TOP))

        historyPanel = column().apply {
            setBackgroundColor(Color.rgb(30, 30, 32))
            isClickable = true // 내역을 눌러도 뒤의 메뉴가 열리지 않게 합니다.
            visibility = View.GONE
        }
        historyPanel.addView(button("▼ 내역 닫기") { setHistory(false) }, MATCH, WRAP)
        historyList = column().apply { setPadding(dp(24), dp(8), dp(24), dp(24)) }
        historyScroll = ScrollView(this).apply { addView(historyList) }
        historyPanel.addView(historyScroll, LinearLayout.LayoutParams(MATCH, 0, 1f))
        screen.addView(historyPanel, FrameLayout.LayoutParams(MATCH, MATCH))
        return screen
    }

    /** 직접 입력하거나 예시를 누를 때 번역해 줄 언어를 고릅니다(서브컴이 맡기는 한↔중 작업은 그대로). */
    private fun showReadLanguageDialog() {
        var selected = READ_LANGUAGES.indexOfFirst { it.first == readLanguage }.coerceAtLeast(0)
        AlertDialog.Builder(this)
            .setTitle("읽고 싶은 언어")
            .setSingleChoiceItems(READ_LANGUAGES.map { it.second }.toTypedArray(), selected) { _, which ->
                selected = which
            }
            .setPositiveButton("확인") { _, _ ->
                readLanguage = READ_LANGUAGES[selected].first
                render()
            }
            .setNegativeButton("취소", null)
            .show()
    }

    private fun showConnectionDialog() {
        val address = EditText(this).apply {
            hint = "서브컴/호스트 IP 주소 (예: 192.168.0.10)"
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI
            setText(settings.getString("serverAddress", ""))
        }
        val password = EditText(this).apply {
            hint = "앱 비밀번호"
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
            setText(settings.getString("serverPassword", ""))
        }
        val nickname = EditText(this).apply {
            hint = "닉네임 (자막에 표시)"
            inputType = InputType.TYPE_CLASS_TEXT
            setText(myNickname)
        }
        val languageButton = button("") {}
        var spokenLanguage = mySpokenLanguage
        fun renderLanguageButton() {
            languageButton.text = "내가 말하는 언어: " + if (spokenLanguage == "zh") "중국어" else "한국어"
        }
        languageButton.setOnClickListener {
            spokenLanguage = if (spokenLanguage == "zh") "ko" else "zh"
            renderLanguageButton()
        }
        renderLanguageButton()
        val sendMic = CheckBox(this).apply {
            text = "내 마이크 보내기"
            isChecked = sendMyMic
        }
        lateinit var dialog: AlertDialog
        val joinByCode = button("다른 와이파이의 호스트: 참가 코드로 연결") {
            dialog.dismiss()
            showJoinByCodeDialog()
        }
        val form = column().apply {
            setPadding(dp(24), dp(8), dp(24), 0)
            addView(address)
            addView(password)
            addView(label("호스트 모드인 기기에 접속했을 때, 내 마이크로 말한 문장이 이 닉네임으로 " +
                "번역되어 모두에게 보입니다. 영어는 아직 지원하지 않습니다.", 12f, GRAY))
            addView(nickname)
            addView(languageButton)
            addView(sendMic)
            addView(joinByCode)
        }
        dialog = AlertDialog.Builder(this)
            .setTitle("서브컴 / 호스트 연결")
            .setView(form)
            .setPositiveButton("연결") { _, _ ->
                settings.edit()
                    .putString("serverAddress", address.text.toString().trim())
                    .putString("serverPassword", password.text.toString())
                    .apply()
                myNickname = nickname.text.toString().trim()
                mySpokenLanguage = spokenLanguage
                sendMyMic = sendMic.isChecked
                updateSpeechHandler()
                connectSaved()
                render()
            }
            .setNegativeButton("연결 끊기") { _, _ -> client.disconnect(); render() }
            .setNeutralButton("취소", null)
            .create()
        dialog.show()
    }

    /** 같은 와이파이가 아닌 호스트에, 호스트가 공유해 준 참가 코드만으로 붙습니다
     *  (Tailscale 계정 가입 없이 - 코드 안의 reusable auth key로 호스트의 테일넷에 합류). */
    private fun showJoinByCodeDialog() {
        val codeField = EditText(this).apply {
            hint = "참가 코드 붙여넣기"
            inputType = InputType.TYPE_CLASS_TEXT
            maxLines = 4
        }
        AlertDialog.Builder(this)
            .setTitle("참가 코드로 연결")
            .setMessage("호스트가 보내준 참가 코드를 붙여넣으세요. 연결에는 몇 초 걸릴 수 있습니다.")
            .setView(codeField)
            .setPositiveButton("연결") { _, _ ->
                val payload = ParticipantCode.decode(codeField.text.toString())
                if (payload == null) {
                    Toast.makeText(this, "코드가 올바르지 않습니다", Toast.LENGTH_SHORT).show()
                } else {
                    joinViaTailscale(payload)
                }
            }
            .setNegativeButton("취소", null)
            .show()
    }

    /** Tailscale(tsnet) 쪽 조인 + 포워딩은 네트워크 I/O라 메인 스레드를 막지 않게 별도
     *  스레드에서 하고, 결과만 메인 스레드로 돌려 UI/설정을 건드립니다. */
    private fun joinViaTailscale(payload: ParticipantCode.Payload) {
        Toast.makeText(this, "원격 호스트를 찾는 중…", Toast.LENGTH_SHORT).show()
        val stateDir = File(filesDir, "tsnetbridge").apply { mkdirs() }.absolutePath
        Thread {
            var error = TailscaleManager.start(payload.authKey, "", stateDir)
            var peerIP: String? = null
            if (error == null) {
                var attempts = 0
                // 막 조인한 참가자에게 호스트가 바로 안 보일 수 있어 몇 번 재시도합니다.
                while (peerIP == null && attempts < 5) {
                    peerIP = TailscaleManager.findPeerIP(payload.hostname)
                    if (peerIP == null) Thread.sleep(2000)
                    attempts++
                }
                if (peerIP == null) {
                    error = "호스트(${payload.hostname})를 테일넷에서 찾지 못했습니다. " +
                        "호스트가 Tailscale을 켜고 실행 중인지 확인해 주세요."
                }
            }
            if (error == null) {
                error = TailscaleManager.forwardOutbound(TAILSCALE_LOCAL_PORT, peerIP!!, 8765)
            }
            runOnUiThread {
                if (isDestroyed) return@runOnUiThread
                if (error != null) {
                    Toast.makeText(this, "연결 실패: $error", Toast.LENGTH_LONG).show()
                } else {
                    settings.edit()
                        .putString("serverAddress", "127.0.0.1:$TAILSCALE_LOCAL_PORT")
                        .putString("serverPassword", payload.password)
                        .apply()
                    connectSaved()
                    render()
                    Toast.makeText(this, "연결되었습니다", Toast.LENGTH_SHORT).show()
                }
            }
        }.start()
    }

    /** 호스트 모드 화면. 이 기기를 서버로 써서, 같은 와이파이의 다른 기기(참가자)가 각자
     *  접속해 말한 내용을 받아 번역하고 모두에게 뿌립니다. 자기 마이크도 쓰려면 "내 마이크도
     *  사용"을 켭니다(닉네임·언어는 연결 화면의 내 프로필을 씁니다). */
    private fun showHostModeDialog() {
        val wifiAddress = HostServer.localWiFiAddress()
        val password = EditText(this).apply {
            hint = "앱 비밀번호"
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
            setText(hostPassword)
        }
        val enabled = CheckBox(this).apply {
            text = "호스트 모드 켜기"
            isChecked = isHostModeEnabled
        }
        val usesMic = CheckBox(this).apply {
            text = "내 마이크도 사용"
            isChecked = hostUsesMic
        }
        val authKey = EditText(this).apply {
            hint = "Tailscale auth key (tskey-auth-...)"
            setText(tailscaleAuthKey)
        }
        val remoteEnabled = CheckBox(this).apply {
            text = "같은 와이파이가 아닌 친구도 참가 코드로 접속 허용 (Tailscale)"
            isChecked = tailscaleRemoteEnabled
        }
        val status = when {
            !hostServer.isRunning -> "꺼짐"
            wifiAddress != null -> "실행 중 (주소: $wifiAddress:8765, 참가자 ${hostServer.connectedCount}명)"
            else -> "실행 중이지만 와이파이에 연결되어 있지 않습니다"
        }
        val tailscaleStatus = if (TailscaleManager.isRunning) "원격 참가: 켜짐" else "원격 참가: 꺼짐"
        val form = column().apply {
            setPadding(dp(24), dp(8), dp(24), 0)
            addView(label(status, 14f, GRAY))
            addView(password)
            addView(enabled)
            addView(usesMic)
            addView(label("서브컴 없이 이 기기를 서버로 씁니다. 참가자는 \"연결\"에서 이 기기의 " +
                "IP 주소와 위 비밀번호를 입력하면 각자 마이크로 말할 수 있습니다.", 12f, GRAY))
            addView(label(tailscaleStatus, 14f, GRAY))
            addView(authKey)
            addView(remoteEnabled)
            addView(label("Tailscale 관리자 콘솔에서 만든 reusable auth key를 넣고 켜면, 참가 " +
                "코드가 하나 생깁니다. 같은 와이파이가 아닌 친구도 그 코드만 붙여넣으면 Tailscale " +
                "계정 가입 없이 접속할 수 있습니다.", 12f, GRAY))
        }
        AlertDialog.Builder(this)
            .setTitle("호스트 모드")
            .setView(form)
            .setPositiveButton("적용") { _, _ ->
                hostPassword = password.text.toString()
                hostUsesMic = usesMic.isChecked
                isHostModeEnabled = enabled.isChecked
                if (isHostModeEnabled && hostPassword.isNotEmpty()) {
                    hostServer.start(password = hostPassword)
                } else {
                    hostServer.stop()
                }
                tailscaleAuthKey = authKey.text.toString().trim()
                tailscaleRemoteEnabled = remoteEnabled.isChecked
                if (tailscaleRemoteEnabled && tailscaleAuthKey.isNotEmpty()) {
                    startTailscaleHost()
                } else {
                    stopTailscale()
                }
                syncSpeech()
                render()
            }
            .setNegativeButton("취소", null)
            .show()
    }

    /** 호스트 쪽 Tailscale 조인 + 포트 포워딩을 백그라운드 스레드에서 시작하고, 성공하면
     *  참가 코드를 보여줍니다(네트워크 I/O라 메인 스레드를 막지 않습니다). */
    private fun startTailscaleHost() {
        val authKey = tailscaleAuthKey
        val password = hostPassword
        val stateDir = File(filesDir, "tsnetbridge").apply { mkdirs() }.absolutePath
        Thread {
            var error = TailscaleManager.start(authKey, ParticipantCode.HOSTNAME, stateDir)
            if (error == null) error = TailscaleManager.forwardInbound(8765, 8765)
            runOnUiThread {
                if (isDestroyed) return@runOnUiThread
                if (error != null) {
                    Toast.makeText(this, "Tailscale 시작 실패: $error", Toast.LENGTH_LONG).show()
                } else {
                    showParticipantCodeDialog(ParticipantCode.encode(authKey, password))
                }
                render()
            }
        }.start()
    }

    private fun stopTailscale() {
        if (!TailscaleManager.isRunning) return
        Thread {
            TailscaleManager.stopForwarding()
            TailscaleManager.stop()
        }.start()
    }

    private fun showParticipantCodeDialog(code: String) {
        val field = EditText(this).apply {
            setText(code)
            setTextIsSelectable(true)
        }
        AlertDialog.Builder(this)
            .setTitle("참가 코드")
            .setMessage("같은 와이파이가 아닌 친구에게 이 코드를 보내세요. \"연결\" 화면의 " +
                "\"참가 코드로 연결\"에 붙여넣으면 됩니다.")
            .setView(field)
            .setPositiveButton("복사") { _, _ -> copy(code) }
            .setNegativeButton("닫기", null)
            .show()
    }

    // ---- 화면 전환 ----

    private fun setFocusMode(enabled: Boolean) {
        isFocusMode = enabled
        isHistoryOpen = false
        controls.visibility = View.GONE
        mainScreen.visibility = if (enabled) View.GONE else View.VISIBLE
        focusScreen.visibility = if (enabled) View.VISIBLE else View.GONE
        requestedOrientation =
            if (enabled) ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
            else ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
        applySystemBars()
        render()
    }

    private fun setHistory(open: Boolean) {
        isHistoryOpen = open
        controls.visibility = View.GONE
        render()
    }

    /** 자막 보기에서는 상태 표시줄과 탐색 버튼을 숨깁니다. */
    @Suppress("DEPRECATION")
    private fun applySystemBars() {
        window.decorView.systemUiVisibility = if (isFocusMode) {
            View.SYSTEM_UI_FLAG_FULLSCREEN or
                View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or
                View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
        } else {
            View.SYSTEM_UI_FLAG_VISIBLE
        }
    }

    // ---- 그리기 ----

    private fun render() {
        syncSpeech()
        modelStatusView.text = modelStatus
        serverStatusView.text = client.status
        readLanguageButton.text =
            "읽을 언어: " + (READ_LANGUAGES.firstOrNull { it.first == readLanguage }?.second ?: "중국어")
        serverStatusView.setTextColor(if (client.isConnected) Color.GREEN else Color.rgb(255, 159, 10))
        hostStatusView.text = if (hostServer.isRunning) {
            "호스트 모드 실행 중 (참가자 ${hostServer.connectedCount}명)"
        } else {
            ""
        }
        hostStatusView.setTextColor(Color.GREEN)
        samples.visibility = if (client.isConnected) View.GONE else View.VISIBLE
        aiStatusView.text = paraphraser.status
        aiStatusView.setTextColor(if (paraphraser.isReady) Color.GREEN else GRAY)
        if (isFocusMode) renderFocus() else renderList()
    }

    private fun renderList() {
        list.removeAllViews()
        captions.forEach { caption ->
            val item = column().apply { setPadding(0, dp(10), 0, dp(10)) }
            caption.speaker?.let { item.addView(label(it, 15f, speakerColor(it), bold = true)) }
            item.addView(label(caption.original, 17f, GRAY))
            val best = caption.best
            if (best != null) {
                // 비교할 수 있도록, 번역이 둘 다 있으면 하나를 작게 함께 보여줍니다.
                caption.comparison?.let { item.addView(label(it, 15f, GRAY)) }
                item.addView(label(best, 28f, bold = true))
                item.addView(button("번역 복사") { copy(best) }, WRAP, WRAP)
                val refinedSeconds = caption.refinedSeconds
                val timing =
                    if (refinedSeconds != null) String.format("AI 의역 %.1f초", refinedSeconds)
                    else caption.translatedSeconds?.let { String.format("%.2f초", it) }
                timing?.let { item.addView(label(it, 13f, GRAY)) }
            } else {
                val failure = caption.failure
                item.addView(label(failure ?: "번역 중…", 17f, if (failure != null) Color.RED else GRAY))
            }
            list.addView(item)
        }
        // fullScroll은 입력창의 포커스를 빼앗을 수 있어 위치만 옮깁니다.
        listScroll.post { listScroll.scrollTo(0, list.height) }
    }

    private fun renderFocus() {
        val finished = captions.filter { it.best != null || it.failure != null }
        focusStatus.text = if (client.isConnected) "" else client.status
        originalButton.text = if (showsOriginal) "원문 숨기기" else "원문 보기"

        currentCaption.removeAllViews()
        val latest = finished.lastOrNull()
        if (latest == null) {
            currentCaption.addView(centered("자막을 기다리는 중\n화면을 누르면 메뉴가 나옵니다", 22f, GRAY))
        } else {
            latest.speaker?.let {
                currentCaption.addView(centered(it, fontSize * 0.4f, speakerColor(it), true))
            }
            if (showsOriginal) {
                currentCaption.addView(centered(latest.original, fontSize * 0.5f, GRAY).apply { maxLines = 2 })
            }
            val translated = latest.best
            currentCaption.addView(
                centered(
                    translated ?: latest.failure.orEmpty(),
                    fontSize,
                    if (translated != null) Color.WHITE else Color.RED,
                    true,
                ).apply { maxLines = if (showsOriginal) 3 else 4 }
            )
        }

        historyPanel.visibility = if (isHistoryOpen) View.VISIBLE else View.GONE
        historyButton.visibility = if (isHistoryOpen) View.GONE else View.VISIBLE
        if (!isHistoryOpen) return

        // 위로 올려 읽는 중이면 새 자막이 와도 위치를 옮기지 않습니다.
        val atBottom = !historyScroll.canScrollVertically(1)
        historyList.removeAllViews()
        finished.forEach { caption ->
            val item = column().apply { setPadding(0, dp(8), 0, dp(8)) }
            if (showsOriginal) item.addView(centered(caption.original, 15f, GRAY))
            caption.speaker?.let { item.addView(centered(it, 14f, speakerColor(it), true)) }
            val translated = caption.best
            item.addView(
                centered(
                    translated ?: caption.failure.orEmpty(),
                    20f,
                    if (translated != null) Color.WHITE else Color.RED,
                )
            )
            historyList.addView(item)
        }
        if (atBottom) historyScroll.post { historyScroll.scrollTo(0, historyList.height) }
    }

    private fun centered(text: String, size: Float, color: Int, bold: Boolean = false) =
        label(text, size, color, bold).apply {
            gravity = Gravity.CENTER
            layoutParams = LinearLayout.LayoutParams(MATCH, WRAP)
        }

    private fun copy(text: String) {
        val clipboard = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        clipboard.setPrimaryClip(ClipData.newPlainText("번역", text))
        Toast.makeText(this, "복사했습니다", Toast.LENGTH_SHORT).show()
    }
}
