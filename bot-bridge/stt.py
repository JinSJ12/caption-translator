"""Speech-to-text + translation helper used by index.js.

Protocol (stdin/stdout, one JSON per line):
  in : {"id": 1, "wav": "C:/tmp/x.wav", "target": "ko"}
  out: {"id": 1, "lang": "ja", "text": "...", "translation": "..."|null}
       {"id": 1, "error": "..."}   or  {"id": 1, "empty": true}
Prints {"ready": true} once the model is loaded.
"""
import json
import os
import queue
import re
import sys
import threading
import time
import warnings
import wave
from concurrent.futures import ThreadPoolExecutor

warnings.filterwarnings("ignore")
os.environ.setdefault("HF_HUB_DISABLE_SYMLINKS_WARNING", "1")

# Make pip-installed CUDA libs (nvidia-cudnn-cu12 / nvidia-cublas-cu12) discoverable on Windows
try:
    import site
    for sp in site.getsitepackages():
        nv = os.path.join(sp, "nvidia")
        if os.path.isdir(nv):
            for sub in os.listdir(nv):
                b = os.path.join(nv, sub, "bin")
                if os.path.isdir(b):
                    os.add_dll_directory(b)
                    os.environ["PATH"] = b + os.pathsep + os.environ.get("PATH", "")
except Exception:
    pass

import numpy as np
from deep_translator import GoogleTranslator
from faster_whisper import WhisperModel
from faster_whisper.vad import VadOptions, get_speech_timestamps

MODEL_SIZE = os.getenv("WHISPER_MODEL", "small")
DEVICE = os.getenv("WHISPER_DEVICE", "cpu")  # "cuda" only if cuDNN is installed
COMPUTE = os.getenv("WHISPER_COMPUTE", "int8")  # "float16" on RTX cards; GTX 10-series: int8
# CPU fallback uses the small int8 model: the large ones are far too slow without a GPU
CPU_MODEL = os.getenv("WHISPER_CPU_MODEL", "small")


def load_cpu_model():
    return WhisperModel(CPU_MODEL, device="cpu", compute_type="int8")


try:
    model = (WhisperModel(MODEL_SIZE, device=DEVICE, compute_type=COMPUTE) if DEVICE != "cpu"
             else load_cpu_model())
except Exception as e:
    sys.stderr.write(f"[stt] {DEVICE} load failed ({e}); falling back to cpu\n")
    DEVICE = "cpu"
    model = load_cpu_model()


MIN_RMS = float(os.getenv("MIN_RMS", "0.002"))  # ignore very quiet audio (room noise)


ALLOWED = [x.strip() for x in os.getenv("ALLOWED_LANGS", "ko,zh,en").split(",") if x.strip()]
MIN_LANG_PROB = float(os.getenv("MIN_LANG_PROB", "0.15"))  # best allowed language must reach this


def pick_language(audio, hint=None):
    """Choose the most likely language among ALLOWED only (others are ignored).
    If the speaker's own language is known (hint), trust it and skip detection."""
    if hint and (not ALLOWED or hint in ALLOWED):
        return hint
    if not ALLOWED:
        return None
    _, _, probs = model.detect_language(audio)
    scores = {lang: p for lang, p in probs if lang in ALLOWED}
    if not scores:
        return ALLOWED[0]
    best = max(scores, key=scores.get)
    return best if scores[best] >= MIN_LANG_PROB else ""


def highpass(audio, low=70.0, high=130.0):
    """Remove low-frequency rumble (wind, breath on the mic). Speech stays intelligible."""
    if len(audio) < 2:
        return audio
    spec = np.fft.rfft(audio)
    freqs = np.fft.rfftfreq(len(audio), 1 / 16000)
    spec *= np.clip((freqs - low) / (high - low), 0.0, 1.0)
    return np.fft.irfft(spec, n=len(audio)).astype(np.float32)


