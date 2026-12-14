// PC에서 직접 돌리는 번역(의역) 모델. Ollama(127.0.0.1)를 사용합니다.
// 아이폰 번역을 쓸 수 없거나 늦을 때 대신 번역합니다.
const { spawn } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');

const OLLAMA = process.env.OLLAMA_URL || 'http://127.0.0.1:11434';
const MAX_RUNNING = Number(process.env.LOCAL_MAX_RUNNING || 3); // 더 밀리면 바로 포기하고 Google 사용

// 키는 "소스언어>타겟언어"입니다(예: 'ko>zh' = 한국어를 중국어로).
const PROMPTS = {
  'ko>zh': {
    system: '你是韩国朋友和中国朋友语音聊天时的口译。把韩语口语意译成自然的中文口语。\n'
      + '- 按意思翻译，不要逐字直译，保持原来的语气。\n'
      + '- 脏话、粗口、网络用语和游戏用语要用语气相当的中文说法，不要净化、省略或说教。\n'
      + '- 原文来自语音识别，可能有小错误。意思含糊或听着不通时，不要自己脑补一个通顺但偏离原意的句子——'
      + '宁可贴着听到的内容直译，也不要把意思改没了（内容错了比生硬更糟）。\n'
      + '- 常见说法：트롤=送人头/坑队友，던지다=送，개-=超/贼，현타=破防/emo，ㄹㅇ=真的。\n'
      + '- 韩语口语经常不明说主语（나/너/그），靠上下文就知道在说谁。原文里有主语就正常翻，'
      + '但原文没提到的话，不要为了语法完整自己加"我"、"你"——像韩国人平时说话一样，能从上下文看出来的主语就不说，保持原文的简短感。\n'
      + '- 只输出中文译文，不要解释、引号或韩语。',
    examples: [
      ['아 씨 또 죽었네', '靠，又死了'],
      ['야 이거 개꿀잼인데?', '哎，这个也太好玩了吧？'],
      ['너 지금 어디야? 빨리 와', '你现在在哪儿？快来'],
      ['먼저 갈게', '先走了'],
    ],
    valid: /[一-鿿]/,
  },
  'zh>ko': {
    system: '너는 한국인 친구와 중국인 친구의 음성 대화를 통역한다. 중국어 구어를 자연스러운 한국어 반말 구어로 의역해라.\n'
      + '- 글자 그대로 옮기지 말고 뜻과 말투를 살려라. 존댓말로 한 말이 분명할 때만 존댓말을 써라.\n'
      + '- 욕설, 비속어, 인터넷 유행어, 게임 용어는 비슷한 어감의 한국어로 옮기고, 순화하거나 빼거나 훈계하지 마라.\n'
      + '- 원문은 음성 인식 결과라 작은 오류가 있을 수 있다. 뜻이 애매하거나 이상하게 들려도 그럴듯하게 '
      + '지어내서 매끄럽게 포장하지 말고, 차라리 들린 내용에 가깝게 직역해서 의미를 함부로 바꾸지 마라'
      + '(어색한 것보다 내용이 틀린 게 더 나쁘다).\n'
      + '- 게임·유행어 뜻: 送/送人头=일부러 죽어주는 듯한 트롤(던지다), 下饭=어이없을 만큼 못함, 破防=멘탈 터짐, '
      + '坑=팀에 민폐 끼침, 666=잘한다.\n'
      + '- 他妈的, 卧槽, 傻逼 같은 욕은 "씨발", "미친", "병신" 처럼 같은 세기의 욕으로 옮겨라.\n'
      + '- 중국어 구어도 주어(我/你/他)를 말 안 하고 문맥으로 때우는 경우가 많다. 원문에 주어가 있으면 그대로 옮기되, '
      + '원문에 없는 주어를 문법 맞춘다고 "나는", "너는"으로 억지로 넣지 말고, 한국인이 실제로 말하듯 주어를 생략해서 짧게 옮겨라.\n'
      + '- 한국어 번역문만 출력해라. 설명, 따옴표, 중국어는 쓰지 마라.',
    examples: [
      ['卧槽又死了', '아 씨 또 죽었네'],
      ['这个也太好玩了吧', '이거 개꿀잼인데?'],
      ['你在哪儿呢？快点过来', '너 어디야? 빨리 와'],
      ['先走了', '먼저 갈게'],
    ],
    valid: /[가-힣]/,
  },
  'ko>en': {
    system: 'You are interpreting casual spoken voice chat between a Korean friend and an '
      + 'English-speaking friend. Translate the Korean speech into natural, casual spoken English.\n'
      + "- Translate for meaning and tone, not word-for-word. Keep it casual, the way friends actually talk.\n"
      + "- Swearing, slang, and gaming/internet terms should become equivalent English swearing/slang"
      + " — don't sanitize, soften, or lecture.\n"
      + "- The source is speech-to-text and may have small errors. If the meaning is unclear or sounds "
      + "off, don't invent a smooth-sounding sentence that drifts from the original — stick close to "
      + "literally what was heard rather than guessing a different meaning (a slightly awkward but "
      + "accurate translation beats a smooth but wrong one).\n"
      + "- Korean often drops the subject (나/너/그) and relies on context. Since English needs a "
      + "subject, infer the most likely one (I/you/he/she/they) from context rather than leaving it out.\n"
      + "- Common slang: 트롤/던지다 = throw/feed (losing on purpose), 개- = insanely/stupid "
      + "(intensifier), 현타 = reality check/crash, ㄹㅇ = fr/for real.\n"
      + "- Output only the English translation. No explanation, quotes, or Korean.",
    examples: [
      ['아 씨 또 죽었네', 'ugh, died again'],
      ['야 이거 개꿀잼인데?', 'yo this is actually so fun'],
      ['너 지금 어디야? 빨리 와', 'where are you right now? hurry up'],
      ['먼저 갈게', "I'm heading out first"],
    ],
    valid: /[A-Za-z]/,
  },
  'en>ko': {
    system: '너는 영어 친구와 한국인 친구의 음성 대화를 통역한다. 영어 구어를 자연스러운 한국어 반말 구어로 의역해라.\n'
      + '- 글자 그대로 옮기지 말고 뜻과 말투를 살려라. 존댓말로 한 말이 분명할 때만 존댓말을 써라.\n'
      + '- 욕설, 비속어, 인터넷 유행어, 게임 용어는 비슷한 어감의 한국어로 옮기고, 순화하거나 빼거나 훈계하지 마라.\n'
      + '- 원문은 음성 인식 결과라 작은 오류가 있을 수 있다. 뜻이 애매하거나 이상하게 들려도 그럴듯하게 '
      + '지어내서 매끄럽게 포장하지 말고, 차라리 들린 내용에 가깝게 직역해서 의미를 함부로 바꾸지 마라'
      + '(어색한 것보다 내용이 틀린 게 더 나쁘다).\n'
      + '- 영어는 주어(I/you/he)를 항상 말하지만, 한국어는 문맥으로 아는 주어는 보통 생략한다. '
      + '원문의 주어가 뻔한 "나"나 "너"라면 번역에서는 자연스럽게 생략해라(한국인이 실제로 말하듯 짧게).\n'
      + '- fuck/shit/damn 같은 욕은 "씨발", "미친", "젠장" 처럼 비슷한 세기의 욕으로 옮겨라.\n'
      + '- 한국어 번역문만 출력해라. 설명, 따옴표, 영어는 쓰지 마라.',
    examples: [
      ['ugh, died again', '아 씨 또 죽었네'],
      ['this is actually so fun', '이거 개꿀잼인데'],
      ['where are you right now? hurry up', '너 지금 어디야 빨리 와'],
      ["I'm heading out first", '나 먼저 갈게'],
    ],
    valid: /[가-힣]/,
  },
  'zh>en': {
    system: 'You are interpreting casual spoken voice chat between a Chinese friend and an '
      + 'English-speaking friend. Translate the Chinese speech into natural, casual spoken English.\n'
      + "- Translate for meaning and tone, not word-for-word. Keep it casual, the way friends actually talk.\n"
      + "- Swearing, slang, and gaming/internet terms should become equivalent English swearing/slang"
      + " — don't sanitize, soften, or lecture.\n"
      + "- The source is speech-to-text and may have small errors. If the meaning is unclear or sounds "
      + "off, don't invent a smooth-sounding sentence that drifts from the original — stick close to "
      + "literally what was heard (a slightly awkward but accurate translation beats a smooth but wrong one).\n"
      + "- Game/slang meanings: 送/送人头 = feed/throw, 下饭 = embarrassingly bad (at the game), "
      + "破防 = mentally broken/triggered, 坑 = screwing the team over, 666 = nice/pog.\n"
      + "- Chinese often drops the subject (我/你/他) and relies on context. Since English needs a "
      + "subject, infer the most likely one (I/you/he/she/they) rather than leaving it out.\n"
      + "- Output only the English translation. No explanation, quotes, or Chinese.",
    examples: [
      ['卧槽又死了', 'damn, died again'],
      ['这个也太好玩了吧', 'this is way too fun'],
      ['你在哪儿呢？快点过来', 'where are you? hurry up and come'],
      ['先走了', 'heading out first'],
    ],
    valid: /[A-Za-z]/,
  },
  'en>zh': {
    system: '你是英语朋友和中国朋友语音聊天时的口译。把英语口语意译成自然的中文口语。\n'
      + '- 按意思翻译，不要逐字直译，保持原来的语气。\n'
      + '- 脏话、粗口、网络用语和游戏用语要用语气相当的中文说法，不要净化、省略或说教。\n'
      + '- 原文来自语音识别，可能有小错误。意思含糊或听着不通时，不要自己脑补一个通顺但偏离原意的句子——'
      + '宁可贴着听到的内容直译，也不要把意思改没了。\n'
      + '- 英语总是会说出主语(I/you/he)，但中文口语里，文脉能看出来的主语经常不说。'
      + '如果原文的主语很明显是"我"或"你"，翻译时可以自然地省略（像中国人平时说话一样简短）。\n'
      + '- fuck/shit/damn 这类脏话，用"操"、"妈的"、"该死"等语气相当的中文说法。\n'
      + '- 只输出中文译文，不要解释、引号或英语。',
    examples: [
      ['damn, died again', '靠，又死了'],
      ['this is way too fun', '这个也太好玩了吧'],
      ['where are you? hurry up and come', '你在哪儿呢？快点过来'],
      ['heading out first', '先走了'],
    ],
    valid: /[一-鿿]/,
  },
};

