// Discord voice-recognition + translation bot (discord.js + @discordjs/voice).
// Voice receive in Node supports Discord's DAVE encryption; speech-to-text runs in stt.py.
require('dotenv').config();
const fs = require('fs');
const os = require('os');
const path = require('path');

// ---- 오류만 모아 두는 로그 파일 (재시작/충돌 진단용) ---------------------
// 평소 흐름(console.log)은 너무 많아 넣지 않고, console.error/warn과 처리되지 않은
// 예외·Promise 거부만 시간과 함께 적어 둡니다. adminReadLog로 원격에서 바로 읽습니다.
// 다른 require보다 먼저 두어, 그 아래 모듈을 불러오다 나는 오류도 잡히게 합니다.
const BOT_LOG_PATH = path.join(__dirname, 'bot-error.log');
const UI_LOG_PATH = path.join(__dirname, 'ui-events.log'); // adminReadLog에 log:'ui'로 읽는 버튼 클릭 등 사용성 로그

// ---- 대화 내용·번역 기록 (번역 품질 분석용) -------------------------------
// 음성 대화 한 건마다 원문+번역을 쌓아 두고, 20MB를 채우면 그 파일을 그대로 보관함으로 옮기고
// 새로 씁니다. 지금 쓰는 중인 파일은 adminReadLog(log:'conversation')로, 보관된 파일들은
// adminListArchives/adminReadLog(log:'conversation', file:'<이름>')로 원격에서 읽습니다.
const CONV_LOG_DIR = path.join(__dirname, 'conversation-logs');
const CONV_LOG_PATH = path.join(CONV_LOG_DIR, 'current.jsonl');
const CONV_LOG_MAX_BYTES = 20 * 1024 * 1024;
function appendConversationLog(entry) {
  try {
    fs.mkdirSync(CONV_LOG_DIR, { recursive: true });
    fs.appendFileSync(CONV_LOG_PATH, JSON.stringify(entry) + '\n');
    if (fs.statSync(CONV_LOG_PATH).size > CONV_LOG_MAX_BYTES) {
      const archiveName = `conv-${new Date().toISOString().replace(/[:.]/g, '-')}.jsonl`;
      fs.renameSync(CONV_LOG_PATH, path.join(CONV_LOG_DIR, archiveName));
      console.warn(`[자막] 대화 기록이 20MB를 채워 보관함으로 옮겼습니다: ${archiveName} (분석 대기)`);
    }
  } catch (e) { console.warn('[자막] 대화 기록 쓰기 실패:', e.message); }
}

// 디스코드 음성채널이 아닌 경로(PC 앱 마이크, 소스 번역)용 직전 대화 맥락. 방(room)이나
// 소스 이름별로 최근 발화 몇 개를 쌓아 두고, PC 로컬 모델에 "생략된 주어 추론용"으로 건네줍니다.
const miscHistory = new Map();
function pushHistory(key, speaker, text) {
  const hist = miscHistory.get(key) || [];
  const prior = hist.slice(-3);
  hist.push({ speaker, text });
  if (hist.length > 4) hist.shift();
  miscHistory.set(key, hist);
  return prior;
}
const BOT_LOG_MAX_BYTES = 1_000_000; // 넘으면 뒤쪽 절반만 남깁니다.
function appendBotLog(line) {
  try {
    if (fs.existsSync(BOT_LOG_PATH) && fs.statSync(BOT_LOG_PATH).size > BOT_LOG_MAX_BYTES) {
      const kept = fs.readFileSync(BOT_LOG_PATH, 'utf8').slice(-Math.floor(BOT_LOG_MAX_BYTES / 2));
      fs.writeFileSync(BOT_LOG_PATH, kept);
    }
    fs.appendFileSync(BOT_LOG_PATH, `[${new Date().toISOString()}] ${line}\n`);
  } catch { /* 로그 적기 자체가 실패해도 봇은 계속 돕니다 */ }
}
const realConsoleError = console.error.bind(console);
const realConsoleWarn = console.warn.bind(console);
console.error = (...args) => { realConsoleError(...args); appendBotLog('ERROR ' + args.map(String).join(' ')); };
console.warn = (...args) => { realConsoleWarn(...args); appendBotLog('WARN  ' + args.map(String).join(' ')); };
process.on('uncaughtException', (error) => {
  appendBotLog('FATAL ' + (error && error.stack ? error.stack : String(error)));
  realConsoleError('[자막] 처리되지 않은 예외:', error);
  process.exit(1);
});
process.on('unhandledRejection', (reason) => {
  appendBotLog('REJECT ' + (reason && reason.stack ? reason.stack : String(reason)));
  realConsoleError('[자막] 처리되지 않은 Promise 거부:', reason);
});

const { spawn } = require('child_process');
const readline = require('readline');
const prism = require('prism-media');
const {
  Client, GatewayIntentBits, PermissionFlagsBits, MessageFlags, ChannelType, EmbedBuilder,
} = require('discord.js');
const {
  joinVoiceChannel, getVoiceConnection, EndBehaviorType, VoiceConnectionStatus, entersState,
} = require('@discordjs/voice');
// 디스코드에 보이는 글(명령어·설정 창·안내·채널 설명)은 ui.js에 있습니다.
const {
  commands, textFor, PUBLIC, READER, channelPresets, setupPanel, autoJoinPanel, profileModal,
} = require('./ui.js');

const TOKEN = process.env.DISCORD_TOKEN;
const SILENCE_MS = 600;

// ---- persistent settings (settings.json) -------------------------------
// { users: { <userId>: { lang: 'ko'|'zh', muted: bool } },
//   guilds: { <guildId>: { koChannel: id|null, zhChannel: id|null, onlyUsers: [ids] } } }
// koChannel receives translations INTO Korean, zhChannel translations INTO Chinese.
const SETTINGS_FILE = path.join(__dirname, 'settings.json');
let settings = { users: {}, guilds: {} };
try {
  // strip a UTF-8 BOM (Windows editors/PowerShell add one) so the file always parses
  settings = { users: {}, guilds: {}, ...JSON.parse(fs.readFileSync(SETTINGS_FILE, 'utf8').replace(/^﻿/, '')) };
} catch (e) { console.error('[settings] could not read settings.json:', e.message); }
const saveSettings = () => fs.writeFile(SETTINGS_FILE, JSON.stringify(settings, null, 2), () => {});
const userCfg = (id) => (settings.users[id] ||= {});
const guildCfg = (id) => (settings.guilds[id] ||= {
  koChannel: null, zhChannel: null, enChannel: null, onlyUsers: [], autoChannels: [],
});
// 길드 채널 설정을 언어 코드로 접근하는 공용 맵. 세 번째(영어) 채널이 추가되면서, 예전처럼
// koChannel/zhChannel을 따로따로 다루던 곳들을 이 맵 하나로 통일합니다.
const LANGS = ['ko', 'zh', 'en'];
function channelsOf(g) {
  return { ko: g.koChannel, zh: g.zhChannel, en: g.enChannel };
}
// Google 번역이 쓰는 언어 코드로 바꿉니다(중국어만 zh-CN으로 다름).
function googleTarget(lang) { return lang === 'zh' ? 'zh-CN' : lang; }

// "왜 이 사람만 번역이 안 되지" 진단용. 음소거된 사람과 길드별 "전용 목록"(onlyUsers, 설정돼
// 있으면 그 목록에 없는 사람은 전부 인식 안 함)을 이름과 함께 보여 줍니다. client는 이 함수가
// 실제로 불릴 때(봇이 다 켜진 뒤)만 쓰이므로, 여기서 먼저 선언해도 괜찮습니다.
function voiceStatus() {
  const resolveName = (id) => {
    for (const guild of client.guilds.cache.values()) {
      const member = guild.members.cache.get(id);
      if (member) return member.displayName;
    }
    return id;
  };
  const guilds = Object.keys(settings.guilds).map((guildId) => {
    const g = settings.guilds[guildId];
    const guild = client.guilds.cache.get(guildId);
    return {
      guildId,
      guildName: guild ? guild.name : null,
      onlyUsers: (g.onlyUsers || []).map((id) => ({ id, name: resolveName(id) })),
    };
  });
  const mutedUsers = Object.keys(settings.users)
    .filter((id) => settings.users[id]?.muted)
    .map((id) => ({ id, name: resolveName(id) }));
  return { guilds, mutedUsers };
}

