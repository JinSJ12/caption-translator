// 디스코드에 보이는 모든 글: 명령어, 설정 창, 안내 문구, 번역 채널 이름과 설명.
// 문구를 바꾸고 싶으면 이 파일만 고치면 됩니다. 고친 뒤에는 봇을 껐다 켜세요.
//   ko = 한국어, zh = 중국어 간체, tw = 중국어 번체, en = 영어(그 밖의 모든 언어)
const {
  ActionRowBuilder, ButtonBuilder, ButtonStyle, UserSelectMenuBuilder, ChannelSelectMenuBuilder,
  ChannelType, ApplicationCommandOptionType, ModalBuilder, TextInputBuilder, TextInputStyle,
} = require('discord.js');

// 디스코드 앱의 언어 설정에 따라 보여 줄 언어를 고릅니다.
const uiLang = (locale) => ({ ko: 'ko', 'zh-CN': 'zh', 'zh-TW': 'tw' })[locale] || 'en';

// ---- 명령어 (디스코드에 등록되는 이름은 항상 영어. NAMES의 ko/zh/tw는 안내 문구에서
//      "/입장" 식으로 자기 언어로 언급할 때나 쓰던 것인데, 지금은 cmd()가 항상 영어만
//      써서 실제로는 안 쓰입니다 — 나중에 다시 쓸 수 있어 남겨 둡니다.) ----
const NAMES = {
  setup: { en: 'setup', ko: '설정', zh: '设置', tw: '設定' },
  join: { en: 'join', ko: '입장', zh: '加入', tw: '加入' },
  leave: { en: 'leave', ko: '퇴장', zh: '离开', tw: '離開' },
  debug: { en: 'debug', ko: '디버그', zh: '调试', tw: '除錯' },
  enabled: { en: 'enabled', ko: '켜기', zh: '开启', tw: '開啟' },
  profile: { en: 'profile', ko: '프로필', zh: '资料', tw: '資料' },
};
const DESCRIPTIONS = {
  setup: {
    en: 'Settings: my language, translation channels, who to translate',
    ko: '설정: 내 언어, 번역 채널, 번역할 사람 고르기',
    zh: '设置：我的语言、翻译频道、要翻译的人',
    tw: '設定：我的語言、翻譯頻道、要翻譯的人',
  },
  join: {
    en: 'Join my voice channel and translate Korean ⇄ Chinese ⇄ English',
    ko: '내가 있는 통화방에 들어와서 한국어 ⇄ 중국어 ⇄ 영어 번역 시작',
    zh: '进入我所在的语音频道，开始韩语 ⇄ 中文 ⇄ 英语翻译',
    tw: '進入我所在的語音頻道，開始韓語 ⇄ 中文 ⇄ 英語翻譯',
  },
  leave: {
    en: 'Stop translating and leave the voice channel',
    ko: '번역을 끝내고 통화방에서 나가기',
    zh: '结束翻译并退出语音频道',
    tw: '結束翻譯並退出語音頻道',
  },
  debug: {
    en: 'Show the original text and timing under each translation (troubleshooting)',
    ko: '번역 아래에 원문과 걸린 시간 표시하기 (문제 확인용)',
    zh: '在译文下方显示原文和耗时（排查问题用）',
    tw: '在譯文下方顯示原文和耗時（排查問題用）',
  },
  enabled: {
    en: 'True = on, False = off',
    ko: '켜려면 True, 끄려면 False',
    zh: '开启选 True，关闭选 False',
    tw: '開啟選 True，關閉選 False',
  },
  profile: {
    en: 'Set how you\'re addressed in each language (helps name recognition)',
    ko: '언어별로 불리는 이름 정하기 (이름 인식에 도움)',
    zh: '设置各语言里被称呼的名字（有助于识别）',
    tw: '設定各語言裡被稱呼的名字（有助於辨識）',
  },
};
// 명령어 이름·설명은 디스코드 로캘과 상관없이 항상 영어로 보이게 둡니다(로캘별로 다르게
// 보이면, 같은 서버 안에서도 보는 사람마다 명령어 철자가 달라져 서로 안내하기 어려웠습니다 —
// 사용자 요청으로 로캘 지역화를 뺐습니다). 안내 문구 속 명령어 표시(cmd())도 그래서 항상 영어.
const meta = (key) => ({
  name: NAMES[key].en,
  description: DESCRIPTIONS[key].en,
});
const commands = [
  meta('setup'),
  meta('join'),
  meta('leave'),
  meta('profile'),
  { ...meta('debug'), options: [{ ...meta('enabled'), type: ApplicationCommandOptionType.Boolean, required: true }] },
];