// target별로 "섞여 있으면 의심되는 다른 언어 글자"(clean()에서 씀).
const FOREIGN_SCRIPT = {
  ko: /[一-鿿]/g, // 한국어 번역에 한자가 섞임
  zh: /[가-힣]/g, // 중국어 번역에 한글이 섞임
  en: /[가-힣一-鿿]/g, // 영어 번역에 한글·한자가 섞임
};

let running = 0;

// 각 언어로 "번역 안내문"을 어떤 말투로 붙일지(힌트 자체의 언어는 번역 결과 언어에 맞춥니다).
const HINT_LABEL = {
  zh: { glossary: '下列用语必须这样翻译', history: '刚才的对话（只用来理解语境、判断代词和省略的内容，这段本身不用翻译）' },
  ko: { glossary: '다음 용어는 꼭 이렇게 옮겨라', history: '방금까지의 대화(맥락 파악·생략된 주어/목적어 추론용일 뿐, 이 부분 자체를 번역해 내놓지 마라)' },
  en: { glossary: 'The following terms must be translated like this', history: "Recent conversation (context only, to help with pronouns and dropped subjects — don't translate this part itself)" },
};

// 말한 내용(text)에 용어집 단어가 있으면, "이 말은 이렇게 옮겨라"를 프롬프트에 몇 개만 덧붙입니다.
// (너무 많으면 프롬프트가 길어지니 최대 8개). srcLang은 "말한 언어", target은 "번역 결과의 언어".
function glossaryHint(text, srcLang, target, glossary) {
  if (!glossary || !glossary.length || !text) return '';
  const altKey = `${srcLang}_alt`;
  const hits = [];
  for (const e of glossary) {
    if (!e[srcLang] || !e[target]) continue;
    // 한 글자 표기는 일반 문장에도 흔히 섞여 있어(오치환 위험) 뺍니다.
    const spoken = (e[srcLang].length >= 2 && text.includes(e[srcLang]))
      || (e[altKey] || []).some((a) => a && a.length >= 2 && text.includes(a));
    if (!spoken) continue;
    hits.push(`${e[srcLang]}→${e[target]}`);
    if (hits.length >= 8) break;
  }
  if (!hits.length) return '';
  return `\n- ${HINT_LABEL[target].glossary}: ${hits.join(', ')}`;
}