// ---- auto-delete of posted messages (survives restarts) ----------------
const DELETE_AFTER_MS = Number(process.env.DELETE_AFTER_MIN || 30) * 60_000;
const DELETE_FILE = path.join(__dirname, 'pending-deletes.json');
let toDelete = [];
try { toDelete = JSON.parse(fs.readFileSync(DELETE_FILE, 'utf8')); } catch {}
const saveDeletes = () => fs.writeFile(DELETE_FILE, JSON.stringify(toDelete), () => {});
function scheduleDelete(msg, ms = DELETE_AFTER_MS) {
  if (!msg || ms <= 0) return;
  toDelete.push({ c: msg.channelId, m: msg.id, at: Date.now() + ms });
  saveDeletes();
}
// Short-lived notice: delete after `ms` (timer for accuracy, scheduleDelete as restart-safe backup)
function ephemeralNotice(msg, ms = 10_000) {
  if (!msg) return;
  scheduleDelete(msg, ms);
  setTimeout(() => msg.delete().catch(() => {}), ms);
}
async function sweepDeletes(client) {
  const now = Date.now();
  const due = toDelete.filter((d) => d.at <= now);
  if (!due.length) return;
  toDelete = toDelete.filter((d) => d.at > now);
  for (const d of due) {
    try {
      const ch = await client.channels.fetch(d.c);
      await ch.messages.delete(d.m);
    } catch (e) { /* already deleted / no access: drop it */ }
  }
  saveDeletes();
}
const MIN_SEC = 0.6;

// ---- 게임 용어·밈 용어집(glossary.json) -----------------------------------
// 일반 번역기(구글 등)가 FPS 게임 용어나 최신 밈을 자주 틀리게 옮기는 걸 보정합니다.
// 형식: [{ ko, zh, ko_alt?: [...], zh_alt?: [...], wrong_ko?: [...], wrong_zh?: [...] }]
// - ko/zh: 정확한 대역어. ko_alt/zh_alt: 그 말을 알아보기 위한 다른 표기(사투리·줄임말 등).
// - wrong_ko/wrong_zh: 일반 번역기가 그 말을 흔히 잘못 옮기는 결과(이게 나오면 정답으로 바꿔치기).
// 용어집이 없거나 비어 있어도(처음 배포 시) 아무 영향 없이 그냥 지나갑니다.
const GLOSSARY_FILE = path.join(__dirname, 'glossary.json');
function loadGlossary() {
  try {
    const data = JSON.parse(fs.readFileSync(GLOSSARY_FILE, 'utf8'));
    return Array.isArray(data) ? data : [];
  } catch (e) {
    return [];
  }
}
const GLOSSARY = loadGlossary();
console.log(`[용어집] ${GLOSSARY.length}개 불러옴`);
const saveGlossary = () => fs.writeFile(GLOSSARY_FILE, JSON.stringify(GLOSSARY, null, 2), () => {});

// "불리는 이름"을 용어집에 반영합니다(이노/ino 같은 항목과 같은 모양). 같은 사람이 다시
// 제출하면(재설정) 전에 만든 항목을 덮어쓰고, 전부 빈 칸으로 지우면 항목 자체를 지웁니다.
// keyField/keyValue로 "이 사람 항목"임을 표시해 다음 수정 때 찾습니다(디스코드는 유저ID로,
// PC/폰 앱은 거기 설정된 표시 이름으로 — 둘은 서로 다른 사람일 수 있어 따로 둡니다).
function upsertProfileEntry(keyField, keyValue, names) {
  const existing = GLOSSARY.findIndex((e) => e[keyField] === keyValue);
  const entry = { [keyField]: keyValue };
  for (const l of LANGS) if (names[l]) entry[l] = names[l];
  const hasAny = LANGS.some((l) => entry[l]);
  if (existing >= 0) {
    if (hasAny) GLOSSARY[existing] = entry; else GLOSSARY.splice(existing, 1);
  } else if (hasAny) {
    GLOSSARY.push(entry);
  }
  saveGlossary();
}
const upsertProfileName = (userId, names) => upsertProfileEntry('profileUser', userId, names);
// PC/폰 앱(caption-bridge.cjs)이 profile 메시지로 보내는 것. 디스코드 계정이 없는 사람들이라
// 표시 이름(name)을 키로 씁니다 — 이름을 바꾸면 새 항목이 되니, 그런 경우는 재등록하면 됩니다.
const upsertProfileByName = (name, names) => upsertProfileEntry('profileName', name, names);

// iPhone caption app bridge (starts only when APP_PASSWORD is set in .env)
const { startCaptionBridge } = require('./caption-bridge.cjs');
// Translation model on this PC (Ollama): takes over when the iPhone is unavailable
const { createLocalTranslator, chooseTranslation } = require('./local-translator.js');
// 용어집을 로컬 모델에도 줘서, 번역 프롬프트 자체가 정확한 대역어를 쓰도록 유도합니다
// (사후 바꿔치기인 fixTranslation과 별개로, 문장 전체의 자연스러움까지 더 좋아집니다).
const localTranslator = createLocalTranslator({
  model: process.env.LOCAL_MODEL || 'gemma4:e4b-it-qat', glossary: GLOSSARY,
});
localTranslator.warmUp();

// 관리자가 원격으로 "봇만" 다시 켤 때 씁니다(PC 재부팅과 달리 OS 로그인 과정이 없어 훨씬 빠릅니다).
// caption-bridge.cjs가 WS 서버를 먼저 완전히 닫은 뒤에만 이 함수를 부르므로, 포트가 이미
// 풀려 있는 상태에서 새 프로세스를 띄우고 이 프로세스는 바로 끝냅니다(포트 경합 방지).
function restartBot() {
  try {
    const child = spawn(process.execPath, process.argv.slice(1), {
      cwd: __dirname, detached: true, stdio: 'ignore', env: process.env,
    });
    child.unref();
  } catch (error) {
    console.error('[자막] 봇 재시작(새 프로세스 띄우기) 실패:', error.message);
  }
  process.exit(0);
}

let captionBridge = null;
if (process.env.APP_PASSWORD) {
  try {
    captionBridge = startCaptionBridge({
      port: Number(process.env.WS_PORT || 8765),
      password: process.env.APP_PASSWORD,
      receivers: (process.env.RECEIVER_HOSTS || '').split(',').map((x) => x.trim()).filter(Boolean),
      zhKoHost: (process.env.ZH_KO_HOST || '').trim(), // 중국어→한국어를 맡을 기기(아이폰) IP
      transcribe: transcribeMic, // PC 앱이 보낸 마이크 음성(인식만, 번역은 handleVoice가 대상별로 고름)
      translateLocal: translateMicLocal, // 아이폰 앱이 답 안 할 때 PC 로컬 모델(맥락 포함)
      translateGoogle, // PC 모델도 안 될 때 마지막으로 쓰는 구글 번역(대상 언어별로 직접 부름)
      logMicTurn, // 마이크 대화 한 마디를 대화 기록에 남김
      updateDir: path.join(__dirname, 'app-update'), // 새 PC 앱(app-update.exe, app-update.json)을 넣는 폴더
      // 앱 업데이트 파일을 원격으로 올릴 때 쓰는 키. APP_PASSWORD와 다른 값이어야 하며,
      // .env에 ADMIN_KEY가 없으면 원격 올리기 기능은 꺼져 있습니다.
      adminKey: (process.env.ADMIN_KEY || '').trim(),
      logPaths: { error: BOT_LOG_PATH, ui: UI_LOG_PATH, conversation: CONV_LOG_PATH }, // adminReadLog로 원격에서 읽을 로그들
      conversationLogDir: CONV_LOG_DIR, // adminListArchives가 보관된 대화 기록 목록을 보는 폴더
      restartBot, // adminRestartBot: 서버를 닫은 뒤 이 함수를 불러 "봇만" 다시 켭니다
      translateSource, // 게임·영상 등 "소스"의 소리 번역(PC 앱의 새 기능, 1단계: 나만 보기)
      fixTranslation, // 번역 기기(아이폰 앱)가 보낸 글도 방에 퍼지기 전에 용어집으로 보정
      onProfile: upsertProfileByName, // PC/폰 앱에서 "불리는 이름"을 등록하면 용어집에 반영
      voiceStatus, // "왜 이 사람만 번역이 안 되지" 진단용(음소거·전용 목록 조회)
    });
  } catch (e) { console.error('[자막] 시작 실패:', e.message); }
}

