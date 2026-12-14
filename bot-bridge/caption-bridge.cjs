// 디스코드 봇과 아이폰 자막 앱을 잇는 모듈. CommonJS와 ESM 어느 쪽에서도 불러올 수 있습니다.
// 필요한 패키지: ws  (npm install ws)
const { createHash, randomUUID, timingSafeEqual } = require('node:crypto');
const { networkInterfaces } = require('node:os');
const fs = require('node:fs');
const path = require('node:path');
const { exec } = require('node:child_process');
const { WebSocket, WebSocketServer } = require('ws');

const AUTH_TIMEOUT_MS = 5_000;
const MAX_UNAUTHENTICATED = 20; // 비밀번호를 확인하기 전인 접속의 최대 수
const MAX_LOGIN_BYTES = 4 * 1024;
const MAX_MESSAGE_BYTES = 16 * 1024;
const MAX_VOICE_BYTES = 600 * 1024; // 13초 음성을 base64로 담은 크기보다 조금 크게
const MAX_UPDATE_BYTES = 3 * 1024 * 1024; // 앱 실행 파일을 base64로 올릴 때의 한도
const MAX_SOURCE_BYTES = 1 * 1024 * 1024; // 봇 자신의 소스 파일(.cjs/.js)을 올리거나 받을 때의 한도
// 관리자가 원격으로 받아 보거나(getBotSource) 올릴 수 있는(pushBotSource) 파일. 이 봇을 이루는
// 자바스크립트 코드만 담았습니다. .env(비밀값)·package.json·package-lock.json·node_modules는
// 절대 포함하지 않습니다 — 올리기 전에 먼저 받아서 지금 내용을 보고 고치면, 환경마다 다르게
// 바뀌어 있는 부분(예: index.js의 번역 모델·화면 글)을 실수로 덮어쓰지 않을 수 있습니다.
const BOT_SOURCE_FILES = ['caption-bridge.cjs', 'test-bridge.js', 'index.js', 'ui.js', 'local-translator.js', 'stt.py', 'glossary.json'];
const BYTES_PER_SECOND = 16_000 * 2; // 16kHz 모노 16비트
const MIN_AUDIO = BYTES_PER_SECOND * 0.3;
const MAX_AUDIO = BYTES_PER_SECOND * 13;
const MAX_WAITING = 3; // 한 접속에서 인식을 기다리는 문장의 최대 수
// 비밀번호를 MAX_FAILURES번 틀리면 BLOCK_MS 동안 그 주소를 받지 않습니다.
const MAX_FAILURES = 5;
const WINDOW_MS = 10 * 60_000;
const BLOCK_MS = 10 * 60_000;
const MAX_ENTRIES = 10_000;
const BLOCKED_MESSAGE = '접속 시도가 너무 많습니다. 10분 뒤에 다시 시도하세요.';
const ROUTE_MS = 120_000; // 마이크 문장의 늦은 의역을 같은 사람들에게 보내는 시간
// PC 앱의 '서버 점검'에 답하는 다리 버전. 업데이트할 때마다 올립니다.
const BRIDGE_VERSION = '14';
const MAX_ALWAYS = 20; // 방과 상관없이 받게 지정할 수 있는 사람 수
// VRChat 방 주소: wrld_…:번호~설정. 실행 링크에 그대로 쓰므로 정해진 글자만 받습니다.
const LOCATION = /^wrld_[0-9a-fA-F-]{1,60}:[A-Za-z0-9_~().:-]{1,300}$/;

const digest = (value) => createHash('sha256').update(value).digest();

function createLimiter({ now = Date.now } = {}) {
  const entries = new Map(); // 주소 -> { count, since, until }
  const expired = (entry) => (entry.until ? now() >= entry.until : now() - entry.since > WINDOW_MS);
  const find = (address) => {
    const entry = entries.get(address);
    if (entry && expired(entry)) {
      entries.delete(address);
      return undefined;
    }
    return entry;
  };
  return {
    blocked: (address) => Boolean(find(address)?.until),
    /** 지금 차단되어 있는 주소 수 (점검 결과에 보여줍니다). */
    blockedCount: () => {
      let count = 0;
      for (const entry of entries.values()) if (entry.until && now() < entry.until) count += 1;
      return count;
    },
    /** 실패를 기록합니다. 이번 실패로 차단되면 true. */
    fail(address) {
      let entry = find(address);
      if (!entry) {
        if (entries.size >= MAX_ENTRIES) entries.delete(entries.keys().next().value);
        entry = { count: 0, since: now(), until: 0 };
        entries.set(address, entry);
      }
      entry.count += 1;
      if (entry.count < MAX_FAILURES || entry.until) return false;
      entry.until = now() + BLOCK_MS;
      return true;
    },
    succeed: (address) => {
      entries.delete(address);
    },
  };
}

const VOICE_LANGS = ['ko', 'zh', 'en'];

/** 참가자 PC가 보낸 마이크 음성. 형식이 틀리면 null. */
function toVoice(message) {
  const { id, speaker, language, audio } = message;
  if (!VOICE_LANGS.includes(language)) return null;
  if (typeof speaker !== 'string' || typeof audio !== 'string') return null;
  const name = speaker.replace(/[\u0000-\u001f\u007f]/g, '').trim().slice(0, 32);
  if (!name) return null;
  const pcm = Buffer.from(audio, 'base64');
  if (pcm.length < MIN_AUDIO || pcm.length > MAX_AUDIO || pcm.length % 2 !== 0) return null;
  return { id: String(id ?? '').slice(0, 64), speaker: name, language, pcm };
}

/**
 * 게임·영상 등 "특정 소스"의 소리(마이크가 아님). source는 PC 앱 사용자가 붙인 이름표이고,
 * 서버는 번역해서 보낸 사람에게만 돌려줄 뿐 다른 사람에게 알리지 않습니다(1단계: 나만 보기).
 * target: 이 PC가 읽고 싶은 번역 언어(없으면 구버전 앱처럼 "반대쪽 하나"로 추론).
 */
function toSourceVoice(message) {
  const { id, source, language, audio, target } = message;
  if (!VOICE_LANGS.includes(language)) return null;
  if (typeof audio !== 'string') return null;
  const name = String(source ?? '').replace(/[\u0000-\u001f\u007f]/g, '').trim().slice(0, 40) || '소스';
  const pcm = Buffer.from(audio, 'base64');
  if (pcm.length < MIN_AUDIO || pcm.length > MAX_AUDIO || pcm.length % 2 !== 0) return null;
  return {
    id: String(id ?? '').slice(0, 64), source: name, language, pcm,
    target: VOICE_LANGS.includes(target) ? target : null,
  };
}