// 안내 문구 속에 넣는 명령어 표시 — 항상 `/setup`, `/join` 처럼 영어로(위 설명 참고).
const cmd = (key) => `\`/${NAMES[key].en}\``;

// ---- 설정 창과 안내 문구 ----
const TEXT = {
  ko: {
    langName: { ko: '🇰🇷 한국어', zh: '🇨🇳 중국어', en: '🇺🇸 영어' },
    autoLang: '아직 안 고름 (자동 판별)',
    title: '⚙️ **번역봇 설정** (이 창은 나에게만 보여요)',
    myLang: '**1️⃣ 내가 말하는 언어**',
    channels: '**2️⃣ 번역이 올라오는 채널**',
    koReaders: '🇰🇷 한국인이 보는 채널 (중국어·영어 → 한국어)',
    zhReaders: '🇨🇳 중국인이 보는 채널 (한국어·영어 → 중국어)',
    enReaders: '🇺🇸 영어권이 보는 채널 (한국어·중국어 → 영어)',
    noChannel: (l) => `정하지 않음 (${cmd('join')} 을 입력한 채널에 올라옴)`,
    who: '**3️⃣ 번역할 사람**',
    everyone: '모두',
    mine: '**4️⃣ 내 말 번역**',
    on: '🔊 켜짐',
    off: '🔇 꺼짐',
    auto: '**5️⃣ 자동 입장 통화방**',
    none: '없음',
    other: '**6️⃣ 다른 사람의 언어 정하기**',
    otherPicked: (u, now) => `${u} (지금: ${now}) → 맨 아래 버튼에서 언어를 고르세요`,
    otherHint: '아래 두 번째 메뉴에서 사람을 고른 뒤 맨 아래 버튼을 누르세요',
    howTo: (l) => `▶ 사용 순서: ① 내 언어 고르기 → ② 통화방에 들어가기 → ③ ${cmd('join')} → ④ 말하기`,
    chatTip: (m) => `▶ 번역 채널에 글을 써도 상대방 채널에 번역돼요. 봇의 번역 메시지는 ${m}분 뒤 지워져요.`,
    profileHint: (l) => `▶ ${cmd('profile')} 로 내가 불리는 이름을 정해 두면 이름 인식이 더 좋아져요.`,
    btnLangKo: '내 언어: 한국어',
    btnLangZh: '내 언어: 중국어',
    btnLangEn: '내 언어: 영어',
    btnMuteOff: '내 말 번역 끄기',
    btnMuteOn: '내 말 번역 켜기',
    btnCheck: '상태 점검',
    btnAuto: '자동 입장 통화방',
    btnCreate: '번역 채널 자동 만들기',
    btnHereKo: '여기를 한국인 채널로',
    btnHereZh: '여기를 중국인 채널로',
    btnHereEn: '여기를 영어권 채널로',
    btnReset: '채널 지정 해제',
    pickOnly: '번역할 사람 고르기 (비우면 모두 번역)',
    pickUser: '언어를 정해 줄 사람 고르기',
    btnUserKo: '그 사람: 한국어',
    btnUserZh: '그 사람: 중국어',
    btnUserEn: '그 사람: 영어',
    btnUserAuto: '그 사람: 자동 판별',
    btnAll: '모두 번역하기',
    autoTitle: '🔊 **자동 입장 통화방**',
    autoList: (v) => `등록됨: ${v}`,
    autoEmpty: '등록된 통화방이 없어요.',
    autoHelp: (l) => '여기에 등록한 통화방에 **서로 다른 언어(한국어·중국어·영어)를 쓰는 사람이 둘 이상** 있으면 봇이 알아서 들어오고, '
      + `한쪽만 남으면 알아서 나가요.\n각자의 언어는 ${cmd('setup')} 에서 정해야 해요. 선택을 모두 풀면 등록이 지워져요.`,
    autoPick: '자동으로 들어갈 통화방 고르기',
    needManage: '"서버 관리" 권한이 있는 사람만 바꿀 수 있어요.',
    needChannelPerm: (url) => '봇에게 "채널 관리" 권한이 없어서 채널을 만들 수 없어요.\n'
      + `아래 주소로 봇을 다시 초대하면 권한이 추가돼요(설정은 유지). 또는 채널을 직접 만든 뒤 "여기를 …채널로" 버튼을 쓰세요.\n${url}`,
    debugOn: '🛠 디버그 **켜짐**: 번역 메시지에 원문, 음성/채팅 구분, 번역 방식, 걸린 시간이 함께 표시돼요.',
    debugOff: '🛠 디버그 **꺼짐**',
    joinVoiceFirst: (l) => `먼저 통화방에 들어간 다음 ${cmd('join')} 을 입력해 주세요.`,
    notRunning: '지금은 번역 중이 아니에요.',
    error: (m) => `❌ 오류가 났어요: ${m}`,
    status: {
      title: '🔍 **상태 점검**',
      stt: (v) => `음성 인식 (${v})`,
      loading: '준비 중',
      inVoice: (n) => `내가 통화방에 들어와 있음 (${n})`,
      notInVoice: '내가 통화방에 없음. 먼저 통화방에 들어가세요',
      listening: '봇이 통화방에서 듣는 중',
      notListening: (l) => `봇이 듣고 있지 않음. ${cmd('join')} 을 입력하세요`,
      sendKo: (c) => `한국인 채널(${c})에 글쓰기 권한`,
      sendZh: (c) => `중국인 채널(${c})에 글쓰기 권한`,
      manage: '채널 자동 만들기 권한',
      myLang: '내 언어 설정됨',
      noLang: '내 언어를 아직 안 고름. 고르면 인식이 더 정확해져요',
      app: '휴대폰·PC 자막 앱 연결 기능',
      appOff: '자막 앱 연결 기능이 꺼져 있음',
      model: 'PC 번역 모델 준비됨',
      noModel: 'PC 번역 모델 준비 안 됨 (Google 번역 사용)',
    },
    profile: {
      title: '내 프로필 (불리는 이름)',
      koLabel: '한국어로 불리는 이름',
      zhLabel: '중국어로 불리는 이름',
      enLabel: '영어로 불리는 이름',
      placeholder: '비우면 그대로 둠',
      saved: '✅ 저장했어요. 앞으로 커뮤니티에서 이 이름으로 불리면 번역이 더 정확해져요.',
    },
  },
  zh: {
    langName: { ko: '🇰🇷 韩语', zh: '🇨🇳 中文', en: '🇺🇸 英语' },
    autoLang: '还没选（自动识别）',
    title: '⚙️ **翻译机器人设置**（此窗口只有你能看到）',
    myLang: '**1️⃣ 我说的语言**',
    channels: '**2️⃣ 译文发送到的频道**',
    koReaders: '🇰🇷 韩国人看的频道（中文·英语 → 韩语）',
    zhReaders: '🇨🇳 中国人看的频道（韩语·英语 → 中文）',
    enReaders: '🇺🇸 英语使用者看的频道（韩语·中文 → 英语）',
    noChannel: (l) => `未指定（发到输入 ${cmd('join')} 的频道）`,
    who: '**3️⃣ 要翻译的人**',
    everyone: '所有人',
    mine: '**4️⃣ 翻译我说的话**',
    on: '🔊 开启',
    off: '🔇 关闭',
    auto: '**5️⃣ 自动加入的语音频道**',
    none: '无',
    other: '**6️⃣ 设置别人的语言**',
    otherPicked: (u, now) => `${u}（当前：${now}）→ 请点最下面的按钮选择语言`,
    otherHint: '先在下面第二个菜单里选人，再点最下面的按钮',
    howTo: (l) => `▶ 使用步骤：① 选择我的语言 → ② 进入语音频道 → ③ 输入 ${cmd('join')} → ④ 开始说话`,
    chatTip: (m) => `▶ 在翻译频道里打字，也会翻译到对方的频道。机器人的译文 ${m} 分钟后自动删除。`,
    profileHint: (l) => `▶ 用 ${cmd('profile')} 设置被称呼的名字，有助于识别。`,
    btnLangKo: '我说韩语',
    btnLangZh: '我说中文',
    btnLangEn: '我说英语',
    btnMuteOff: '不翻译我的话',
    btnMuteOn: '翻译我的话',
    btnCheck: '状态检查',
    btnAuto: '自动加入频道',
    btnCreate: '自动创建翻译频道',
    btnHereKo: '本频道给韩国人看',
    btnHereZh: '本频道给中国人看',
    btnHereEn: '本频道给英语使用者看',
    btnReset: '取消频道指定',
    pickOnly: '选择要翻译的人（不选则翻译所有人）',
    pickUser: '选择要设置语言的人',
    btnUserKo: '此人说韩语',
    btnUserZh: '此人说中文',
    btnUserEn: '此人说英语',
    btnUserAuto: '此人自动识别',
    btnAll: '翻译所有人',
    autoTitle: '🔊 **自动加入的语音频道**',
    autoList: (v) => `已登记：${v}`,
    autoEmpty: '还没有登记语音频道。',
    autoHelp: (l) => '当登记的语音频道里**同时有两种以上不同语言（韩语·中文·英语）的人**时，机器人会自动进入；只剩一种语言时会自动退出。\n'
      + `每个人的语言需要在 ${cmd('setup')} 里设置。取消全部选择即可清除登记。`,
    autoPick: '选择要自动加入的语音频道',
    needManage: '只有拥有“管理服务器”权限的人才能修改。',
    needChannelPerm: (url) => '机器人没有“管理频道”权限，无法创建频道。\n'
      + `请用下面的链接重新邀请机器人以添加权限（设置会保留），或手动创建频道后使用“本频道给…看”按钮。\n${url}`,
    debugOn: '🛠 调试**已开启**：译文消息会显示原文、语音/打字、翻译方式和耗时。',
    debugOff: '🛠 调试**已关闭**',
    joinVoiceFirst: (l) => `请先进入语音频道，再输入 ${cmd('join')}。`,
    notRunning: '现在没有在翻译。',
    error: (m) => `❌ 出错了：${m}`,
    status: {
      title: '🔍 **状态检查**',
      stt: (v) => `语音识别（${v}）`,
      loading: '准备中',
      inVoice: (n) => `我已在语音频道（${n}）`,
      notInVoice: '我不在语音频道，请先进入语音频道',
      listening: '机器人正在语音频道里聆听',
      notListening: (l) => `机器人没有在聆听，请输入 ${cmd('join')}`,
      sendKo: (c) => `可以在韩国人频道（${c}）发消息`,
      sendZh: (c) => `可以在中国人频道（${c}）发消息`,
      manage: '自动创建频道的权限',
      myLang: '已设置我的语言',
      noLang: '还没选我的语言，选择后识别更准确',
      app: '手机/电脑字幕应用连接功能',
      appOff: '字幕应用连接功能未开启',
      model: '电脑翻译模型已就绪',
      noModel: '电脑翻译模型未就绪（改用 Google 翻译）',
    },
    profile: {
      title: '我的个人资料（被称呼的名字）',
      koLabel: '韩语里被称呼的名字',
      zhLabel: '中文里被称呼的名字',
      enLabel: '英语里被称呼的名字',
      placeholder: '留空则不变',
      saved: '✅ 已保存。以后大家用这个名字称呼你，翻译会更准确。',
    },
  },
  tw: {
    langName: { ko: '🇰🇷 韓語', zh: '🇨🇳 中文', en: '🇺🇸 英語' },
    autoLang: '尚未選擇（自動辨識）',
    title: '⚙️ **翻譯機器人設定**（此視窗只有你能看到）',
    myLang: '**1️⃣ 我說的語言**',
    channels: '**2️⃣ 譯文發送到的頻道**',
    koReaders: '🇰🇷 韓國人看的頻道（中文·英語 → 韓語）',
    zhReaders: '🇨🇳 中文使用者看的頻道（韓語·英語 → 中文）',
    enReaders: '🇺🇸 英語使用者看的頻道（韓語·中文 → 英語）',
    noChannel: (l) => `未指定（發到輸入 ${cmd('join')} 的頻道）`,
    who: '**3️⃣ 要翻譯的人**',
    everyone: '所有人',
    mine: '**4️⃣ 翻譯我說的話**',
    on: '🔊 開啟',
    off: '🔇 關閉',
    auto: '**5️⃣ 自動加入的語音頻道**',
    none: '無',
    other: '**6️⃣ 設定別人的語言**',
    otherPicked: (u, now) => `${u}（目前：${now}）→ 請點最下面的按鈕選擇語言`,
    otherHint: '先在下面第二個選單選人，再點最下面的按鈕',
    howTo: (l) => `▶ 使用步驟：① 選擇我的語言 → ② 進入語音頻道 → ③ 輸入 ${cmd('join')} → ④ 開始說話`,
    chatTip: (m) => `▶ 在翻譯頻道打字，也會翻譯到對方的頻道。機器人的譯文 ${m} 分鐘後自動刪除。`,
    profileHint: (l) => `▶ 用 ${cmd('profile')} 設定被稱呼的名字，有助於辨識。`,
    btnLangKo: '我說韓語',
    btnLangZh: '我說中文',
    btnLangEn: '我說英語',
    btnMuteOff: '不翻譯我的話',
    btnMuteOn: '翻譯我的話',
    btnCheck: '狀態檢查',
    btnAuto: '自動加入頻道',
    btnCreate: '自動建立翻譯頻道',
    btnHereKo: '本頻道給韓國人看',
    btnHereZh: '本頻道給中文使用者看',
    btnHereEn: '本頻道給英語使用者看',
    btnReset: '取消頻道指定',
    pickOnly: '選擇要翻譯的人（不選則翻譯所有人）',
    pickUser: '選擇要設定語言的人',
    btnUserKo: '此人說韓語',
    btnUserZh: '此人說中文',
    btnUserEn: '此人說英語',
    btnUserAuto: '此人自動辨識',
    btnAll: '翻譯所有人',
    autoTitle: '🔊 **自動加入的語音頻道**',
    autoList: (v) => `已登記：${v}`,
    autoEmpty: '尚未登記語音頻道。',
    autoHelp: (l) => '當登記的語音頻道裡**同時有兩種以上不同語言（韓語·中文·英語）的人**時，機器人會自動進入；只剩一種語言時會自動退出。\n'
      + `每個人的語言需要在 ${cmd('setup')} 設定。取消全部選擇即可清除登記。`,
    autoPick: '選擇要自動加入的語音頻道',
    needManage: '只有擁有「管理伺服器」權限的人才能修改。',
    needChannelPerm: (url) => '機器人沒有「管理頻道」權限，無法建立頻道。\n'
      + `請用下面的連結重新邀請機器人以新增權限（設定會保留），或手動建立頻道後使用「本頻道給…看」按鈕。\n${url}`,
    debugOn: '🛠 除錯**已開啟**：譯文訊息會顯示原文、語音/打字、翻譯方式和耗時。',
    debugOff: '🛠 除錯**已關閉**',
    joinVoiceFirst: (l) => `請先進入語音頻道，再輸入 ${cmd('join')}。`,
    notRunning: '目前沒有在翻譯。',
    error: (m) => `❌ 發生錯誤：${m}`,
    status: {
      title: '🔍 **狀態檢查**',
      stt: (v) => `語音辨識（${v}）`,
      loading: '準備中',
      inVoice: (n) => `我已在語音頻道（${n}）`,
      notInVoice: '我不在語音頻道，請先進入語音頻道',
      listening: '機器人正在語音頻道裡聆聽',
      notListening: (l) => `機器人沒有在聆聽，請輸入 ${cmd('join')}`,
      sendKo: (c) => `可以在韓國人頻道（${c}）發訊息`,
      sendZh: (c) => `可以在中文頻道（${c}）發訊息`,
      manage: '自動建立頻道的權限',
      myLang: '已設定我的語言',
      noLang: '尚未選擇我的語言，選擇後辨識更準確',
      app: '手機/電腦字幕應用程式連接功能',
      appOff: '字幕應用程式連接功能未開啟',
      model: '電腦翻譯模型已就緒',
      noModel: '電腦翻譯模型未就緒（改用 Google 翻譯）',
    },
    profile: {
      title: '我的個人資料（被稱呼的名字）',
      koLabel: '韓語裡被稱呼的名字',
      zhLabel: '中文裡被稱呼的名字',
      enLabel: '英語裡被稱呼的名字',
      placeholder: '留空則不變',
      saved: '✅ 已儲存。以後大家用這個名字稱呼你，翻譯會更準確。',
    },
  },
  en: {
    langName: { ko: '🇰🇷 Korean', zh: '🇨🇳 Chinese', en: '🇺🇸 English' },
    autoLang: 'not chosen (auto detect)',
    title: '⚙️ **Translator settings** (only you can see this)',
    myLang: '**1️⃣ The language I speak**',
    channels: '**2️⃣ Where translations are posted**',
    koReaders: '🇰🇷 Channel for Korean readers (Chinese/English → Korean)',
    zhReaders: '🇨🇳 Channel for Chinese readers (Korean/English → Chinese)',
    enReaders: '🇺🇸 Channel for English readers (Korean/Chinese → English)',
    noChannel: (l) => `not set (posted where ${cmd('join')} was typed)`,
    who: '**3️⃣ Who gets translated**',
    everyone: 'everyone',
    mine: '**4️⃣ Translate my speech**',
    on: '🔊 on',
    off: '🔇 off',
    auto: '**5️⃣ Auto-join voice channels**',
    none: 'none',
    other: '**6️⃣ Set someone else\'s language**',
    otherPicked: (u, now) => `${u} (now: ${now}) → choose a language with the bottom buttons`,
    otherHint: 'pick a person in the second menu below, then press a bottom button',
    howTo: (l) => `▶ How to use: ① choose my language → ② join a voice channel → ③ ${cmd('join')} → ④ talk`,
    chatTip: (m) => `▶ Text typed in a translation channel is translated into the other one. Bot translations are deleted after ${m} minutes.`,
    profileHint: (l) => `▶ Use ${cmd('profile')} to set how you're addressed — it helps name recognition.`,
    btnLangKo: 'I speak Korean',
    btnLangZh: 'I speak Chinese',
    btnLangEn: 'I speak English',
    btnMuteOff: 'Don\'t translate me',
    btnMuteOn: 'Translate me',
    btnCheck: 'Status check',
    btnAuto: 'Auto-join channels',
    btnCreate: 'Create translation channels',
    btnHereKo: 'Use here for Korean readers',
    btnHereZh: 'Use here for Chinese readers',
    btnHereEn: 'Use here for English readers',
    btnReset: 'Unset channels',
    pickOnly: 'Who to translate (empty = everyone)',
    pickUser: 'Pick a person to set their language',
    btnUserKo: 'They speak Korean',
    btnUserZh: 'They speak Chinese',
    btnUserEn: 'They speak English',
    btnUserAuto: 'Auto detect them',
    btnAll: 'Translate everyone',
    autoTitle: '🔊 **Auto-join voice channels**',
    autoList: (v) => `Registered: ${v}`,
    autoEmpty: 'No voice channel registered.',
    autoHelp: (l) => 'The bot joins a registered voice channel when **two or more different languages (Korean, Chinese, English) are spoken in it**, '
      + `and leaves once only one language is left.\nSet each person's language in ${cmd('setup')}. Clear the selection to unregister.`,
    autoPick: 'Voice channels to join automatically',
    needManage: 'Only people with the "Manage Server" permission can change this.',
    needChannelPerm: (url) => 'The bot lacks the "Manage Channels" permission.\n'
      + `Invite it again with this link to add it (settings are kept), or create channels yourself and use the "Use here" buttons.\n${url}`,
    debugOn: '🛠 Debug **on**: translations now show the original, voice/chat, engine and timing.',
    debugOff: '🛠 Debug **off**',
    joinVoiceFirst: (l) => `Join a voice channel first, then type ${cmd('join')}.`,
    notRunning: 'The bot is not translating right now.',
    error: (m) => `❌ Error: ${m}`,
    status: {
      title: '🔍 **Status check**',
      stt: (v) => `Speech recognition (${v})`,
      loading: 'loading',
      inVoice: (n) => `You are in a voice channel (${n})`,
      notInVoice: 'You are not in a voice channel. Join one first',
      listening: 'The bot is listening',
      notListening: (l) => `The bot is not listening. Type ${cmd('join')}`,
      sendKo: (c) => `Can post in the Korean readers' channel (${c})`,
      sendZh: (c) => `Can post in the Chinese readers' channel (${c})`,
      manage: 'Permission to create channels',
      myLang: 'My language is set',
      noLang: 'My language is not set. Choosing it improves recognition',
      app: 'Caption app connection',
      appOff: 'Caption app connection is off',
      model: 'PC translation model ready',
      noModel: 'PC translation model not ready (using Google)',
    },
    profile: {
      title: 'My profile (how I\'m addressed)',
      koLabel: 'Name used in Korean',
      zhLabel: 'Name used in Chinese',
      enLabel: 'Name used in English',
      placeholder: 'Leave blank to keep as-is',
      saved: '✅ Saved. Translations recognize this name better once the community uses it.',
    },
  },
};
const textFor = (locale) => { const lang = uiLang(locale); return { lang, t: TEXT[lang] }; };