// 직전 발화 몇 개(화자+원문)를 "번역하지 말고 맥락으로만 써라"는 말과 함께 붙입니다.
// 생략된 주어·목적어, 대명사가 누구/무엇을 가리키는지 추론하는 데만 씁니다.
function historyHint(history, target) {
  if (!history || !history.length) return '';
  const lines = history.slice(-3).map((h) => `${h.speaker}: ${h.text}`).join('\n');
  return `\n- ${HINT_LABEL[target].history}:\n${lines}`;
}

function messagesFor(text, srcLang, target, glossary, history) {
  const p = PROMPTS[`${srcLang}>${target}`];
  return [
    { role: 'system', content: p.system + glossaryHint(text, srcLang, target, glossary) + historyHint(history, target) },
    ...p.examples.flatMap(([a, b]) => [{ role: 'user', content: a }, { role: 'assistant', content: b }]),
    { role: 'user', content: text },
  ];
}

// 번역 선택: 아이폰이 제때 답하면 아이폰, 아니면 PC 모델, 그것도 안 되면 Google.
//   phone:  Promise<string|null>  (쓸 수 없으면 바로 null)
//   local:  (timeoutMs) => Promise<string|null>
//   google: Promise<{translation, engine}>
// hedgeMs 동안 아이폰 답이 없으면 PC 모델도 같이 시작하고, phoneWaitMs까지는 아이폰을 우선합니다.
async function chooseTranslation({ phone, local, google, hedgeMs = 600, phoneWaitMs = 1200, deadlineMs = 1500 }) {
  const t0 = Date.now();
  const wait = (ms) => new Promise((r) => { setTimeout(r, Math.max(0, ms)); }); // -> undefined
  const done = (translation, engine) => ({ translation, engine, trMs: Date.now() - t0 });
  const safePhone = Promise.resolve(phone).catch(() => null);

  let fromPhone = await Promise.race([safePhone, wait(hedgeMs)]);
  if (fromPhone) return done(fromPhone, '아이폰 앱');
  const fromLocal = Promise.resolve(local(Math.max(300, deadlineMs - (Date.now() - t0)))).catch(() => null);
  if (fromPhone === undefined) { // 아이폰이 아직 번역 중
    fromPhone = await Promise.race([safePhone, wait(phoneWaitMs - (Date.now() - t0))]);
    if (fromPhone) return done(fromPhone, '아이폰 앱');
  }
  const mine = await Promise.race([fromLocal, wait(deadlineMs - (Date.now() - t0))]);
  if (mine) return done(mine, 'PC 모델');
  const g = await google;
  return done(g.translation, g.engine);
}