# Phrases Whisper likes to invent from wind/noise. They are only accepted when clearly spoken.
STOCK_PHRASES = [
    "시청해주셔서감사합니다", "봐주셔서감사합니다", "감사합니다", "고맙습니다", "구독과좋아요부탁드립니다",
    "谢谢大家观看", "谢谢观看", "感谢观看", "感謝觀看", "谢谢大家", "謝謝大家", "谢谢", "謝謝",
    "请不吝点赞订阅转发打赏支持明镜与点点栏目", "字幕由amaraorg社区提供", "thankyouforwatching", "thankyou",
    "优优独播剧场", "独播剧场", "yoyotelevisionseriesexclusive",
    "다음영상에서만나요", "다음영상에서또만나요", "구독과좋아요눌러주세요", "오늘도시청해주셔서감사합니다",
    "在下面的视频里见哦", "我们下期视频再见", "我们下个视频见",
    # 유튜브/빌리빌리류 아웃트로(자주 보고된 환각 문구들)
    "이번영상은여기까지입니다", "오늘영상은여기까지입니다", "여기까지입니다", "다음에또봐요", "담에또봐요",
    "좋아요와구독부탁드려요", "알림설정까지해주시면감사하겠습니다", "구독좋아요알림설정부탁드립니다",
    "欢迎观看本次视频", "请点赞和订阅", "请不要忘记点赞和订阅", "下期视频见", "我们下次见", "咱们下期再见",
    "点赞关注不迷路", "三连支持一下", "感谢收看", "谢谢收看",
    # 조용함/바람소리에서 자주 지어내는 흔한 인사말(실제로 한 말이 아닐 때가 많습니다)
    "안녕하세요", "안녕히계세요", "안녕히가세요", "수고하셨습니다", "수고하세요", "수고하십니다",
]
# 뉴스 앵커 클로징 멘트("MBC 뉴스 ○○○입니다" 등)는 이름이 매번 달라 위 목록으로 못 잡으니
# 패턴으로 봅니다. Whisper가 조용한 구간에서 이런 뉴스 클로징을 자주 지어냅니다.
NEWS_SIGNOFF_RE = re.compile(
    r"^[A-Za-z가-힣]{0,8}\s*(뉴스|기자)\s*[가-힣]{2,4}(이었습니다|였습니다|입니다)[.!]?$"
)
# 중국어 영상(특히 커뮤니티 자막판)의 "자막/번역/교정 봉사자 ○○○" 크레딧도 이름이 매번 달라
# 패턴으로 봅니다(예: "字幕志愿者 杨栋梁" → 자막 봉사자 이름이 실제로 말한 게 아니라 Whisper가
# 영상 크레딧 화면을 "들은 것"처럼 지어낸 환각).
SUBTITLE_CREDIT_RE = re.compile(
    r"^(字幕|翻译|翻譯|校对|校對|后期|後期|时间轴|時間軸|压制|壓製)(志愿者|志願者|组|組|小组|小組|制作|製作)?\s*[一-鿿]{0,6}$"
)
STOCK_MIN_SPEECH_SEC = float(os.getenv("STOCK_MIN_SPEECH_SEC", "0.5"))
STOCK_MAX_NO_SPEECH = float(os.getenv("STOCK_MAX_NO_SPEECH", "0.2"))
STOCK_MIN_LOGPROB = float(os.getenv("STOCK_MIN_LOGPROB", "-0.75"))


HANGUL_RE = re.compile(r"[가-힣]")
HANZI_RE = re.compile(r"[一-鿿]")
LATIN_RE = re.compile(r"[A-Za-z]")


def wrong_script(lang, text):
    """강제한 언어의 글자가 하나도 없이 다른 문자 체계만 나오면, 언어를 강제했는데도
    Whisper가 엉뚱하게 알아들은 것으로 보고 버립니다(예: 중국어 음성 -> 영어 글자).
    ko/zh는 라틴 문자만 섞여 나오는 경우를, en은 한글/한자만 나오는 경우를 각각 검사합니다."""
    if lang == "en":
        if len(HANGUL_RE.findall(text)) + len(HANZI_RE.findall(text)) < 3:
            return False
        return len(LATIN_RE.findall(text)) == 0
    if lang not in ("ko", "zh"):
        return False
    native = HANGUL_RE if lang == "ko" else HANZI_RE
    latin = len(LATIN_RE.findall(text))
    if latin < 3:
        return False
    return len(native.findall(text)) == 0


def is_stock_only(text):
    stripped = text.strip()
    if NEWS_SIGNOFF_RE.match(stripped) or SUBTITLE_CREDIT_RE.match(stripped):
        return True
    rest = re.sub(r"[\W_]+", "", text).lower()
    if not rest:
        return False
    for p in STOCK_PHRASES:
        rest = rest.replace(p, "")
    return not rest