// ---- 모두에게 보이는 알림 (한국어·중국어·영어를 함께 씀 — 영어도 실제 사용 언어가 됐으므로) ----
const PUBLIC = {
  listening: (setupHint, loading, askLang) => [
    '🎧 번역을 시작했어요 / 开始翻译了 / Translation started',
    setupHint ? '설정 `/설정` · 设置 `/设置` · settings `/setup`' : null,
    askLang ? '💡 처음이라면 `/설정` 에서 내 언어를 골라 주세요 / 第一次使用请在 `/设置` 里选择自己的语言 / First time? Pick your language in `/setup`' : null,
    loading ? '⏳ 음성 인식 준비 중 / 语音识别准备中 / Speech recognition loading' : null,
  ].filter(Boolean).join('\n'),
  autoJoined: '🎧 자동으로 들어와 번역을 시작했어요 / 已自动加入，开始翻译 / Auto-joined, translation started',
  left: '👋 번역을 마쳤어요 / 翻译结束 / Translation ended',
};

// ---- 번역 메시지에 붙는 글 (읽는 사람의 언어로) ----
const READER = {
  ko: {
    failed: '⚠️ 번역하지 못해 원문을 보여 드려요',
    original: '원문', voice: '음성', chat: '채팅', heard: '인식', typed: '입력 언어', translate: '번역', none: '없음',
    engines: {},
  },
  zh: {
    failed: '⚠️ 翻译失败，显示原文',
    original: '原文', voice: '语音', chat: '打字', heard: '识别', typed: '输入语言', translate: '翻译', none: '无',
    engines: { '아이폰 앱': 'iPhone应用', '아이폰 앱(수정)': 'iPhone应用(修订)', 'PC 모델': '电脑模型' },
  },
  // 영어가 번역 대상(reader)이 되는 모든 경로(음성 임베드·디버그 각주·번역 실패 안내)가 이 키를
  // 찾습니다 — 빠지면 영어로 보내는 모든 번역이 TypeError로 조용히 실패합니다(post failed 로그).
  en: {
    failed: '⚠️ Translation failed — showing the original',
    original: 'Original', voice: 'Voice', chat: 'Chat', heard: 'Heard', typed: 'Spoken language', translate: 'Translation', none: 'None',
    engines: { '아이폰 앱': 'iPhone app', '아이폰 앱(수정)': 'iPhone app (revised)', 'PC 모델': 'PC model' },
  },
};