const cleanName = (value) => String(value ?? '').replace(/[\u0000-\u001f\u007f]/g, '').trim().slice(0, 32);

/** PC 앱이 접속할 때 알려 주는 프로필 이름(base64로 담은 UTF-8). 없으면 빈 글자. */
const headerName = (value) => (typeof value === 'string' && value.length <= 200
  ? cleanName(Buffer.from(value, 'base64').toString('utf8'))
  : '');

/** 로그에 보여줄 접속자 표시. 이름을 모르면 종류와 주소로 구분합니다. */
const labelOf = (socket) => socket.name
  || (socket.receiverOnly ? `이름 없는 PC (${socket.ip})` : `번역 기기 (${socket.ip})`);

/**
 * 앱 사용자가 알려 준 닉네임과 VRChat 방. 방은 앱이 계산한 해시라 서버는 어느 방인지 알 수 없습니다.
 * focus는 마이크 번역만 받겠다는 뜻입니다. 형식이 틀리면 null.
 *
 * always(옛 PC 앱이 보내는 "지정 사용자에게 항상 전달" 목록)는 받아서 저장만 하고 더 이상
 * 쓰지 않습니다 — 같은 인스턴스가 아닌 사람에게 마이크 번역이 새어 나가지 않도록(사생활 보호),
 * audienceOf는 이제 같은 방인지만 봅니다.
 *
 * broadcastAll은 디스코드 봇을 못 쓰는 환경(예: 중국의 KOOK 등)에서 PC 마이크를 봇 대신 쓰는
 * 용도로, VRChat 방이 없어도 나만 보지 않고 접속한 모두에게 마이크 번역을 보내 달라는 뜻입니다.
 * 접속 비밀번호로 이미 걸러진 소수만 쓰는 서버를 전제로 사용자가 직접 켜는 옵션이라, 방 기반
 * 사생활 보호 규칙보다 우선합니다(audienceOf 참고).
 */
function toPresence(message) {
  const { name, room, always, focus, invite, broadcastAll } = message;
  if (typeof name !== 'string' || typeof room !== 'string' || !/^[0-9a-f]{0,64}$/.test(room)) return null;
  return {
    name: cleanName(name),
    room,
    always: toNames(always),
    focus: focus === true,
    invite: toInvite(invite),
    broadcastAll: broadcastAll === true,
  };
}

const toNames = (list) => new Set(
  Array.isArray(list) ? list.slice(0, MAX_ALWAYS).map(cleanName).filter(Boolean) : [],
);

/** 입장을 허용한 친구에게 알려 줄 내 방. 형식이 틀리거나 받을 사람이 없으면 null. */
function toInvite(invite) {
  if (!invite || typeof invite.location !== 'string' || !LOCATION.test(invite.location)) return null;
  const to = toNames(invite.to);
  if (!to.size) return null;
  const world = String(invite.world ?? '').replace(/[\u0000-\u001f\u007f]/g, '').trim().slice(0, 80);
  return { location: invite.location, world, to };
}

/**
 * 자막 서버를 켭니다.
 * translate({ speaker, text, lang, onLate }) 는 번역을 맡은 기기에 문장을 보내고 번역문을 돌려줍니다.
 * 맡을 기기가 없거나 시간 안에 답이 없으면 null 입니다. 이때는 봇의 기존 번역을 쓰면 됩니다.
 *
 * PC 앱의 마이크 음성을 받으려면 transcribe를 줍니다.
 *   transcribe(pcm, language) -> { text, translation }
 *   pcm은 16kHz 모노 16비트 Buffer, language는 'zh' 또는 'ko'. translation은 기기가 번역하지 못할 때 씁니다.
 */
/**
 * PC 앱의 새 버전 정보를 읽습니다. updateDir에 app-update.json과 app-update.exe를
 * 함께 넣어 두면 그 내용을 알려 줍니다. 파일이 없거나 형식이 틀리면 null (새 버전 없음과 같습니다).
 * 매번 새로 읽어, 봇을 다시 켜지 않아도 파일을 바꾸면 바로 반영됩니다.
 */
function readAppUpdate(updateDir) {
  try {
    const infoPath = path.join(updateDir, 'app-update.json');
    const exePath = path.join(updateDir, 'app-update.exe');
    if (!fs.existsSync(infoPath) || !fs.existsSync(exePath)) return null;
    const info = JSON.parse(fs.readFileSync(infoPath, 'utf8'));
    if (typeof info?.version !== 'string' || !/^[0-9]{1,6}$/.test(info.version)) return null;
    return { version: info.version, notes: String(info.notes ?? '').replace(/[\u0000-\u001f\u007f]/g, '').slice(0, 1000), exePath };
  } catch {
    return null;
  }
}