// 모델이 이상한 답(설명, 다른 언어, 지나치게 긴 문장)을 하면 null
function clean(answer, source, srcLang, target) {
  let t = String(answer || '').replace(/<think>[\s\S]*?<\/think>/g, '').trim();
  t = t.replace(/^["'“”「『]+|["'“”」』]+$/g, '').trim();
  const prompt = PROMPTS[`${srcLang}>${target}`];
  if (!t || !prompt || !prompt.valid.test(t)) return null;
  if (t.length > source.length * 4 + 40) return null;
  const foreign = FOREIGN_SCRIPT[target];
  if (foreign && (t.match(foreign) || []).length > 2) return null;
  return t.replace(/\s*\n+\s*/g, ' ');
}

async function call(model, body, timeoutMs) {
  const res = await fetch(`${OLLAMA}/api/chat`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ model, stream: false, think: false, keep_alive: -1, ...body }),
    signal: AbortSignal.timeout(timeoutMs),
  });
  if (!res.ok) throw new Error(`Ollama ${res.status}: ${(await res.text()).slice(0, 120)}`);
  return res.json();
}

const OPTIONS = { temperature: 0.2, top_p: 0.9, num_predict: 160, num_ctx: 2048 };

function createLocalTranslator({ model, glossary = [] }) {
  let ready = false;
  // 모델을 미리 올려 둡니다 (처음 올릴 때는 수십 초 걸릴 수 있음).
  async function warmUp() {
    try {
      await call(model, { messages: messagesFor('안녕', 'ko', 'zh', glossary), options: OPTIONS }, 120_000);
      ready = true;
      console.log(`[로컬번역] ${model} 준비됨`);
    } catch (e) {
      console.warn(`[로컬번역] ${model} 준비 실패: ${e.message}`);
      await startServerIfDown();
      setTimeout(warmUp, 30_000).unref?.();
    }
  }

  // Ollama가 꺼져 있으면 직접 켭니다.
  async function startServerIfDown() {
    try { await fetch(`${OLLAMA}/api/version`, { signal: AbortSignal.timeout(2000) }); return; } catch { /* down */ }
    const exe = path.join(process.env.LOCALAPPDATA || '', 'Programs', 'Ollama', 'ollama.exe');
    if (!fs.existsSync(exe)) return;
    console.log('[로컬번역] Ollama를 켭니다');
    spawn(exe, ['serve'], { detached: true, stdio: 'ignore', windowsHide: true }).unref();
  }

  // srcLang/target: 'ko' | 'zh' | 'en'. history: 최근 발화 [{speaker, text}, ...] (선택, 맥락 추론용).
  // 실패, 시간 초과, 대기 과다, 또는 이 언어 조합의 프롬프트가 아직 없으면 null.
  async function translate(text, srcLang, target, timeoutMs = 5_000, history) {
    if (!ready || !PROMPTS[`${srcLang}>${target}`] || !text || running >= MAX_RUNNING) return null;
    running += 1;
    try {
      const j = await call(
        model,
        { messages: messagesFor(text, srcLang, target, glossary, history), options: OPTIONS },
        timeoutMs,
      );
      return clean(j.message?.content, text, srcLang, target);
    } catch (e) {
      if (e.name !== 'TimeoutError') console.warn('[로컬번역] 실패:', e.message);
      return null;
    } finally {
      running -= 1;
    }
  }

  return { translate, warmUp, isReady: () => ready, model };
}

module.exports = { createLocalTranslator, chooseTranslation };
