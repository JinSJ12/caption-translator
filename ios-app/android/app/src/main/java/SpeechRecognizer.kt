package app.caption

import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.speech.RecognitionListener
import android.speech.RecognizerIntent
import android.speech.SpeechRecognizer as AndroidSpeechRecognizer

enum class SpeechState { IDLE, LISTENING }

/**
 * 마이크로 말한 문장을 받아쓰기(온디바이스/온라인 모두 가능, 기기가 정함)해 끝날 때마다
 * onUtterance로 돌려줍니다. 호스트 모드의 내 마이크(선택)와 참가자 모드의 내 마이크가
 * 둘 다 이 클래스를 씁니다(iOS의 공유 SpeechRecognizer와 같은 역할).
 *
 * Android의 SpeechRecognizer는 발화 한 번이 끝나면 세션이 종료되는 API라서, 계속 듣는
 * 느낌을 내려고 결과/에러를 받을 때마다 다시 startListening()을 호출합니다.
 */
class SpeechRecognizer(private val context: Context) {
    var state = SpeechState.IDLE
        private set
    var onUtterance: ((text: String) -> Unit)? = null

    private val main = Handler(Looper.getMainLooper())
    private var recognizer: AndroidSpeechRecognizer? = null
    private var locale = "ko-KR"
    private var wantsListening = false

    /** locale은 "ko-KR" 또는 "zh-CN"입니다. 이미 듣고 있으면 언어만 바꿔 다시 시작합니다. */
    fun start(locale: String) {
        this.locale = locale
        wantsListening = true
        if (!AndroidSpeechRecognizer.isRecognitionAvailable(context)) {
            state = SpeechState.IDLE
            return
        }
        if (recognizer == null) {
            recognizer = AndroidSpeechRecognizer.createSpeechRecognizer(context).apply {
                setRecognitionListener(listener)
            }
        }
        state = SpeechState.LISTENING
        recognizer?.startListening(buildIntent())
    }

    fun stop() {
        wantsListening = false
        state = SpeechState.IDLE
        recognizer?.cancel()
        recognizer?.destroy()
        recognizer = null
    }

    private fun buildIntent() = Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH).apply {
        putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM)
        putExtra(RecognizerIntent.EXTRA_LANGUAGE, locale)
        putExtra(RecognizerIntent.EXTRA_PARTIAL_RESULTS, false)
    }

    /** 계속 듣고 싶으면(wantsListening) 살짝 지연을 두고 다시 시작합니다. */
    private fun restartIfWanted() {
        if (!wantsListening) return
        main.postDelayed({ if (wantsListening) recognizer?.startListening(buildIntent()) }, 300)
    }

    private val listener = object : RecognitionListener {
        override fun onResults(results: Bundle) {
            val text = results
                .getStringArrayList(AndroidSpeechRecognizer.RESULTS_RECOGNITION)
                ?.firstOrNull()
                ?.trim()
            if (!text.isNullOrEmpty()) onUtterance?.invoke(text)
            restartIfWanted()
        }

        override fun onError(error: Int) = restartIfWanted()
        override fun onEndOfSpeech() {}
        override fun onReadyForSpeech(params: Bundle?) {}
        override fun onBeginningOfSpeech() {}
        override fun onRmsChanged(rmsdB: Float) {}
        override fun onBufferReceived(buffer: ByteArray?) {}
        override fun onPartialResults(partialResults: Bundle?) {}
        override fun onEvent(eventType: Int, params: Bundle?) {}
    }
}