const winPy = path.join(process.env.LOCALAPPDATA || '', 'Programs', 'Python', 'Python312', 'python.exe');
const PYTHON = process.env.PYTHON || (fs.existsSync(winPy) ? winPy : 'python');

// ---- Python STT helper -------------------------------------------------
let nextId = 1;
const pending = new Map();
let sttReady = false;
let sttDevice = '?';
const stt = spawn(PYTHON, ['-u', path.join(__dirname, 'stt.py')], {
  env: { ...process.env, PYTHONIOENCODING: 'utf-8' },
});
stt.stderr.on('data', (d) => {
  const s = d.toString();
  if (!/symlink|warn|HF_|unauthenticated|pkg_resources|setuptools/i.test(s)) process.stderr.write(s);
});
readline.createInterface({ input: stt.stdout }).on('line', (line) => {
  let m; try { m = JSON.parse(line); } catch { return; }
  if (m.ready) { sttReady = true; sttDevice = m.device || '?'; console.log('[stt] model ready', sttDevice); return; }
  const p = pending.get(m.id);
  if (p) { pending.delete(m.id); p(m); }
});
stt.on('exit', (c) => { console.error('[stt] exited', c); process.exit(1); });

function escapeRegExp(s) {
  return s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

const ASCII_TERM = /^[A-Za-z0-9 ]+$/;

/** 말한 내용(sourceText)에 용어집 단어가 있었다면, 그 번역 결과(translation)에서 흔한 오역을
 * 정답으로 바꿔치기합니다. srcLang은 "ko"(한국어로 말함) 또는 "zh"(중국어로 말함).
 *
 * 안전장치(짧은 글자 하나 때문에 엉뚱한 곳이 바뀌는 걸 막음):
 * - 한 글자짜리 표기(ko_alt/zh_alt/wrong_ko/wrong_zh)는 일반 문장에도 흔히 섞여 있어
 *   오치환 위험이 커서 아예 쓰지 않습니다(길이 2 이상만).
 * - "정답 자신"도 후보 목록에 넣어 둡니다(자기 자신으로 바꾸는 것, 즉 안 바꾸는 효과).
 *   길이가 같을 때 정답이 오역보다 먼저 오게 정렬해서, 번역문에 이미 나온 정답 글자는
 *   오역 후보가 그 자리를 가로채지 못하게 "선점"합니다 — 예: 정답 "寻血猎犬"이 이미 나와
 *   있으면, 그 안에 부분적으로 겹치는 오역 "血猎犬"이 따로 매칭되지 않습니다.
 * - 영어·숫자로만 된 표기는 단어 경계(\b)로 감싸서, "aim"이 "claim" 안에서처럼 단어 중간에
 *   우연히 걸리는 일이 없게 합니다. 한글·한자는 단어 경계 개념이 없어 그대로 부분 일치로 봅니다.
 * - 모든 후보를 하나의 정규식으로 합쳐 번역문을 한 번만 훑습니다(정규식 교대 |는 같은 자리에서
 *   먼저 나온 후보가 이기므로, 길이 내림차순 + 정답 우선 정렬이 곧 우선순위가 됩니다). */
// 정상적인 번역이라면 한글은 항상 완성된 글자(가, 나, 다...)로 나오지, 자음·모음 낱자만
// (ㅇㅇㅇ, ㅈㅅ 같은) 나오는 일이 없습니다. Google이 원문과 상관없는 엉뚱한 줄임말을 통째로
// 번역 결과로 내놓는 경우가 가끔 있어, 그런 건 번역 실패로 봅니다(번역문 전체가 낱자뿐일 때만—
// 완성된 글자와 섞여 있으면 정상적인 채팅일 수 있으니 그대로 둡니다).
const JUNK_JAMO_ONLY = /^[ㄱ-ㆎ\s]+$/;
// ㅋㅋㅋ/ㅎㅎ/ㅠㅠ/ㅜㅜ 같은 웃음·울음 표현은 낱자만으로도 실제 맞는 번역일 수 있어 빼 둡니다.
const LAUGH_CRY_ONLY = /^[ㅋㅎㅠㅜ\s]+$/;
function looksLikeJunkTranslation(text) {
  if (!text) return false;
  const t = text.trim();
  return JUNK_JAMO_ONLY.test(t) && !LAUGH_CRY_ONLY.test(t);
}

// ko/zh 둘만 있던 시절의 호출부(아직 targetLang을 안 넘기는 곳)를 위한 기본값:
// "내 언어가 아닌 다른 하나"로 추론합니다. en이 들어오면 이 추론은 의미가 없으므로,
// 영어가 섞인 경로는 전부 targetLang을 명시적으로 넘기도록 호출부를 같이 고칩니다.
function otherOf(lang) {
  if (lang === 'ko') return 'zh';
  if (lang === 'zh') return 'ko';
  return 'ko'; // en은 "반대 하나"가 없으므로, 단일 대상만 받는 예전 경로는 한국어를 기본값으로 둠
}

function fixTranslation(sourceText, translation, srcLang, targetLang) {
  if (looksLikeJunkTranslation(translation)) return null;
  if (!translation || !sourceText || !GLOSSARY.length) return translation;
  const target = targetLang || otherOf(srcLang);
  const sourceKey = srcLang;
  const altKey = `${srcLang}_alt`;
  const correctKey = target;
  const wrongKey = `wrong_${target}`;
  const items = []; // { text, replace, isCorrect }
  const seenCorrect = new Set();
  for (const entry of GLOSSARY) {
    const correct = entry[correctKey];
    if (!correct) continue;
    const spoken = (entry[sourceKey] && entry[sourceKey].length >= 2 && sourceText.includes(entry[sourceKey]))
      || (entry[altKey] || []).some((alt) => alt && alt.length >= 2 && sourceText.includes(alt));
    if (!spoken) continue;
    if (!seenCorrect.has(correct.toLowerCase())) {
      seenCorrect.add(correct.toLowerCase());
      items.push({ text: correct, replace: correct, isCorrect: true });
    }
    for (const wrong of entry[wrongKey] || []) {
      if (!wrong || wrong.length < 2 || wrong.toLowerCase() === correct.toLowerCase()) continue;
      items.push({ text: wrong, replace: correct, isCorrect: false });
    }
  }
  if (!items.length) return translation;
  // 긴 표기부터, 길이가 같으면 정답(자기 자신 보호)이 오역보다 먼저 매칭되게 정렬
  items.sort((a, b) => (b.text.length - a.text.length) || (Number(b.isCorrect) - Number(a.isCorrect)));
  const byText = new Map();
  for (const it of items) {
    const key = it.text.toLowerCase();
    if (!byText.has(key)) byText.set(key, it.replace);
  }
  const parts = items.map((it) => {
    const esc = escapeRegExp(it.text);
    return ASCII_TERM.test(it.text) ? `\\b${esc}\\b` : esc;
  });
  const pattern = new RegExp(parts.join('|'), 'ig');
  return translation.replace(pattern, (m) => byText.get(m.toLowerCase()) ?? m);
}

function translateText(text, src, target) {
  return new Promise((resolve) => {
    const id = nextId++;
    pending.set(id, resolve);
    stt.stdin.write(JSON.stringify({ id, text, src, target }) + '\n');
  });
}

// defer: return as soon as the speech is recognised; the caller translates it itself
// priority: 'low'면 통화방·마이크 인식이 밀리지 않도록 stt.py가 뒤로 미뤄 둡니다(소스 전용).
// sttWaiting은 "PC 로컬 모델(Ollama) 번역을 건너뛸지"를 정하는 데만 씁니다(GPU를 함께 쓰므로
// 인식이 밀려 있으면 로컬 모델은 포기하고 구글로 보냄) — 소스(낮은 우선순위) 음성은 늘 어느
// 정도 떠 있을 수 있어서 여기 세지 않습니다. 안 그러면 소스 번역을 켜 두기만 해도 통화방·마이크
// 쪽 로컬 모델이 항상 꺼진 것처럼 돼 버립니다.
let sttWaiting = 0; // 통화방·마이크 인식 중 아직 안 끝난 것(소스 제외)
// target: defer가 아닐 때 stt.py가 자체적으로(구글로) 번역할 대상 언어. 언어가 셋이 되면서
// "반대쪽 하나"로 추론할 수 없어, PC 마이크·소스 번역처럼 defer 없이 부르는 곳은 명시해야 합니다.
function transcribe(wav, lang, defer = false, priority = 'normal', target = null) {
  return new Promise((resolve) => {
    const id = nextId++;
    const counts = priority !== 'low';
    if (counts) sttWaiting += 1;
    pending.set(id, (m) => { if (counts) sttWaiting -= 1; resolve(m); });
    stt.stdin.write(JSON.stringify({ id, wav, lang, defer, priority, target: target ? googleTarget(target) : null }) + '\n');
  });
}

// pcm(16kHz 모노 16비트)을 stt.py가 읽을 수 있는 wav 파일 내용으로 바꿉니다.
function wavFromPcm(pcm) {
  const header = Buffer.alloc(44);
  header.write('RIFF', 0); header.writeUInt32LE(36 + pcm.length, 4); header.write('WAVEfmt ', 8);
  header.writeUInt32LE(16, 16); header.writeUInt16LE(1, 20); header.writeUInt16LE(1, 22);
  header.writeUInt32LE(16000, 24); header.writeUInt32LE(32000, 28); header.writeUInt16LE(2, 32);
  header.writeUInt16LE(16, 34); header.write('data', 36); header.writeUInt32LE(pcm.length, 40);
  return Buffer.concat([header, pcm]);
}

// ---- PC microphone (sent by the caption app) ----------------------------
// pcm: 16 kHz mono 16-bit. Recognised by the same stt.py process as Discord voice.
// 인식만 하고 번역은 하지 않습니다(defer) — 번역 대상이 디스코드처럼 "그 방에 있는 언어들
// 중 나머지 전부"로 여러 개일 수 있어서, caption-bridge.cjs의 handleVoice가 recognizedText를
// 가지고 대상 언어마다 따로(아이폰 기기 → PC 모델 → 구글 순서로) 번역을 고릅니다.
async function transcribeMic(pcm, lang) {
  const wavPath = path.join(os.tmpdir(), `vt_mic_${Date.now()}_${Math.random().toString(36).slice(2, 8)}.wav`);
  fs.writeFileSync(wavPath, wavFromPcm(pcm));
  try {
    const res = await transcribe(wavPath, lang, true);
    if (res.error) throw new Error(res.error);
    if (res.empty) return { text: '' };
    return { text: res.text };
  } finally {
    fs.unlink(wavPath, () => {});
  }
}

// 마이크·소스가 쓰는 구글 번역(아이폰 기기 없이). caption-bridge.cjs가 대상 언어별로 직접 부릅니다.
async function translateGoogle(text, lang, target) {
  return translateText(text, lang, googleTarget(target));
}

// handleVoice(마이크)가 번역 기기(아이폰 앱)가 답하지 않을 때 PC 로컬 모델을 써 보려고 부릅니다.
// target을 명시적으로 받습니다(언어가 셋이 되면서 "반대 하나"로 추론할 수 없어짐 — 필요한 대상
// 언어마다 한 번씩 불러 주세요). room(없으면 전체 공용 하나) 단위로 직전 발화 몇 개를 맥락으로
// 넣어 생략된 주어 추론을 돕고, 용어집 보정까지 마친 번역 문자열(또는 쓸 수 없으면 null)을
// 돌려줍니다.
async function translateMicLocal(text, lang, target, room, speaker) {
  const priorHistory = pushHistory(room || '__mic__', speaker, text);
  // 인식이 하나 더 밀려 있는 정도는 맥락을 살리는 가치가 더 크다고 보고 그냥 PC 모델을 씁니다.
  // 둘 이상 밀렸을 때만(진짜 몰릴 때) 포기하고 구글로 보냅니다.
  if (sttWaiting > 1) return null;
  const t = target || otherOf(lang);
  const local = await localTranslator.translate(text, lang, t, 1500, priorHistory);
  return local ? fixTranslation(text, local, lang, t) : null;
}

// 마이크 한 마디가 끝나면(어느 번역기를 썼든) 대화 기록에 남깁니다.
function logMicTurn({ room, speaker, lang, original, translation, engine }) {
  appendConversationLog({
    at: new Date().toISOString(), room: room || null, speaker, lang, original, translation, engine,
  });
}

// ---- 게임·영상 등 "소스"의 소리 번역(PC 앱의 새 기능) ---------------------
// pcm: 16kHz 모노 16비트. 마이크와 같은 stt.py로 인식하고, 디스코드 음성과 같은 순서
// (아이폰 앱 → PC 모델 → 구글)로 번역을 고릅니다. 다만 여기서는 방·지정 사용자와 상관없이
// 요청한 PC에만 결과를 돌려주므로, 아이폰 앱이 답해도 다른 사람에게 새어 나가지 않도록
// audience를 "아무도 아님"으로 둡니다(캡션 서버 쪽의 보통 방송 경로를 막기 위함).
// target: 이 소스를 캡처한 PC가 읽고 싶은 언어 하나("나만 보기"라 대상은 항상 하나). 구버전
// PC 앱이 안 보내면(undefined) 예전처럼 "반대쪽 하나"로 추론합니다.
async function translateSource(pcm, lang, sourceName, target) {
  const wavPath = path.join(os.tmpdir(), `vt_src_${Date.now()}_${Math.random().toString(36).slice(2, 8)}.wav`);
  fs.writeFileSync(wavPath, wavFromPcm(pcm));
  try {
    const res = await transcribe(wavPath, lang, true, 'low'); // defer: 아래에서 직접 번역을 고름
    if (res.error) throw new Error(res.error);
    if (res.empty || !res.text) return { text: '' };
    const shownTarget = target || otherOf(lang);
    const priorHistory = pushHistory(`source:${sourceName}`, sourceName, res.text);
    // 번역 기기는 한중만 알아서(listen()의 phoneUsable과 같은 규칙), 영어가 섞이면 물어보지
    // 않습니다 — 안 그러면 기기가 엉뚱하게 답한 걸 phone 우선순위로 그대로 써 버릴 수 있습니다.
    const phoneUsable = (lang === 'ko' || lang === 'zh') && (shownTarget === 'ko' || shownTarget === 'zh');
    const phone = captionBridge && phoneUsable
      ? captionBridge.translate({
        speaker: sourceName, text: res.text, lang, target: shownTarget, audience: () => false,
      }).catch(() => null)
      : Promise.resolve(null);
    const google = translateText(res.text, lang, googleTarget(shownTarget));
    const job = chooseTranslation({
      phone, google,
      local: (ms) => (sttWaiting > 1 ? null : localTranslator.translate(res.text, lang, shownTarget, ms, priorHistory)),
    });
    const { translation, engine } = await job;
    const fixed = fixTranslation(res.text, translation, lang, shownTarget);
    appendConversationLog({
      at: new Date().toISOString(), source: sourceName, lang, original: res.text, translation: fixed, engine,
    });
    return { text: res.text, translation: fixed, engine };
  } finally {
    fs.unlink(wavPath, () => {});
  }
}

// ---- audio helpers -----------------------------------------------------
// 48kHz 스테레오(디스코드 음성)를 16kHz 모노로 내릴 때, 그냥 3개씩 평균만 내면(예전 방식)
// 저역통과 감쇠가 약해 에일리어싱이 남아 마이크로 직접 녹음한 것보다 인식률이 떨어졌습니다
// (마이크는 WASAPI가 16kHz를 직접 내 줘서 이 문제가 없었음). 1차 저역통과(IIR)를 먼저 걸어
// 고주파를 충분히 깎은 뒤에 내려 받아, 소스(게임·영상) 오디오에 적용한 것과 같은 보정을 합니다.
function toWav16kMono(pcm48kStereo) {
  const frames = Math.floor(pcm48kStereo.length / 4);
  const outLen = Math.floor(frames / 3);
  const out = Buffer.alloc(44 + outLen * 2);
  const cutoffHz = 7500;
  const alpha = (1 / 48000) / ((1 / (2 * Math.PI * cutoffHz)) + (1 / 48000));
  let filtered = 0;
  let ready = false;
  let outIdx = 0;
  for (let i = 0; i < frames; i++) {
    const o = i * 4;
    const mix = (pcm48kStereo.readInt16LE(o) + pcm48kStereo.readInt16LE(o + 2)) / 2;
    if (!ready) { filtered = mix; ready = true; } else filtered += alpha * (mix - filtered);
    if (i % 3 === 2 && outIdx < outLen) {
      let v = Math.round(filtered);
      if (v > 32767) v = 32767; else if (v < -32768) v = -32768;
      out.writeInt16LE(v, 44 + outIdx * 2);
      outIdx++;
    }
  }
  out.write('RIFF', 0); out.writeUInt32LE(36 + outLen * 2, 4); out.write('WAVEfmt ', 8);
  out.writeUInt32LE(16, 16); out.writeUInt16LE(1, 20); out.writeUInt16LE(1, 22);
  out.writeUInt32LE(16000, 24); out.writeUInt32LE(32000, 28); out.writeUInt16LE(2, 32);
  out.writeUInt16LE(16, 34); out.write('data', 36); out.writeUInt32LE(outLen * 2, 40);
  return out;
}

// ---- bot ---------------------------------------------------------------
const client = new Client({
  intents: [
    GatewayIntentBits.Guilds, GatewayIntentBits.GuildVoiceStates,
    GatewayIntentBits.GuildMessages, GatewayIntentBits.MessageContent, // MessageContent: enable in Developer Portal
  ],
});
const sessions = new Map();    // guildId -> { textChannel, connection }
const busy = new Set();        // userIds currently being captured

// Debug mode: adds "what was translated, how, and how long" to each translation embed.
// info: { reader: 'ko'|'zh', kind: 'voice'|'chat', original, lang, engine, sttMs?, trMs?, device? }
function applyDebug(embed, guildId, info) {
  if (!guildCfg(guildId).debug) return embed;
  const r = READER[info.reader];
  const parts = [`🛠 DEBUG · ${r[info.kind]}`];
  if (info.sttMs != null) parts.push(`${r.heard} ${info.lang} / ${info.device === 'cuda' ? 'GPU' : 'CPU'} ${info.sttMs}ms`);
  else parts.push(`${r.typed} ${info.lang}`);
  parts.push(`${r.translate} ${r.engines[info.engine] || info.engine || r.none}${info.trMs != null ? ` ${info.trMs}ms` : ''}`);
  embed.addFields({ name: r.original, value: (info.original || '').slice(0, 1000) || '-' });
  embed.setFooter({ text: parts.join(' · ') });
  return embed;
}

// Text of a translation message; when translating failed, show the original with a note.
function translationBody(translation, engine, original, reader) {
  if (!translation || engine === '실패') return `${original}\n-# ${READER[reader].failed}`;
  return translation;
}

// Per-speaker embed colour, unique within a server and remembered (guildCfg.colors).
const PALETTE = [0xef4444, 0x3b82f6, 0x22c55e, 0xf59e0b, 0xa855f7, 0x06b6d4, 0xec4899, 0x84cc16,
  0xf97316, 0x6366f1, 0x14b8a6, 0xe11d48, 0x0ea5e9, 0xd946ef, 0xeab308, 0x64748b];
function hslToHex(h, s, l) {
  const a = s * Math.min(l, 1 - l);
  const f = (n) => { const k = (n + h / 30) % 12; return l - a * Math.max(-1, Math.min(k - 3, 9 - k, 1)); };
  return (Math.round(f(0) * 255) << 16) | (Math.round(f(8) * 255) << 8) | Math.round(f(4) * 255);
}
function colorFor(guildId, userId) {
  const g = guildCfg(guildId);
  g.colors ||= {};
  if (g.colors[userId] != null) return g.colors[userId];
  const used = new Set(Object.values(g.colors));
  let c = PALETTE.find((x) => !used.has(x));
  for (let i = used.size; c == null; i++) { // more speakers than palette: spread hues evenly
    const x = hslToHex((i * 137.508) % 360, 0.7, 0.55);
    if (!used.has(x)) c = x;
  }
  g.colors[userId] = c;
  saveSettings();
  return c;
}

// Should this user's speech be translated?
function isTranslated(guildId, userId) {
  if (userCfg(userId).muted) return false;
  const only = guildCfg(guildId).onlyUsers;
  return !only.length || only.includes(userId);
}

// Channel for a translation INTO `targetLang` ('ko'|'zh'|'en'); falls back to the /join channel.
function channelForTarget(guild, targetLang, fallback) {
  const id = channelsOf(guildCfg(guild.id))[targetLang];
  return (id && guild.channels.cache.get(id)) || fallback;
}

const pendingUser = new Map(); // `${guildId}:${adminId}` -> userId whose language is being set

function panel(it) {
  return setupPanel(it.locale, {
    guild: guildCfg(it.guildId),
    me: userCfg(it.user.id),
    picked: pendingUser.get(`${it.guildId}:${it.user.id}`) || null,
    langOfUser: (id) => settings.users[id]?.lang,
    minutes: Math.round(DELETE_AFTER_MS / 60000),
  });
}

// Sub-panel: register voice channels the bot joins automatically
function autoPanel(it) {
  const g = guildCfg(it.guildId);
  g.autoChannels ||= [];
  return autoJoinPanel(it.locale, g.autoChannels, g.autoChannels.filter((c) => it.guild.channels.cache.has(c)));
}

// ---- joining / auto-join -------------------------------------------------
async function startSession(guild, ch, textChannel, auto = false) {
  const connection = joinVoiceChannel({
    channelId: ch.id, guildId: guild.id, adapterCreator: guild.voiceAdapterCreator,
    selfDeaf: false, selfMute: true,
  });
  await entersState(connection, VoiceConnectionStatus.Ready, 20_000);
  // history: 최근 발화 몇 개(화자+원문)를 짧게 들고 있다가 번역 모델에게 맥락으로 줍니다
  // (대명사·생략된 목적어 추론용). 번역문이 아니라 원문만 담아 둡니다.
  sessions.set(guild.id, { textChannel, auto, channelId: ch.id, history: [] });
  connection.receiver.speaking.removeAllListeners('start');
  connection.receiver.speaking.on('start', (userId) => {
    console.log(`[rx] speaking start ${userId}`);
    if (userId === client.user.id) return;
    listen(connection, userId, guild.id, guild);
  });
  return connection;
}

function stopSession(guildId) {
  const c = getVoiceConnection(guildId);
  sessions.delete(guildId);
  if (c) c.destroy();
  return !!c;
}

// Channel for the bot's own notices in auto mode
function noticeChannel(guild, vc) {
  const g = guildCfg(guild.id);
  // never the voice channel's own chat unless nothing else exists
  return (g.koChannel && guild.channels.cache.get(g.koChannel))
    || (g.zhChannel && guild.channels.cache.get(g.zhChannel))
    || (g.enChannel && guild.channels.cache.get(g.enChannel))
    || (g.textChannel && guild.channels.cache.get(g.textChannel))
    || guild.systemChannel || vc;
}

// 이 통화방에 있는, 언어를 정한(무음이 아닌) 사람들의 언어 집합(ko/zh/en 중 있는 것만).
function presentLangs(ch) {
  const langs = new Set();
  for (const m of ch.members.values()) {
    if (m.user.bot) continue;
    const u = userCfg(m.id);
    if (u.lang && !u.muted) langs.add(u.lang);
  }
  return langs;
}

// 서로 다른 언어가 둘 이상 있어야 번역할 상대가 있는 것으로 봅니다(예전엔 "한국어와 중국어가
// 둘 다 있는지"만 bool로 봤는데, 세 번째 언어가 생기면서 "몇 개든 2개 이상 섞여 있으면"으로 바꿈).
function hasBothLangs(ch) {
  return presentLangs(ch).size >= 2;
}

const autoBusy = new Set();
const autoTimers = new Map();
const AUTO_LEAVE_GRACE_MS = 5_000;
async function evaluateAuto(guild) {
  const g = guildCfg(guild.id);
  if (!(g.autoChannels || []).length || autoBusy.has(guild.id)) return;
  const ses = sessions.get(guild.id);
  if (ses && !ses.auto) return; // a manual /join session is in charge
  const target = g.autoChannels.map((id) => guild.channels.cache.get(id))
    .find((c) => c?.isVoiceBased() && hasBothLangs(c));
  if (target) {
    clearTimeout(autoTimers.get(guild.id));
    if (ses && ses.channelId === target.id) return;
    autoBusy.add(guild.id);
    try {
      const text = noticeChannel(guild, target);
      await startSession(guild, target, text, true);
      console.log(`[auto] joined ${target.name} in ${guild.name}`);
      const sent = await text.send(PUBLIC.autoJoined).catch(() => null);
      ephemeralNotice(sent, 10_000);
    } catch (e) { console.error('auto join failed', e.message); stopSession(guild.id); }
    finally { autoBusy.delete(guild.id); }
  } else if (ses && ses.auto) {
    // condition no longer met: leave after a short grace period (avoids flapping)
    clearTimeout(autoTimers.get(guild.id));
    autoTimers.set(guild.id, setTimeout(() => {
      const cur = sessions.get(guild.id);
      const still = g.autoChannels.map((id) => guild.channels.cache.get(id)).find((c) => c?.isVoiceBased() && hasBothLangs(c));
      if (cur?.auto && !still) { stopSession(guild.id); console.log(`[auto] left ${guild.name}`); }
    }, AUTO_LEAVE_GRACE_MS));
  }
}

function statusText(it) {
  const { t } = textFor(it.locale);
  const s = t.status;
  const guild = it.guild;
  const ses = sessions.get(it.guildId);
  const vc = it.member.voice?.channel;
  const koCh = channelForTarget(guild, 'ko', it.channel);
  const zhCh = channelForTarget(guild, 'zh', it.channel);
  const canSend = (ch) => {
    const p = ch.permissionsFor(guild.members.me);
    return p?.has(PermissionFlagsBits.ViewChannel) && p?.has(PermissionFlagsBits.SendMessages);
  };
  const line = (good, yes, no = yes) => `${good ? '✅' : '❌'} ${good ? yes : no}`;
  const me = guild.members.me;
  const lang = textFor(it.locale).lang;
  return [
    s.title,
    line(sttReady, s.stt(sttDevice === 'cuda' ? 'GPU' : 'CPU'), s.stt(s.loading)),
    line(!!vc, s.inVoice(vc?.name), s.notInVoice),
    line(!!ses, s.listening, s.notListening(lang)),
    line(canSend(koCh), s.sendKo(`<#${koCh.id}>`)),
    line(canSend(zhCh), s.sendZh(`<#${zhCh.id}>`)),
    line(me.permissions.has(PermissionFlagsBits.ManageChannels), s.manage),
    line(!!userCfg(it.user.id).lang, s.myLang, s.noLang),
    line(!!captionBridge, s.app, s.appOff),
    line(localTranslator.isReady(), s.model, s.noModel),
  ].join('\n');
}

const canManage = (it) => it.memberPermissions?.has(PermissionFlagsBits.ManageGuild);

async function registerCommands(guild) {
  await guild.commands.set(commands);
}

function listen(connection, userId, guildId, guild) {
  if (busy.has(userId)) { console.log(`[rx] skip ${userId}: still busy`); return; }
  if (!isTranslated(guildId, userId)) { console.log(`[rx] skip ${userId}: not in translate list/muted`); return; }
  busy.add(userId);
  const opus = connection.receiver.subscribe(userId, {
    end: { behavior: EndBehaviorType.AfterSilence, duration: SILENCE_MS },
  });
  const decoder = new prism.opus.Decoder({ rate: 48000, channels: 2, frameSize: 960 });
  const chunks = [];
  decoder.on('data', (c) => chunks.push(c));
  let forced = false;
  const finish = async () => {
    busy.delete(userId);
    // Cut at 10 s: the speaker may still be talking, so keep listening right away.
    if (forced) setImmediate(() => listen(connection, userId, guildId, guild));
    const pcm = Buffer.concat(chunks);
    const sec = pcm.length / (48000 * 4);
    console.log(`[audio] user=${userId} ${sec.toFixed(1)}s`);
    if (sec < MIN_SEC) return;
    const wavPath = path.join(os.tmpdir(), `vt_${Date.now()}_${userId}.wav`);
    fs.writeFileSync(wavPath, toWav16kMono(pcm));
    const res = await transcribe(wavPath, userCfg(userId).lang || null, true);
    fs.unlink(wavPath, () => {});
    console.log('[stt]', JSON.stringify(res));
    if (res.error || res.empty) { if (res.error) console.error(res.error); return; }
    const ses = sessions.get(guildId);
    if (!ses) return;
    const member = guild.members.cache.get(userId) || (await guild.members.fetch(userId).catch(() => null));
    const name = member ? member.displayName : userId;
    // 이 발화 "이전까지"의 최근 발화를 이번 번역의 맥락으로 쓰고(자기 자신은 빼야 함), 그 다음에야
    // 이번 발화를 쌓습니다. 번역 결과를 기다리지 않고 바로 쌓아 둬야 바로 다음 발화가 이걸 볼 수 있습니다
    // (ses.chain은 "메시지 올리는 순서"만 맞추는 큐라 늦게 끝날 수 있어, 여기서 바로 처리합니다).
    const priorHistory = ses.history.slice(-3);
    ses.history.push({ speaker: name, text: res.text });
    if (ses.history.length > 4) ses.history.shift();
    // 이 통화방에 지금 있는 언어들 중, 말한 사람 자신의 언어를 뺀 나머지가 "번역해서 보낼 대상"
    // 입니다(언어가 셋이 되면서 "반대 하나"가 아니라 "나 말고 또 뭐가 있는지"로 바뀝니다).
    const vc = guild.channels.cache.get(ses.channelId);
    const targets = [...(vc ? presentLangs(vc) : new Set())].filter((l) => l !== res.lang);
    // 혼자뿐이면(테스트 등) 다른 사람 언어를 알 수 없으니, 설정된 번역 채널 전부(나 빼고)로 보냅니다.
    // 예전엔 otherOf()로 "반대 하나"만 보냈는데, 언어가 셋이 되면서 그러면 영어 채널엔 영영 아무것도
    // 안 갑니다(혼자 테스트할 때 특히 — 실제로 이렇게 보고받은 문제).
    if (!targets.length) targets.push(...LANGS.filter((l) => l !== res.lang));
    const avatar = (member || client.users.cache.get(userId))?.displayAvatarURL({ size: 64 });
    for (const shownTarget of targets) {
      let translation = null;
      let engine = null;
      let trMs = null;
      const build = (tr, eng, ms) => {
        const e = new EmbedBuilder()
          .setColor(colorFor(guild.id, userId))
          .setAuthor({ name, iconURL: avatar })
          .setDescription(translationBody(tr, eng, res.text, shownTarget));
        return applyDebug(e, guild.id, {
          reader: shownTarget, kind: 'voice', original: res.text, lang: res.lang, engine: eng, sttMs: res.stt_ms, trMs: ms, device: res.device,
        });
      };
      // The iPhone app may answer late (e.g. a free-translation version): edit the posted message then.
      let sent = null;
      let lateText = null;
      const t0 = Date.now();
      const applyLate = async (text) => {
        if (!text || text === translation) return;
        if (!sent) { lateText = text; return; }
        translation = text; engine = '아이폰 앱(수정)'; trMs = Date.now() - t0;
        await sent.edit({ embeds: [build(translation, engine, trMs)] }).catch((e) => console.error('edit failed', e.message));
      };
      // Start translating right away, in parallel with other speakers: the iPhone app first,
      // Google at the same time so the fallback is ready if the phone does not answer.
      // 번역 기기(아이폰 앱)는 한중만 알아서, 둘 중 하나라도 영어면 애초에 물어보지 않습니다.
      const phoneUsable = captionBridge && ['ko', 'zh'].includes(res.lang) && ['ko', 'zh'].includes(shownTarget);
      const phone = phoneUsable
        ? captionBridge.translate({
          speaker: name, text: res.text, lang: res.lang, onLate: (t) => { applyLate(t); },
        }).catch(() => null)
        : Promise.resolve(null);
      const google = translateText(res.text, res.lang, googleTarget(shownTarget));
      // iPhone first; the PC model takes over when the phone is unavailable or slow; Google last.
      const job = chooseTranslation({
        phone, google,
        // The model shares the GPU with recognition: when speech is badly backed up, skip it
        // (Google instead) so nobody waits longer than about 2.5 s. One other utterance still
        // in flight is normal in a group call, so only bail out once two or more are waiting
        // (otherwise a lively group chat ends up on context-blind Google almost every time).
        local: (ms) => (sttWaiting > 1 ? null : localTranslator.translate(res.text, res.lang, shownTarget, ms, priorHistory)),
      });
      // The phone answered after we had already chosen something else: update the message.
      phone.then((p) => job.then((r) => { if (p && r.engine !== '아이폰 앱') applyLate(p); }));
      // Only the posting is queued, so messages appear in the order they were spoken.
      ses.chain = (ses.chain || Promise.resolve()).then(async () => {
        ({ translation, engine, trMs } = await job);
        translation = fixTranslation(res.text, translation, res.lang, shownTarget);
        console.log('[tr]', JSON.stringify({ engine, trMs, translation }));
        appendConversationLog({
          at: new Date().toISOString(), guild: guild.id, speaker: name,
          lang: res.lang, original: res.text, translation, engine,
        });
        // 아이폰이 아닌 번역(PC 모델·Google)은 자막 서버가 모르므로 PC 앱에 직접 알립니다.
        if (captionBridge && engine !== '아이폰 앱' && engine !== '실패' && translation) {
          captionBridge.sendTranslation({
            speaker: name, original: res.text, text: translation,
            direction: `${res.lang}-${shownTarget}`,
          });
        }
        const dest = channelForTarget(guild, shownTarget, ses.textChannel);
        sent = await dest.send({ embeds: [build(translation, engine, trMs)] }).catch((e) => { console.error('send failed', e.message); return null; });
        scheduleDelete(sent);
        if (lateText) applyLate(lateText);
      }).catch((e) => console.error('post failed', e.message));
    }
  };
  let done = false;
  const once = () => { if (!done) { done = true; clearTimeout(cap); decoder.end(); } };
  // Safety: never hold one utterance longer than 20 s (noisy mic keeps the stream open)
  const cap = setTimeout(() => { console.log(`[rx] force end ${userId}`); forced = true; opus.destroy(); once(); }, 10_000);
  opus.on('end', once);
  opus.on('error', (e) => { console.error('opus stream error', e.message); once(); });
  decoder.on('end', finish);
  // 디코더가 에러(가끔 패킷이 깨져서 생김 — 흔한 일)를 내면 once()의 decoder.end()가 더 이상
  // 'end'를 내지 않아(이미 망가진 스트림) finish()가 영영 안 불리고, busy가 그 사람 몫으로
  // 영원히 걸려 있었습니다(사용자가 보고한 "중국어 유저 말이 자주 무시됨"의 원인으로 보입니다 —
  // 패킷 깨짐 한 번으로 그 사람은 봇을 다시 켜기 전까진 계속 "still busy"로 씹힙니다).
  // 그래서 여기서도 직접 자원을 풀어 줍니다: 이번 한 마디는 포기하지만, 다음 발화는 들립니다.
  decoder.on('error', (e) => {
    console.error('decoder error', e.message);
    if (!done) { done = true; clearTimeout(cap); opus.unpipe(decoder); opus.destroy(); }
    busy.delete(userId);
  });
  opus.pipe(decoder);
}

client.once('clientReady', async () => {
  console.log(`Logged in as ${client.user.tag}`);
  setInterval(() => sweepDeletes(client).catch(console.error), 60_000);
  // Remove any leftover global commands (e.g. from the old Python bot) so nothing shows twice.
  await client.application.commands.set([]).catch((e) => console.error('global cleanup failed', e.message));
  for (const g of client.guilds.cache.values()) await registerCommands(g).catch(console.error);
  for (const g of client.guilds.cache.values()) {
    const c = guildCfg(g.id);
    console.log(`[채널] ${g.name}: 한국어 번역=${g.channels.cache.get(c.koChannel)?.name ?? '미설정'} / 中文 번역=${g.channels.cache.get(c.zhChannel)?.name ?? '미설정'}`);
  }
  for (const g of client.guilds.cache.values()) evaluateAuto(g).catch(console.error);
});
client.on('guildCreate', (g) => registerCommands(g).catch(console.error));

// ---- typed chat: text written in one language's channel -> the other configured channels ----
client.on('messageCreate', async (m) => {
  try {
    if (!m.guild || m.author.bot || m.webhookId) return;
    const text = (m.content || '').trim();
    if (!text) return;
    const channels = channelsOf(guildCfg(m.guild.id));
    const src = LANGS.find((l) => m.channelId === channels[l]);
    if (!src) return;
    if (!isTranslated(m.guild.id, m.author.id)) return;
    const targets = LANGS.filter((l) => l !== src && channels[l]);
    if (!targets.length) return;
    for (const target of targets) {
      const dest = m.guild.channels.cache.get(channels[target]);
      if (!dest) continue;
      // Typed chat is not time critical: PC model (free translation) first, Google if it fails
      const t0 = Date.now();
      const mine = await localTranslator.translate(text, src, target, 4_000);
      const res = mine
        ? { translation: mine, engine: 'PC 모델', tr_ms: Date.now() - t0 }
        : await translateText(text, src, googleTarget(target));
      if (!res.translation) continue;
      res.translation = fixTranslation(text, res.translation, src, target);
      const embed = new EmbedBuilder()
        .setColor(colorFor(m.guild.id, m.author.id)) // each speaker has their own colour
        .setAuthor({
          name: m.member?.displayName || m.author.username,
          iconURL: (m.member || m.author).displayAvatarURL({ size: 64 }),
        })
        .setDescription(translationBody(res.translation, res.engine, text, target));
      applyDebug(embed, m.guild.id, { reader: target, kind: 'chat', original: text, lang: src, engine: res.engine, trMs: res.tr_ms });
      const sent = await dest.send({ embeds: [embed] }).catch((e) => { console.error('send failed', e.message); return null; });
      scheduleDelete(sent);
    }
  } catch (e) { console.error('messageCreate', e); }
});

client.on('interactionCreate', async (it) => {
  const gid = it.guildId;
  const { lang, t } = textFor(it.locale); // 누른 사람의 디스코드 언어
  // ---- /profile 모달 제출 ----
  if (it.isModalSubmit() && it.customId === 'profile:submit') {
    try {
      const names = {};
      for (const l of LANGS) names[l] = it.fields.getTextInputValue(`name:${l}`).trim().slice(0, 32);
      upsertProfileName(it.user.id, names);
      await it.reply({ content: t.profile.saved, flags: MessageFlags.Ephemeral });
    } catch (e) { console.error('profile submit', e); }
    return;
  }
  // ---- /setup panel buttons & menu ----
  if (it.isButton() || it.isUserSelectMenu() || it.isChannelSelectMenu()) {
    try {
      const id = it.customId;
      const needManage = ['ch:create', 'ch:ko', 'ch:zh', 'ch:en', 'ch:reset', 'only:all', 'only:select',
        'ulang:select', 'ulang:ko', 'ulang:zh', 'ulang:en', 'ulang:auto', 'auto:select'].includes(id);
      if (needManage && !canManage(it)) {
        return it.reply({ content: t.needManage, flags: MessageFlags.Ephemeral });
      }
      if (id === 'auto:open') return it.reply({ ...autoPanel(it), flags: MessageFlags.Ephemeral });
      if (id === 'auto:select') {
        guildCfg(gid).autoChannels = [...it.values];
        saveSettings();
        evaluateAuto(it.guild).catch(console.error);
        return it.update(autoPanel(it));
      }
      // language / mute changes can make an auto-join condition true or false
      setTimeout(() => evaluateAuto(it.guild).catch(console.error), 500);
      if (id.startsWith('lang:') && LANGS.includes(id.slice(5))) { userCfg(it.user.id).lang = id.slice(5); saveSettings(); }
      else if (id === 'self:toggle') { const u = userCfg(it.user.id); u.muted = !u.muted; saveSettings(); }
      else if (id === 'ch:ko') { guildCfg(gid).koChannel = it.channelId; saveSettings(); }
      else if (id === 'ch:zh') { guildCfg(gid).zhChannel = it.channelId; saveSettings(); }
      else if (id === 'ch:en') { guildCfg(gid).enChannel = it.channelId; saveSettings(); }
      else if (id === 'ch:reset') {
        const g = guildCfg(gid); g.koChannel = null; g.zhChannel = null; g.enChannel = null; saveSettings();
      }
      else if (id === 'ch:create') {
        const me = it.guild.members.me;
        if (!me.permissions.has(PermissionFlagsBits.ManageChannels)) {
          const url = `https://discord.com/oauth2/authorize?client_id=${client.user.id}&scope=bot+applications.commands&permissions=3148816`;
          return it.reply({ content: t.needChannelPerm(url), flags: MessageFlags.Ephemeral });
        }
        await it.deferUpdate(); // creating channels can take longer than 3s
        const g = guildCfg(gid);
        const parent = it.channel?.parentId || undefined;
        const make = async (name, topic) => it.guild.channels.create({
          name, type: ChannelType.GuildText, parent, topic,
        });
        const preset = channelPresets(Math.round(DELETE_AFTER_MS / 60000));
        if (!(g.koChannel && it.guild.channels.cache.get(g.koChannel))) {
          g.koChannel = (await make(preset.ko.name, preset.ko.topic)).id;
        }
        if (!(g.zhChannel && it.guild.channels.cache.get(g.zhChannel))) {
          g.zhChannel = (await make(preset.zh.name, preset.zh.topic)).id;
        }
        // 사용자 요청으로 영어 채널도 자동 만들기에 포함했습니다(예전엔 안 쓰는 서버가 많아
        // "여기를 영어권 채널로" 버튼(ch:en)으로만 지정하게 뒀었는데, 이제 기본으로 같이 만듭니다).
        if (!(g.enChannel && it.guild.channels.cache.get(g.enChannel))) {
          g.enChannel = (await make(preset.en.name, preset.en.topic)).id;
        }
        saveSettings();
        return it.editReply(panel(it));
      }
      else if (id === 'only:all') { guildCfg(gid).onlyUsers = []; saveSettings(); }
      else if (id === 'only:select') {
        guildCfg(gid).onlyUsers = [...it.values];
        // convenience: the last picked user can get a language right away
        if (it.values.length) pendingUser.set(`${gid}:${it.user.id}`, it.values[it.values.length - 1]);
        saveSettings();
      }
      else if (id === 'ulang:select') { pendingUser.set(`${gid}:${it.user.id}`, it.values[0]); }
      else if (id.startsWith('ulang:')) {
        const target = pendingUser.get(`${gid}:${it.user.id}`);
        if (target) {
          const v = id.slice(6);
          if (v === 'auto') delete userCfg(target).lang; else userCfg(target).lang = v;
          saveSettings();
        }
      }
      else if (id === 'check') {
        return it.reply({ content: statusText(it), flags: MessageFlags.Ephemeral });
      }
      return it.update(panel(it));
    } catch (e) { console.error(e); }
    return;
  }
  if (!it.isChatInputCommand()) return;
  try {
    if (it.commandName === 'debug') {
      if (!canManage(it)) return it.reply({ content: t.needManage, flags: MessageFlags.Ephemeral });
      const on = it.options.getBoolean('enabled');
      guildCfg(gid).debug = on;
      saveSettings();
      await it.reply({ content: on ? t.debugOn : t.debugOff, flags: MessageFlags.Ephemeral });
    } else if (it.commandName === 'setup') {
      if (it.channel?.type === ChannelType.GuildText && !guildCfg(gid).textChannel) { guildCfg(gid).textChannel = it.channelId; saveSettings(); }
      await it.reply({ ...panel(it), flags: MessageFlags.Ephemeral });
    } else if (it.commandName === 'profile') {
      const existing = GLOSSARY.find((e) => e.profileUser === it.user.id) || {};
      await it.showModal(profileModal(it.locale, existing));
    } else if (it.commandName === 'join') {
      const ch = it.member.voice?.channel;
      if (!ch) return it.reply({ content: t.joinVoiceFirst(lang), flags: MessageFlags.Ephemeral });
      await it.deferReply();
      guildCfg(gid).textChannel = it.channelId; // remembered as the fallback text channel for auto-join
      saveSettings();
      await startSession(ch.guild, ch, it.channel, false);
      await it.editReply(PUBLIC.listening(true, !sttReady, !userCfg(it.user.id).lang));
      // "listening" notice disappears after 10 seconds
      setTimeout(() => it.deleteReply().catch(() => {}), 10_000);
    } else if (it.commandName === 'leave') {
      const had = stopSession(gid);
      if (!had) return it.reply({ content: t.notRunning, flags: MessageFlags.Ephemeral });
      await it.reply(PUBLIC.left);
      setTimeout(() => it.deleteReply().catch(() => {}), 10_000);
    }
  } catch (e) {
    console.error(e);
    const msg = t.error(e.message);
    if (it.deferred || it.replied) it.editReply(msg).catch(() => {}); else it.reply({ content: msg, flags: MessageFlags.Ephemeral }).catch(() => {});
  }
});

// People joining/leaving voice channels -> check the auto-join condition
client.on('voiceStateUpdate', (oldS, newS) => {
  if (oldS.channelId === newS.channelId) return;
  evaluateAuto(newS.guild).catch(console.error);
});

client.login(TOKEN);