function startCaptionBridge({
  port = 8765, password, timeoutMs = 4_000, zhKoHost = '', receivers = [],
  transcribe, limiter = createLimiter(), updateDir = '.', adminKey = '',
  sourceDir = __dirname, translateSource,
  // 마이크(handleVoice)에서 번역 기기가 답하지 않을 때 PC 로컬 모델을 써 보는 함수(맥락 포함),
  // 그것도 안 되면 쓰는 구글 번역, 그리고 마이크 대화 한 마디가 끝날 때마다 부르는 대화 기록
  // 함수. 셋 다 index.js가 넘겨줍니다.
  translateLocal = null, translateGoogle = null, logMicTurn = null,
  // 번역 기기(아이폰 앱 등)가 보낸 글을 방에 알리기 전에 용어집으로 보정합니다(없으면 그대로).
  fixTranslation = (original, text) => text,
  // 통화방 음소거·전용 목록 진단(adminVoiceStatus)에 쓰는, index.js가 넘겨주는 조회 함수.
  voiceStatus = null,
  // 오류 로그·UI 사용 로그 파일 경로들(index.js가 넘겨줌). adminReadLog의 message.log로 고릅니다.
  // 예: { error: '...bot-error.log', ui: '...ui-events.log' }
  logPaths = {},
  // adminRestartBot: WS 서버를 닫은 뒤(포트를 풀고 나서) 이 함수를 불러 "봇만" 다시 켭니다.
  restartBot = null,
  // 20MB씩 보관되는 대화 기록 파일들이 있는 폴더. adminListArchives가 이 안의 파일 목록을 봅니다.
  conversationLogDir = null,
}) {
  if (!/^[\x21-\x7e]{6,}$/.test(password ?? '')) {
    throw new Error('APP_PASSWORD는 영문, 숫자, 기호로 6자 이상이어야 합니다.');
  }
  const server = new WebSocketServer({ port, maxPayload: Math.max(MAX_VOICE_BYTES, MAX_UPDATE_BYTES) });
  const startedAt = Date.now();
  const clients = new Set();
  const waiting = new Map();
  const late = new Map(); // 첫 답 이후(또는 시간 초과 후)에 오는 답을 받는 핸들러
  const routes = new Map(); // 마이크 문장의 요청 id -> 번역을 받을 접속인지 판단하는 함수
  let unauthenticated = 0;
  let nextClientId = 1; // 관리자 화면(접속자 목록·끊기)에서만 쓰는 번호

  // 버튼 클릭 등 UI 사용 흔적만 가볍게 쌓아 둡니다(음성·채팅 내용은 전혀 안 담음). 나중에
  // adminReadLog({log:'ui'})로 원격에서 읽어 어떤 기능을 자주/안 쓰는지 참고하는 용도입니다.
  const UI_LOG_MAX_BYTES = 1_000_000;
  function appendUiLog(line) {
    const uiPath = logPaths.ui;
    if (!uiPath) return;
    try {
      if (fs.existsSync(uiPath) && fs.statSync(uiPath).size > UI_LOG_MAX_BYTES) {
        const kept = fs.readFileSync(uiPath, 'utf8').slice(-Math.floor(UI_LOG_MAX_BYTES / 2));
        fs.writeFileSync(uiPath, kept);
      }
      fs.appendFileSync(uiPath, `[${new Date().toISOString()}] ${line}\n`);
    } catch { /* 기록이 실패해도 번역 기능에는 영향 없게 조용히 넘어갑니다 */ }
  }
  const send = (socket, message) => {
    if (socket.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message));
  };
  const broadcast = (message, except, audience) => {
    for (const socket of clients) {
      if (socket !== except && (!audience || audience(socket))) send(socket, message);
    }
  };

  // 같은 방에 있는 앱 사용자들의 닉네임을 각자에게 알려 줍니다.
  function publishMembers() {
    const present = [...clients].filter((s) => s.presence);
    for (const socket of present) {
      const { room } = socket.presence;
      const users = room
        ? present.filter((o) => o.presence.room === room && o.presence.name).map((o) => o.presence.name)
        : [];
      send(socket, { type: 'members', users });
      // 나에게 입장을 허용한 친구들의 지금 방
      const rooms = present
        .filter((o) => o !== socket && o.presence.invite && socket.name && o.presence.invite.to.has(socket.name))
        .map((o) => ({ name: o.name, world: o.presence.invite.world, location: o.presence.invite.location }));
      send(socket, { type: 'friendRooms', rooms });
    }
  }

  // PC 앱의 '서버 점검' 요청에 답할 내용. 비밀번호나 주소 같은 민감한 값은 담지 않습니다.
  function buildHealth() {
    const list = [...clients];
    const translators = list.filter((s) => !s.receiverOnly && !receivers.includes(s.ip));
    return {
      type: 'health',
      version: BRIDGE_VERSION,
      uptimeSeconds: Math.floor((Date.now() - startedAt) / 1000),
      clients: list.length,
      receivers: list.filter((s) => s.receiverOnly).length,
      translators: translators.length,
      voiceSupported: Boolean(transcribe),
      roomsSupported: true,
      invitesSupported: true,
      blockedAddresses: limiter.blockedCount ? limiter.blockedCount() : 0,
    };
  }

  // 마이크로 한 말을 누가 볼지: 같은 VRChat 방(인스턴스)에 있는 사용자와 말한 본인만 봅니다.
  // VRC 모드가 아니거나(방을 알려 주지 않음) 방을 나간 사람의 말은 본인에게만 가고,
  // 다른 사람에게는 새어 나가지 않습니다 — 단, broadcastAll을 켠 사람은 예외로 모두에게 갑니다
  // (디스코드 봇 대신 쓰는 용도로, 소수 전용 서버를 전제로 사용자가 직접 켠 경우입니다).
  function audienceOf(speaker) {
    if (speaker.presence?.broadcastAll) return () => true;
    const room = speaker.presence?.room;
    if (!room) return (socket) => socket === speaker;
    return (socket) => socket === speaker || socket.presence?.room === room;
  }

  // 집중 모드인 PC에는 앱의 마이크 번역만 보냅니다. (디스코드 통화와 직접 입력은 제외)
  const notFocused = (socket) => !socket.presence?.focus;
  const matches = (value) => timingSafeEqual(digest(String(value ?? '')), digest(password));
  // 관리자 키를 아예 설정하지 않았으면(빈 값) 업데이트 올리기 기능 자체를 끕니다.
  const matchesAdmin = (value) => Boolean(adminKey) && timingSafeEqual(digest(String(value ?? '')), digest(adminKey));
  const refuse = (socket, reason) => {
    send(socket, { type: 'error', message: reason });
    socket.close(1008);
  };

  function handleTranslation(socket, message) {
    const { ref, id, speaker, original, text, direction, forward } = message;
    if (typeof original !== 'string' || typeof text !== 'string') return;
    // 번역 기기(아이폰 앱 등)가 보낸 글은 여기서만 방에 퍼지므로, 용어집 보정을 안 거치면
    // 다른 사람에게는 틀린 그대로 나갈 수 있어 미리 한 번 고쳐 둡니다.
    const srcLang = direction === 'zh-ko' ? 'zh' : direction === 'ko-zh' ? 'ko' : null;
    const fixed = srcLang ? fixTranslation(original, text, srcLang) : text;
    if (typeof ref === 'string') {
      if (waiting.has(ref)) waiting.get(ref)(fixed); // 첫 답(애플 번역)을 바로 전달
      else late.get(ref)?.(fixed); // 늦게 온 답(의역본 등)은 나중에 수정용으로 전달
    }
    if (forward === false) return;
    broadcast(
      { type: 'translation', id: String(id ?? ''), speaker: typeof speaker === 'string' ? speaker : null, original, text: fixed, direction },
      socket,
      (typeof ref === 'string' && routes.get(ref)) || notFocused,
    );
  }

  async function handleVoice(socket, voice, pending) {
    const answer = (result) => send(socket, { type: 'heard', id: voice.id, ...result });
    if (!transcribe) return answer({ error: 'unsupported' });
    if (pending.count >= MAX_WAITING) return answer({ error: 'busy' });
    pending.count += 1;
    // 말한 시점의 방을 기준으로 합니다.
    const audience = audienceOf(socket);
    const room = socket.presence?.room || null;
    try {
      const result = await transcribe(voice.pcm, voice.language);
      const text = result?.text || '';
      answer({ text });
      if (!text) return;
      console.log(`[마이크] ${voice.speaker}: ${text}`);
      // 언어가 셋이 되면서 "반대쪽 하나"가 아니라 "나 말고 또 뭐가 있는지"가 대상입니다. 듣는
      // 사람마다 읽고 싶은 언어가 다를 수 있어(디스코드 listen()과 같은 생각), 나머지 언어마다
      // 따로 번역해서 각자 다른 direction으로 방송합니다 — PC 앱은 자기 설정과 맞는 것만 보여줍니다.
      // 대상 언어마다 순서대로 기다리면 두 배로 늦어지므로, 동시에 진행합니다(await Promise.all).
      await Promise.all(VOICE_LANGS.filter((l) => l !== voice.language).map(async (target) => {
        const fromDevice = await translate({ speaker: voice.speaker, text, lang: voice.language, target, audience });
        let translation = fromDevice;
        let engine = fromDevice ? '아이폰 앱' : null;
        // 기기가 답하지 않으면(또는 이 언어 조합을 아예 모르면) PC 로컬 모델을 먼저 써 보고
        // (직전 맥락 포함), 그것도 안 되면 구글 번역으로 내려갑니다.
        if (!translation && translateLocal) {
          translation = await translateLocal(text, voice.language, target, room, voice.speaker).catch(() => null);
          if (translation) engine = 'PC 모델';
        }
        if (!translation && translateGoogle) {
          const g = await translateGoogle(text, voice.language, target).catch(() => null);
          if (g && g.translation) { translation = g.translation; engine = engine || g.engine || null; }
        }
        if (logMicTurn) {
          logMicTurn({
            room, speaker: voice.speaker, lang: voice.language, original: text, translation, engine,
          });
        }
        // 번역을 맡은 기기가 답했으면 handleTranslation이 이미 방에 알렸으므로, 봇이 직접 고른
        // 번역(로컬 모델·구글)일 때만 여기서 한 번 더 보냅니다.
        if (fromDevice === null && translation) {
          broadcast({
            type: 'translation',
            id: `mic-${randomUUID()}`,
            speaker: voice.speaker,
            original: text,
            text: translation,
            direction: `${voice.language}-${target}`,
          }, undefined, audience);
        }
      }));
    } catch (error) {
      console.error('[자막] 마이크 음성 처리 실패:', error.message);
      answer({ error: 'failed' });
    } finally {
      pending.count -= 1;
    }
  }

  /**
   * 게임·영상 등 "소스"의 소리를 인식·번역해서, 보낸 사람에게만 돌려줍니다(1단계: 나만 보기,
   * 방이나 다른 사람과는 상관없이 늘 쓸 수 있습니다). translateSource가 없으면(이 기능을 쓰는
   * index.js로 안 바꿨으면) 지원하지 않음으로 답합니다.
   */
  async function handleSourceVoice(socket, source, pending) {
    const answer = (result) => send(socket, { type: 'sourceTranslation', id: source.id, source: source.source, ...result });
    if (!translateSource) return answer({ error: 'unsupported' });
    if (pending.count >= MAX_WAITING) return answer({ error: 'busy' });
    pending.count += 1;
    try {
      const result = await translateSource(source.pcm, source.language, source.source, source.target);
      answer({ original: result?.text || '', text: result?.translation || null, engine: result?.engine || null });
    } catch (error) {
      console.error('[자막] 소스 번역 실패:', error.message);
      answer({ error: 'failed' });
    } finally {
      pending.count -= 1;
    }
  }

  server.on('connection', (socket, request) => {
    socket.on('error', (error) => console.warn('[자막] 연결 오류:', error.message));
    const address = String(request.socket.remoteAddress || '').replace(/^::ffff:/, '');
    // 비밀번호를 여러 번 틀린 곳은 맞는 비밀번호라도 잠시 받지 않습니다.
    if (limiter.blocked(address)) {
      refuse(socket, BLOCKED_MESSAGE);
      return;
    }
    if (unauthenticated >= MAX_UNAUTHENTICATED) {
      socket.close(1013);
      return;
    }
    unauthenticated += 1;
    let decided = false;
    let timer = null;
    const pending = { count: 0 };
    const decide = () => {
      if (decided) return false;
      decided = true;
      unauthenticated -= 1;
      clearTimeout(timer);
      return true;
    };
    const authenticate = (given) => {
      if (!decide()) return;
      if (limiter.blocked(address)) {
        refuse(socket, BLOCKED_MESSAGE);
        return;
      }
      if (!matches(given)) {
        if (limiter.fail(address)) console.warn(`[자막] 비밀번호 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        refuse(socket, '비밀번호가 맞지 않습니다.');
        return;
      }
      limiter.succeed(address);
      socket.ip = address;
      socket.adminId = nextClientId++; // 관리자 화면에서 "이 접속"을 가리킬 때만 씁니다.
      // 화면 표시 전용 PC 앱은 접속할 때 알려 줍니다. 번역 요청을 보내지 않습니다.
      socket.receiverOnly = request.headers['x-app-role'] === 'receiver';
      socket.name = headerName(request.headers['x-app-name']);
      clients.add(socket);
      console.log(`[자막] 접속됨 ${labelOf(socket)} (현재 ${clients.size}개)`);
      const update = readAppUpdate(updateDir);
      send(socket, {
        type: 'hello', voice: Boolean(transcribe), rooms: true, invites: true, health: true,
        sourceTranslation: Boolean(translateSource),
        ...(update ? { latestVersion: update.version } : {}),
      });
    };
    // 새 버전 파일을 원격으로 올립니다. 접속 비밀번호와는 완전히 별개로, 관리자 키만으로
    // 인증합니다 — 그래서 접속 비밀번호를 몰라도(또는 아직 입력하기 전에도) 쓸 수 있습니다.
    const handlePushUpdate = (message) => {
      // 접속 비밀번호 인증 전(헤더 없이 접속한 경우)인지 기억해 둡니다 — 이 경우는 요청 하나만
      // 처리하고 바로 접속을 닫아, 비밀번호 실패 때처럼 접속을 길게 열어 두지 않습니다.
      const preAuth = !clients.has(socket);
      if (preAuth) decide();
      let response;
      if (!adminKey) {
        response = { error: 'disabled' };
      } else if (limiter.blocked(address)) {
        response = { error: 'blocked' };
      } else if (!matchesAdmin(message.adminKey)) {
        if (limiter.fail(address)) console.warn(`[자막] 관리자 키 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        response = { error: 'unauthorized' };
      } else if (typeof message.version !== 'string' || !/^[0-9]{1,6}$/.test(message.version)
        || typeof message.data !== 'string') {
        response = { error: 'invalid' };
      } else {
        try {
          const bytes = Buffer.from(message.data, 'base64');
          if (bytes.length < 1024 || bytes.length > MAX_UPDATE_BYTES) throw new Error('size');
          limiter.succeed(address);
          fs.mkdirSync(updateDir, { recursive: true });
          fs.writeFileSync(path.join(updateDir, 'app-update.exe'), bytes);
          fs.writeFileSync(path.join(updateDir, 'app-update.json'), JSON.stringify({
            version: message.version,
            notes: String(message.notes ?? '').replace(/[\u0000-\u001f\u007f]/g, '').slice(0, 1000),
          }));
          console.log(`[자막] 관리자가 앱 업데이트 파일을 올림 (버전 ${message.version}, ${bytes.length}바이트)`);
          response = { ok: true };
        } catch (error) {
          console.error('[자막] 업데이트 파일 저장 실패:', error.message);
          response = { error: 'write-failed' };
        }
      }
      send(socket, { type: 'pushUpdate', ...response });
      if (preAuth) socket.close(1000);
    };
    // 봇 자신의 소스 파일을 원격으로 올립니다(BOT_SOURCE_FILES 목록만). pushUpdate와 같은
    // 관리자 키로만 인증하며, 같은 이유로 비밀번호 없는 접속도 받고 응답 후 바로 닫습니다.
    // .env·package.json·package-lock.json·node_modules는 BOT_SOURCE_FILES에 없어 아무리
    // 요청해도 바뀌지 않습니다. 디스크에만 쓰고, 이미 떠 있는 봇 프로세스는 다시 켜야 새 코드를
    // 읽습니다(자동 재시작 없음).
    const handlePushBotSource = (message) => {
      const preAuth = !clients.has(socket);
      if (preAuth) decide();
      let response;
      if (!adminKey) {
        response = { error: 'disabled' };
      } else if (limiter.blocked(address)) {
        response = { error: 'blocked' };
      } else if (!matchesAdmin(message.adminKey)) {
        if (limiter.fail(address)) console.warn(`[자막] 관리자 키 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        response = { error: 'unauthorized' };
      } else if (typeof message.name !== 'string' || !BOT_SOURCE_FILES.includes(message.name)
        || typeof message.data !== 'string') {
        response = { error: 'invalid', name: message.name };
      } else {
        try {
          const bytes = Buffer.from(message.data, 'base64');
          if (bytes.length < 1 || bytes.length > MAX_SOURCE_BYTES) throw new Error('size');
          limiter.succeed(address);
          fs.mkdirSync(sourceDir, { recursive: true });
          fs.writeFileSync(path.join(sourceDir, message.name), bytes);
          console.log(`[자막] 관리자가 봇 소스 파일을 올림: ${message.name} (${bytes.length}바이트, 봇을 다시 켜야 적용)`);
          response = { ok: true, name: message.name };
        } catch (error) {
          console.error('[자막] 소스 파일 저장 실패:', error.message);
          response = { error: 'write-failed', name: message.name };
        }
      }
      send(socket, { type: 'pushBotSource', ...response });
      if (preAuth) socket.close(1000);
    };
    // 봇 자신의 소스 파일을 원격으로 받아 봅니다(BOT_SOURCE_FILES 목록만). 올리기 전에 지금
    // 내용을 먼저 받아서 보면, 환경마다 다르게 바뀌어 있는 부분을 실수로 덮어쓰지 않을 수 있습니다.
    const handleGetBotSource = (message) => {
      const preAuth = !clients.has(socket);
      if (preAuth) decide();
      let response;
      if (!adminKey) {
        response = { error: 'disabled' };
      } else if (limiter.blocked(address)) {
        response = { error: 'blocked' };
      } else if (!matchesAdmin(message.adminKey)) {
        if (limiter.fail(address)) console.warn(`[자막] 관리자 키 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        response = { error: 'unauthorized' };
      } else if (typeof message.name !== 'string' || !BOT_SOURCE_FILES.includes(message.name)) {
        response = { error: 'invalid', name: message.name };
      } else {
        try {
          limiter.succeed(address);
          const data = fs.readFileSync(path.join(sourceDir, message.name)).toString('base64');
          response = { ok: true, name: message.name, data };
        } catch (error) {
          response = { error: 'read-failed', name: message.name };
        }
      }
      send(socket, { type: 'getBotSource', ...response });
      if (preAuth) socket.close(1000);
    };
    // 관리자 화면(관리 창)에서 지금 접속한 사람 목록을 봅니다. 비밀번호나 IP는 그대로 보여 주지만
    // (관리자만 보는 화면이라 괜찮습니다), 방 해시처럼 서버도 모르는 값은 있는지 여부만 알려줍니다.
    const handleAdminListClients = (message) => {
      const preAuth = !clients.has(socket);
      if (preAuth) decide();
      let response;
      if (!adminKey) {
        response = { error: 'disabled' };
      } else if (limiter.blocked(address)) {
        response = { error: 'blocked' };
      } else if (!matchesAdmin(message.adminKey)) {
        if (limiter.fail(address)) console.warn(`[자막] 관리자 키 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        response = { error: 'unauthorized' };
      } else {
        limiter.succeed(address);
        const list = [...clients].map((c) => ({
          id: c.adminId,
          name: c.name || null,
          ip: c.ip,
          role: c.receiverOnly ? 'receiver' : 'translator',
          inRoom: Boolean(c.presence && c.presence.room),
        }));
        response = { ok: true, clients: list };
      }
      send(socket, { type: 'adminClients', ...response });
      if (preAuth) socket.close(1000);
    };
    // 통화방 음성이 특정 사람만 안 잡힐 때 진단용: 음소거·전용 목록 상태를 그대로 보여 줍니다
    // (voiceStatus는 index.js가 넘겨주는 함수이며, 없으면 지원 안 함으로 답합니다).
    const handleAdminVoiceStatus = (message) => {
      const preAuth = !clients.has(socket);
      if (preAuth) decide();
      let response;
      if (!adminKey) {
        response = { error: 'disabled' };
      } else if (limiter.blocked(address)) {
        response = { error: 'blocked' };
      } else if (!matchesAdmin(message.adminKey)) {
        if (limiter.fail(address)) console.warn(`[자막] 관리자 키 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        response = { error: 'unauthorized' };
      } else if (!voiceStatus) {
        limiter.succeed(address);
        response = { error: 'unsupported' };
      } else {
        limiter.succeed(address);
        try {
          response = { ok: true, guilds: voiceStatus() };
        } catch (error) {
          response = { error: 'failed', message: error.message };
        }
      }
      send(socket, { type: 'adminVoiceStatus', ...response });
      if (preAuth) socket.close(1000);
    };
    // 관리자 화면에서 특정 접속을 강제로 끊습니다(비밀번호를 모르는 사람이 들어와 있을 때 등).
    const handleAdminKick = (message) => {
      const preAuth = !clients.has(socket);
      if (preAuth) decide();
      let response;
      if (!adminKey) {
        response = { error: 'disabled' };
      } else if (limiter.blocked(address)) {
        response = { error: 'blocked' };
      } else if (!matchesAdmin(message.adminKey)) {
        if (limiter.fail(address)) console.warn(`[자막] 관리자 키 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        response = { error: 'unauthorized' };
      } else {
        limiter.succeed(address);
        const target = [...clients].find((c) => c.adminId === message.id);
        if (target) {
          console.log(`[자막] 관리자가 접속을 끊음: ${labelOf(target)}`);
          send(target, { type: 'kicked', message: '관리자가 연결을 끊었습니다.' });
          target.close(1000);
          response = { ok: true };
        } else {
          response = { error: 'not-found' };
        }
      }
      send(socket, { type: 'adminKick', ...response });
      if (preAuth) socket.close(1000);
    };
    // 오류 로그 또는 UI 사용 로그(logPaths.error / logPaths.ui)의 뒷부분을 원격에서 읽습니다.
    // message.log로 어느 쪽인지 고릅니다(기본 'error'). 재시작이 왜 안 먹혔는지, 어떤 버튼을
    // 자주/안 쓰는지 등을 관리자가 직접 파일에 접속하지 않고도 확인할 수 있게 합니다.
    const handleAdminReadLog = (message) => {
      const preAuth = !clients.has(socket);
      if (preAuth) decide();
      let response;
      const maxBytes = Math.min(Math.max(Number(message.maxBytes) || 20_000, 1_000), 200_000);
      const which = typeof message.log === 'string' ? message.log : 'error';
      // conversation + file: 지금 쓰는 중인 파일 말고, 20MB 채워 보관된 예전 파일 하나를 고릅니다.
      // 경로 탈출 방지로 디렉터리 구분자 없는 파일명인지만 봅니다(adminListArchives가 주는 이름 그대로 써야 함).
      const logPath = which === 'conversation' && typeof message.file === 'string'
        && conversationLogDir && !message.file.includes('/') && !message.file.includes('\\')
        ? path.join(conversationLogDir, message.file)
        : logPaths[which];
      if (!adminKey) {
        response = { error: 'disabled' };
      } else if (limiter.blocked(address)) {
        response = { error: 'blocked' };
      } else if (!matchesAdmin(message.adminKey)) {
        if (limiter.fail(address)) console.warn(`[자막] 관리자 키 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        response = { error: 'unauthorized' };
      } else if (!logPath) {
        response = { error: 'disabled' };
      } else {
        limiter.succeed(address);
        try {
          if (!fs.existsSync(logPath)) {
            response = { ok: true, text: '' };
          } else {
            const size = fs.statSync(logPath).size;
            const start = Math.max(0, size - maxBytes);
            const fd = fs.openSync(logPath, 'r');
            const buffer = Buffer.alloc(size - start);
            fs.readSync(fd, buffer, 0, buffer.length, start);
            fs.closeSync(fd);
            response = { ok: true, text: buffer.toString('utf8'), truncated: start > 0 };
          }
        } catch (error) {
          response = { error: 'read-failed', message: error.message };
        }
      }
      send(socket, { type: 'adminReadLog', ...response });
      if (preAuth) socket.close(1000);
    };
    // 20MB씩 채워져 보관된 대화 기록 파일 목록(이름+크기)을 봅니다. adminReadLog에
    // {log:'conversation', file:'<이름>'}로 넘겨 실제 내용을 읽습니다.
    const handleAdminListArchives = (message) => {
      const preAuth = !clients.has(socket);
      if (preAuth) decide();
      let response;
      if (!adminKey) {
        response = { error: 'disabled' };
      } else if (limiter.blocked(address)) {
        response = { error: 'blocked' };
      } else if (!matchesAdmin(message.adminKey)) {
        if (limiter.fail(address)) console.warn(`[자막] 관리자 키 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        response = { error: 'unauthorized' };
      } else if (!conversationLogDir) {
        response = { error: 'disabled' };
      } else {
        limiter.succeed(address);
        try {
          const names = fs.existsSync(conversationLogDir)
            ? fs.readdirSync(conversationLogDir).filter((n) => n !== 'current.jsonl')
            : [];
          const files = names.map((name) => {
            const size = fs.statSync(path.join(conversationLogDir, name)).size;
            return { name, size };
          });
          response = { ok: true, files };
        } catch (error) {
          response = { error: 'read-failed', message: error.message };
        }
      }
      send(socket, { type: 'adminListArchives', ...response });
      if (preAuth) socket.close(1000);
    };
    // 관리자가 원격으로 이 PC를 재부팅합니다. 켜진 뒤 자동으로 로그인되고 봇이 다시 떠야
    // 의미가 있으므로, Windows 자동 로그인(패스워드는 직접 설정)과 시작프로그램 등록을
    // 같이 해 둬야 합니다. 되돌릴 수 없는 동작이라 바로 실행하지 않고 지연 후 재부팅합니다.
    const handleAdminReboot = (message) => {
      const preAuth = !clients.has(socket);
      if (preAuth) decide();
      let response;
      const delaySeconds = Math.min(Math.max(Number(message.delaySeconds) || 10, 5), 120);
      if (!adminKey) {
        response = { error: 'disabled' };
      } else if (limiter.blocked(address)) {
        response = { error: 'blocked' };
      } else if (!matchesAdmin(message.adminKey)) {
        if (limiter.fail(address)) console.warn(`[자막] 관리자 키 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        response = { error: 'unauthorized' };
      } else if (process.platform !== 'win32') {
        response = { error: 'unsupported' };
      } else {
        limiter.succeed(address);
        console.warn(`[자막] 관리자가 PC 재부팅을 요청함 (${delaySeconds}초 후)`);
        exec(`shutdown /r /t ${delaySeconds} /c "원격 관리자 요청으로 재부팅합니다"`, (error) => {
          if (error) console.error('[자막] 재부팅 명령 실패:', error.message);
        });
        response = { ok: true, delaySeconds };
      }
      send(socket, { type: 'adminReboot', ...response });
      if (preAuth) socket.close(1000);
    };
    // 관리자가 원격으로 "봇만" 다시 켭니다(PC 재부팅 없이). 응답을 먼저 보낸 뒤, WS 서버를
    // 완전히 닫아 포트를 풀고 나서야 restartBot을 불러 새 프로세스를 띄웁니다 — 이전 프로세스가
    // 안 죽은 채로 새 프로세스가 포트 경합을 일으키는 일(이번에 찾은 문제)을 막기 위해서입니다.
    const handleAdminRestartBot = (message) => {
      const preAuth = !clients.has(socket);
      if (preAuth) decide();
      let response;
      if (!adminKey) {
        response = { error: 'disabled' };
      } else if (limiter.blocked(address)) {
        response = { error: 'blocked' };
      } else if (!matchesAdmin(message.adminKey)) {
        if (limiter.fail(address)) console.warn(`[자막] 관리자 키 실패가 반복되어 10분 동안 차단합니다: ${address}`);
        response = { error: 'unauthorized' };
      } else if (!restartBot) {
        response = { error: 'unsupported' };
      } else {
        limiter.succeed(address);
        console.warn('[자막] 관리자가 봇 재시작을 요청함');
        response = { ok: true };
      }
      send(socket, { type: 'adminRestartBot', ...response });
      if (preAuth) socket.close(1000);
      if (response.ok) {
        // 응답이 먼저 나가도록 살짝 기다린 뒤, 서버를 닫아 포트를 풀고 나서 재시작합니다.
        // ws의 server.close()는 열려 있는 접속이 다 끊길 때까지 콜백을 안 불러서(실제로 겪은 문제:
        // 음성 접속이 계속 붙어 있으면 재시작이 몇십 분씩 멈춤), 먼저 모든 접속을 강제로 끊습니다.
        setTimeout(() => {
          for (const c of clients) { try { c.terminate(); } catch { /* 이미 끊긴 접속 */ } }
          server.close(() => restartBot());
        }, 200);
      }
    };
    socket.on('message', (data) => {
      let message;
      try { message = JSON.parse(data.toString()); } catch { return; }
      if (!clients.has(socket)) {
        if (message?.type === 'auth' && data.length <= MAX_LOGIN_BYTES) authenticate(message.password);
        else if (message?.type === 'pushUpdate' && data.length <= MAX_UPDATE_BYTES) handlePushUpdate(message);
        else if (message?.type === 'pushBotSource' && data.length <= MAX_SOURCE_BYTES) handlePushBotSource(message);
        else if (message?.type === 'getBotSource' && data.length <= MAX_LOGIN_BYTES) handleGetBotSource(message);
        else if (message?.type === 'adminListClients' && data.length <= MAX_LOGIN_BYTES) handleAdminListClients(message);
        else if (message?.type === 'adminKick' && data.length <= MAX_LOGIN_BYTES) handleAdminKick(message);
        else if (message?.type === 'adminVoiceStatus' && data.length <= MAX_LOGIN_BYTES) handleAdminVoiceStatus(message);
        else if (message?.type === 'adminReadLog' && data.length <= MAX_LOGIN_BYTES) handleAdminReadLog(message);
        else if (message?.type === 'adminListArchives' && data.length <= MAX_LOGIN_BYTES) handleAdminListArchives(message);
        else if (message?.type === 'adminReboot' && data.length <= MAX_LOGIN_BYTES) handleAdminReboot(message);
        else if (message?.type === 'adminRestartBot' && data.length <= MAX_LOGIN_BYTES) handleAdminRestartBot(message);
        else if (data.length > MAX_LOGIN_BYTES) socket.terminate();
        return;
      }
      if (message?.type === 'voice') {
        const voice = toVoice(message);
        if (voice) handleVoice(socket, voice, pending);
      } else if (message?.type === 'sourceVoice' && data.length <= MAX_VOICE_BYTES) {
        const source = toSourceVoice(message);
        if (source) handleSourceVoice(socket, source, pending);
      } else if (message?.type === 'translation' && data.length <= MAX_MESSAGE_BYTES) {
        handleTranslation(socket, message);
      } else if (message?.type === 'presence' && data.length <= MAX_MESSAGE_BYTES) {
        const presence = toPresence(message);
        if (!presence) return;
        if (presence.name && presence.name !== socket.name) {
          console.log(`[자막] 이름 확인 ${labelOf(socket)} → ${presence.name}`);
          socket.name = presence.name;
        }
        socket.presence = presence;
        publishMembers();
      } else if (message?.type === 'uiEvent' && data.length <= MAX_LOGIN_BYTES) {
        if (typeof message.name === 'string' && message.name.length > 0 && message.name.length <= 100) {
          appendUiLog(`${labelOf(socket)} ${message.name}`);
        }
      } else if (message?.type === 'health') {
        send(socket, buildHealth());
      } else if (message?.type === 'pushUpdate' && data.length <= MAX_UPDATE_BYTES) {
        handlePushUpdate(message);
      } else if (message?.type === 'pushBotSource' && data.length <= MAX_SOURCE_BYTES) {
        handlePushBotSource(message);
      } else if (message?.type === 'getBotSource' && data.length <= MAX_LOGIN_BYTES) {
        handleGetBotSource(message);
      } else if (message?.type === 'adminListClients' && data.length <= MAX_LOGIN_BYTES) {
        handleAdminListClients(message);
      } else if (message?.type === 'adminKick' && data.length <= MAX_LOGIN_BYTES) {
        handleAdminKick(message);
      } else if (message?.type === 'adminReadLog' && data.length <= MAX_LOGIN_BYTES) {
        handleAdminReadLog(message);
      } else if (message?.type === 'adminListArchives' && data.length <= MAX_LOGIN_BYTES) {
        handleAdminListArchives(message);
      } else if (message?.type === 'adminReboot' && data.length <= MAX_LOGIN_BYTES) {
        handleAdminReboot(message);
      } else if (message?.type === 'adminRestartBot' && data.length <= MAX_LOGIN_BYTES) {
        handleAdminRestartBot(message);
      } else if (message?.type === 'checkUpdate') {
        // 완전히 다시 연결하지 않고도(환경설정을 열 때 등) 새 버전이 있는지만 가볍게 답합니다.
        const update = readAppUpdate(updateDir);
        send(socket, { type: 'versionInfo', version: update ? update.version : null });
      } else if (message?.type === 'getUpdate') {
        const update = readAppUpdate(updateDir);
        if (!update) {
          send(socket, { type: 'update', error: 'not-found' });
        } else {
          try {
            const data = fs.readFileSync(update.exePath).toString('base64');
            send(socket, { type: 'update', version: update.version, notes: update.notes, data });
            console.log(`[자막] ${labelOf(socket)}에게 앱 업데이트(v${update.version}) 전달`);
          } catch (error) {
            console.error('[자막] 업데이트 파일을 읽지 못함:', error.message);
            send(socket, { type: 'update', error: 'read-failed' });
          }
        }
      }
    });
    socket.on('close', () => {
      decide();
      if (!clients.delete(socket)) return;
      console.log(`[자막] 접속 끊김 ${labelOf(socket)} (현재 ${clients.size}개)`);
      if (socket.presence) publishMembers();
    });
    const header = request.headers['x-app-password'];
    if (header !== undefined) authenticate(header);
    else timer = setTimeout(() => authenticate(null), AUTH_TIMEOUT_MS);
  });

  server.on('listening', () => {
    const addresses = Object.values(networkInterfaces()).flat()
      .filter((item) => item.family === 'IPv4' && !item.internal).map((item) => item.address);
    console.log(`[자막] 아이폰 앱에 입력할 주소: ${addresses.join(' 또는 ') || '확인 실패'} (포트 ${port})`);
  });
  server.on('error', (error) => {
    console.error('[자막] 서버 오류:', error.message);
    if (error.code === 'EADDRINUSE') {
      // 포트를 이미 다른(아마 이전) 프로세스가 쓰고 있는 것입니다. 이대로 조용히 살아 있으면
      // 그 이전 프로세스가 계속 손님을 받고 새로 올린 코드는 하나도 반영되지 않으므로,
      // 바로 죽어서 "재시작이 실패했다"는 게 로그에 뚜렷이 남게 합니다.
      console.error('[자막] 포트가 이미 사용 중입니다. 이전 프로세스가 완전히 종료되지 않았을 수 있습니다. 종료합니다.');
      process.exit(1);
    }
  });

  const ping = setInterval(() => broadcast({ type: 'ping' }), 15_000);

  // 중국어→한국어는 zhKoHost(아이폰) 기기, 한국어→중국어는 그 외 기기(태블릿)가 맡는다.
  // 담당 기기가 접속해 있지 않으면 접속 중인 다른 번역 기기에 보낸다.
  function pickTargets(lang) {
    // 수신기(화면 표시 전용 PC 프로그램)는 번역을 못 하므로 요청 대상에서 뺀다.
    const workers = [...clients].filter((s) => !s.receiverOnly && !receivers.includes(s.ip));
    if (!zhKoHost) return workers;
    const phone = workers.filter((s) => s.ip === zhKoHost);
    const others = workers.filter((s) => s.ip !== zhKoHost);
    const chosen = lang === 'zh' ? phone : others;
    return chosen.length ? chosen : workers;
  }

  // 번역 기기(아이폰 앱 등)는 한중만 알 뿐 영어는 모릅니다 — 둘 중 하나라도 영어면 물어보지
  // 않고 바로 null(PC 로컬 모델·구글로 내려감).
  function translate({ speaker, text, lang, target, onLate, lateMs = 60_000, audience }) {
    const phoneUsable = (lang === 'ko' || lang === 'zh') && (target === undefined || target === 'ko' || target === 'zh');
    const targets = text && phoneUsable ? pickTargets(lang) : [];
    if (!targets.length) return Promise.resolve(null);
    const id = randomUUID();
    if (audience) {
      routes.set(id, audience);
      setTimeout(() => routes.delete(id), ROUTE_MS).unref?.();
    }
    return new Promise((resolve) => {
      if (onLate) {
        late.set(id, onLate);
        setTimeout(() => late.delete(id), lateMs).unref?.();
      }
      const finish = (result) => { clearTimeout(timer); waiting.delete(id); resolve(result); };
      const timer = setTimeout(() => finish(null), timeoutMs);
      waiting.set(id, finish);
      for (const s of targets) send(s, { type: 'caption', id, speaker, text });
    });
  }

  /**
   * 번역을 맡은 기기(아이폰 앱 등)가 아니라, 봇 자신이 고른 번역(구글이나 PC 모델)을 PC 앱들에
   * 바로 알립니다. translate()는 번역 기기가 "답할 때"만 PC 앱에 전달하므로, 기기가 없거나
   * 답하지 않아 봇이 직접 고른 번역은 이 함수로 따로 보내야 PC 앱(수신기 포함)에 보입니다.
   * 집중 모드인 PC는 디스코드 번역과 같은 취급으로 받지 않습니다.
   */
  function sendTranslation({ speaker, original, text, direction }) {
    if (!text) return;
    broadcast({
      type: 'translation', id: `bot-${randomUUID()}`,
      speaker: typeof speaker === 'string' ? speaker : null, original, text, direction,
    }, undefined, notFocused);
  }

  function close() {
    clearInterval(ping);
    for (const socket of server.clients) socket.terminate();
    server.close();
  }

  return { translate, sendTranslation, close };
}

module.exports = { startCaptionBridge, createLimiter };