def clearly_spoken(audio, segs):
    """Strict check used for stock phrases: confident decode AND a strict voice detector agrees."""
    speech = get_speech_timestamps(audio, VadOptions(threshold=0.8, min_speech_duration_ms=100))
    sec = sum(s["end"] - s["start"] for s in speech) / 16000
    no_speech = max(s.no_speech_prob for s in segs)
    logprob = min(s.avg_logprob for s in segs)
    ok = sec >= STOCK_MIN_SPEECH_SEC and no_speech <= STOCK_MAX_NO_SPEECH and logprob >= STOCK_MIN_LOGPROB
    sys.stderr.write("[stt-diag] stock phrase %s: speech=%.2fs no_speech=%.2f logprob=%.2f\n" % (
        "kept" if ok else "dropped", sec, no_speech, logprob))
    return ok


def _decode(audio, hint=None):
    lang = pick_language(audio, hint)
    if lang == "":  # none of the allowed languages is plausible -> treat as noise
        return "", None
    segments, info = model.transcribe(
        audio, vad_filter=True, beam_size=1, language=lang or None,
        vad_parameters={"threshold": 0.6, "min_speech_duration_ms": 300},
        condition_on_previous_text=False,
    )
    # Drop segments Whisper itself thinks are not speech ("Thank you." on silence, etc.).
    # 한때 이 기준을 느슨하게 풀어 짧고 확신도 낮은 말("好嗎", "哈哈哈")을 살리려 했지만,
    # 그러면서 조용함/바람소리를 "안녕하세요" 등으로 지어내는 환각도 같이 늘어, 사용자가
    # "차라리 확신 낮은 말은 안 뜨는 게 낫다"고 판단해 원래의 엄격한 기준으로 되돌렸습니다.
    segs = list(segments)

    def speech_ok(s):
        return s.no_speech_prob < 0.6 and s.avg_logprob > -1.0

    kept = [s.text.strip() for s in segs if speech_ok(s)]
    if not kept:
        sys.stderr.write("[stt-diag] lang=%s rms=%.4f segs=%s\n" % (
            lang, float(np.sqrt(np.mean(audio ** 2))),
            [(s.text.strip()[:20], round(s.no_speech_prob, 2), round(s.avg_logprob, 2)) for s in segs]))
    text = " ".join(kept).strip()
    if text and wrong_script(lang, text):
        sys.stderr.write("[stt-diag] 강제 언어(%s)와 다른 문자라 버림: %r\n" % (lang, text))
        return "", None
    if text and is_stock_only(text):
        used = [s for s in segs if speech_ok(s)]
        if not clearly_spoken(audio, used):
            return "", None
    return text, info


def run_transcribe(audio, hint=None):
    """Transcribe; if the GPU errors at runtime, switch to CPU permanently."""
    global model, DEVICE
    audio = highpass(audio)  # before measuring loudness, so wind rumble alone is not "loud"
    rms = float(np.sqrt(np.mean(audio ** 2)))
    if rms < MIN_RMS:
        sys.stderr.write("[stt-diag] too quiet rms=%.4f (min %.4f) hint=%s\n" % (rms, MIN_RMS, hint))
        return "", None
    # Quiet microphones: amplify toward a normal level (max 20x) so Whisper can hear them
    if rms < 0.04:
        audio = np.clip(audio * min(20.0, 0.04 / rms), -1.0, 1.0).astype(np.float32)
    try:
        return _decode(audio, hint)
    except RuntimeError as e:
        if DEVICE == "cpu":
            raise
        sys.stderr.write(f"[stt] GPU error ({e}); switching to cpu\n")
        DEVICE = "cpu"
        model = load_cpu_model()
        return _decode(audio, hint)


out_lock = threading.Lock()  # translation threads and the main loop both write


def out(obj):
    with out_lock:
        sys.stdout.write(json.dumps(obj, ensure_ascii=False) + "\n")
        sys.stdout.flush()


def load_wav(path):
    with wave.open(path, "rb") as w:
        raw = w.readframes(w.getnframes())
    return np.frombuffer(raw, dtype=np.int16).astype(np.float32) / 32768.0  # 16k mono


import urllib.parse
import urllib.request

TRANSLATE_URL = os.getenv("TRANSLATE_URL", "").strip()  # e.g. http://192.168.0.20:8080/translate