// ---- 번역 채널 이름과 설명 (각 채널을 읽는 사람의 언어로만) ----
const channelPresets = (minutes) => ({
  ko: {
    name: '🇰🇷한국어로-보기',
    topic: '🇰🇷 한국인이 보는 채널이에요. 다른 언어(중국어·영어)로 한 말이 한국어로 번역되어 올라와요. '
      + `여기에 한국어로 글을 쓰면 다른 채널에도 전해져요. (번역 메시지는 ${minutes}분 뒤 삭제)`,
  },
  zh: {
    name: '🇨🇳中文翻译-看这里',
    topic: '🇨🇳 这是给中国朋友看的频道。其他语言（韩语·英语）说的话会翻译成中文发在这里。'
      + `在这里用中文打字，也会翻译发给其他频道。（译文 ${minutes} 分钟后删除）`,
  },
  en: {
    name: '🇺🇸english-translation',
    topic: '🇺🇸 Channel for English readers. What others say (Korean/Chinese) is translated into English here. '
      + `Text typed here in English is translated into the other channels too. (Bot translations are deleted after ${minutes} minutes)`,
  },
});

// ---- 설정 창 ----
const button = (id, label, style = ButtonStyle.Secondary, emoji = null) => {
  const b = new ButtonBuilder().setCustomId(id).setLabel(label).setStyle(style);
  return emoji ? b.setEmoji(emoji) : b;
};
const selected = (on) => (on ? ButtonStyle.Success : ButtonStyle.Secondary);

// d: { guild: 서버 설정, me: 내 설정, picked: 고른 사용자 id|null, langOfUser(id) -> 'ko'|'zh'|undefined, minutes }
function setupPanel(locale, d) {
  const { lang, t } = textFor(locale);
  const { guild: g, me, picked } = d;
  const name = (code) => (code ? t.langName[code] : t.autoLang);
  const channel = (id) => (id ? `<#${id}>` : t.noChannel(lang));
  const auto = g.autoChannels || [];
  const shown = g.onlyUsers.slice(0, 10).map((u) => `<@${u}> (${name(d.langOfUser(u))})`).join(' · ')
    + (g.onlyUsers.length > 10 ? ` · +${g.onlyUsers.length - 10}` : '');
  const content = [
    t.title,
    `${t.myLang}: ${name(me.lang)}`,
    t.channels,
    `• ${t.koReaders}: ${channel(g.koChannel)}`,
    `• ${t.zhReaders}: ${channel(g.zhChannel)}`,
    `• ${t.enReaders}: ${channel(g.enChannel)}`,
    `${t.who}: ${g.onlyUsers.length ? shown : t.everyone}`,
    `${t.mine}: ${me.muted ? t.off : t.on}`,
    `${t.auto}: ${auto.length ? auto.map((c) => `<#${c}>`).join(' · ') : t.none}`,
    `${t.other}: ${picked ? t.otherPicked(`<@${picked}>`, name(d.langOfUser(picked))) : t.otherHint}`,
    '',
    t.howTo(lang),
    t.chatTip(d.minutes),
    t.profileHint(lang),
  ].join('\n').slice(0, 2000);

  // Discord는 메시지 하나에 버튼 줄을 5개까지만 허용합니다(이미 꽉 참: 아래 row1/row2/두 선택
  // 메뉴/row5). 영어가 세 번째 언어로 들어오면서 row1이 6개가 되어 하나를 빼야 했는데,
  // "상태 점검"(check)이 가장 덜 급한 보조 기능이라 이 줄에서만 빼 둡니다(다른 줄은 자리가
  // 맞아서 그대로 늘렸습니다).
  const row1 = new ActionRowBuilder().addComponents(
    button('lang:ko', t.btnLangKo, selected(me.lang === 'ko'), '🇰🇷'),
    button('lang:zh', t.btnLangZh, selected(me.lang === 'zh'), '🇨🇳'),
    button('lang:en', t.btnLangEn, selected(me.lang === 'en'), '🇺🇸'),
    button('self:toggle', me.muted ? t.btnMuteOn : t.btnMuteOff),
    button('auto:open', t.btnAuto, ButtonStyle.Primary, '🔊'),
  );
  const row2 = new ActionRowBuilder().addComponents(
    button('ch:create', t.btnCreate, ButtonStyle.Primary, '📂'),
    button('ch:ko', t.btnHereKo, ButtonStyle.Secondary, '🇰🇷'),
    button('ch:zh', t.btnHereZh, ButtonStyle.Secondary, '🇨🇳'),
    button('ch:en', t.btnHereEn, ButtonStyle.Secondary, '🇺🇸'),
    button('ch:reset', t.btnReset),
  );
  const only = new UserSelectMenuBuilder().setCustomId('only:select')
    .setPlaceholder(t.pickOnly).setMinValues(0).setMaxValues(10);
  if (g.onlyUsers.length) only.setDefaultUsers(g.onlyUsers.slice(0, 10));
  const pick = new UserSelectMenuBuilder().setCustomId('ulang:select')
    .setPlaceholder(t.pickUser).setMinValues(1).setMaxValues(1);
  if (picked) pick.setDefaultUsers([picked]);
  const pl = picked ? d.langOfUser(picked) : null;
  const row5 = new ActionRowBuilder().addComponents(
    button('ulang:ko', t.btnUserKo, selected(pl === 'ko'), '🇰🇷').setDisabled(!picked),
    button('ulang:zh', t.btnUserZh, selected(pl === 'zh'), '🇨🇳').setDisabled(!picked),
    button('ulang:en', t.btnUserEn, selected(pl === 'en'), '🇺🇸').setDisabled(!picked),
    button('ulang:auto', t.btnUserAuto).setDisabled(!picked),
    button('only:all', t.btnAll, ButtonStyle.Secondary, '👥'),
  );
  return {
    content,
    components: [row1, row2, new ActionRowBuilder().addComponents(only), new ActionRowBuilder().addComponents(pick), row5],
  };
}