def _http_json(url, payload=None, timeout=8):
    data = json.dumps(payload).encode("utf-8") if payload is not None else None
    headers = {"Content-Type": "application/json; charset=utf-8", "User-Agent": "Mozilla/5.0"}
    req = urllib.request.Request(url, data=data, headers=headers)
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8"))


def translate(text, src, target):
    """Returns (translation, engine). 1) iPhone app at TRANSLATE_URL  2) Google gtx fallback."""
    if TRANSLATE_URL:
        try:
            res = _http_json(TRANSLATE_URL, {"text": text, "source": src, "target": target})
            if res.get("translation"):
                return res["translation"], "TRANSLATE_URL"
        except Exception as e:
            sys.stderr.write(f"[translate] iPhone app unreachable: {e}\n")
    try:
        url = ("https://translate.googleapis.com/translate_a/single?client=gtx&dt=t"
               f"&sl=auto&tl={target}&q=" + urllib.parse.quote(text))
        data = _http_json(url)
        return "".join(seg[0] for seg in data[0] if seg and seg[0]), "Google(gtx)"
    except Exception as e:
        return f"(translation failed: {str(e)[:80]})", "실패"


def translate_and_send(msg, text, src, target):
    """Runs in a worker thread so that translation never delays the next recognition."""
    try:
        t0 = time.perf_counter()
        tr, engine = translate(text, src, target)
        msg.update(translation=tr, engine=engine, tr_ms=round((time.perf_counter() - t0) * 1000))
        out(msg)
    except Exception as e:
        out({"id": msg.get("id"), "error": str(e)})


workers = ThreadPoolExecutor(max_workers=8)
# 마이크(통화방 음성)가 소스(게임·영상) 음성 때문에 밀리지 않도록, 우선순위가 있는 줄을
# 씁니다. priority가 낮은 숫자일수록 먼저 처리됩니다(0=통화방·마이크, 1=소스). 같은 우선순위
# 안에서는 들어온 순서대로(_counter) 처리됩니다. 소스 쪽은 index.js에서 {"priority":"low"}로
# 보내 줍니다.
import itertools
_order = itertools.count()
audio_requests = queue.PriorityQueue()


def _priority_of(req):
    return 1 if req.get("priority") == "low" else 0


def read_requests():
    """Reads stdin in its own thread: translation requests start at once instead of
    waiting behind the audio that is still queued for recognition."""
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        req = {}
        try:
            req = json.loads(line)
            if "text" in req:  # text-only translation request
                workers.submit(translate_and_send, {"id": req["id"]}, req["text"],
                               req.get("src", "auto"), req["target"])
            else:
                audio_requests.put((_priority_of(req), next(_order), req))
        except Exception as e:
            out({"id": req.get("id"), "error": str(e)})
    audio_requests.put((0, next(_order), None))


# Warm up before the reader thread exists: loads the remaining libraries (voice detector,
# CUDA kernels) up front, which also makes the first real utterance faster.
try:
    _decode(np.random.default_rng(0).standard_normal(16000).astype(np.float32) * 0.05, "ko")
except Exception as e:
    sys.stderr.write(f"[stt] warm-up failed: {e}\n")

threading.Thread(target=read_requests, daemon=True).start()
out({"ready": True, "device": DEVICE})
while True:
    _, _, req = audio_requests.get()
    if req is None:
        break
    try:
        t0 = time.perf_counter()
        audio = load_wav(req["wav"])
        text, info = run_transcribe(audio, req.get("lang"))
        stt_ms = round((time.perf_counter() - t0) * 1000)
        if not text:
            out({"id": req["id"], "empty": True})
            continue
        # 호출부가 target을 명시했으면 그걸 최우선으로 쓰고(언어가 셋이 되면서 "반대쪽 하나"로
        # 추론할 수 없는 경우가 생김), 없을 때만 예전처럼 ko -> zh-CN, zh -> ko로 추론합니다.
        target = req.get("target") or {"ko": "zh-CN", "zh": "ko"}.get(info.language, "ko")
        msg = {"id": req["id"], "lang": info.language, "text": text, "translation": None,
               "engine": None, "stt_ms": stt_ms, "tr_ms": 0, "device": DEVICE}
        # "defer": the caller translates itself (in parallel with the phone), answer right away
        if req.get("defer") or info.language == target:
            out(msg)
        else:
            workers.submit(translate_and_send, msg, text, info.language, target)
    except Exception as e:
        out({"id": req.get("id"), "error": str(e)})