// 자동 입장 통화방 등록 창
function autoJoinPanel(locale, registered, valid) {
  const { lang, t } = textFor(locale);
  const content = [
    t.autoTitle,
    registered.length ? t.autoList(registered.map((c) => `<#${c}>`).join(' · ')) : t.autoEmpty,
    '',
    t.autoHelp(lang),
  ].join('\n');
  const menu = new ChannelSelectMenuBuilder().setCustomId('auto:select')
    .setPlaceholder(t.autoPick).setMinValues(0).setMaxValues(10)
    .setChannelTypes(ChannelType.GuildVoice, ChannelType.GuildStageVoice);
  if (valid.length) menu.setDefaultChannels(valid.slice(0, 10));
  return { content, components: [new ActionRowBuilder().addComponents(menu)] };
}

// 프로필 입력 창(언어별로 "어떻게 불리는지" 세 칸). names: { ko?, zh?, en? } (지금까지 입력한 값,
// 없으면 빈 칸). 모달은 텍스트 입력만 되고 언어 선택은 못 넣으므로, 언어는 메인 패널의
// lang:* 버튼으로 이미 고르고 여기서는 이름만 받습니다.
function profileModal(locale, names = {}) {
  const { t } = textFor(locale);
  const p = t.profile;
  const field = (id, label, value) => new TextInputBuilder()
    .setCustomId(id).setLabel(label.slice(0, 45)).setStyle(TextInputStyle.Short)
    .setMaxLength(32).setRequired(false).setPlaceholder(p.placeholder)
    .setValue(value || '');
  return new ModalBuilder()
    .setCustomId('profile:submit')
    .setTitle(p.title.slice(0, 45))
    .addComponents(
      new ActionRowBuilder().addComponents(field('name:ko', p.koLabel, names.ko)),
      new ActionRowBuilder().addComponents(field('name:zh', p.zhLabel, names.zh)),
      new ActionRowBuilder().addComponents(field('name:en', p.enLabel, names.en)),
    );
}

module.exports = {
  commands, uiLang, textFor, PUBLIC, READER, channelPresets, setupPanel, autoJoinPanel, profileModal,
};
