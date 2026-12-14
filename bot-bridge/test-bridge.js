// 자막 서버(caption-bridge.cjs)만 시험합니다. 디스코드, 음성인식, .env는 쓰지 않습니다.
// 봇 폴더에서: node test-bridge.js
// 실행 중인 봇(8765)과 겹치지 않는 39765, 39766 포트를 잠깐 씁니다.
const { WebSocket } = require('ws');
const fs = require('node:fs');
const path = require('node:path');
const { startCaptionBridge } = require('./caption-bridge.cjs');

const PASSWORD = 'test-pass-123';
const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
let passed = 0;
let failed = 0;
const check = (ok, name) => {
  if (ok) passed += 1; else failed += 1;
  console.log(`${ok ? '통과' : '실패'}  ${name}`);
};

// 서버가 남기는 로그를 확인하려고 모아 둡니다.
const logged = [];
const print = console.log;
console.log = (...values) => {
  logged.push(values.join(' '));
  print(...values);
};

async function connect(port, { password = PASSWORD, role, name } = {}) {
  // password: null 이면 비밀번호 헤더를 아예 보내지 않습니다(관리자 키만으로 올릴 때 씁니다).
  const headers = password === null ? {} : { 'X-App-Password': password };
  if (role) headers['X-App-Role'] = role;
  if (name) headers['X-App-Name'] = Buffer.from(name).toString('base64');
  const socket = new WebSocket(`ws://127.0.0.1:${port}`, { headers });
  const messages = [];
  socket.on('message', (data) => messages.push(JSON.parse(data.toString())));
  socket.on('error', () => {});
  const client = {
    socket,
    messages,
    all: (type) => messages.filter((m) => m.type === type),
    async until(type, count = 1, limit = 3000) {
      for (let waited = 0; waited < limit; waited += 20) {
        if (client.all(type).length >= count) return client.all(type)[count - 1];
        await wait(20);
      }
      return null;
    },
    send: (message) => socket.send(JSON.stringify(message)),
  };
  await new Promise((resolve) => { socket.on('open', resolve); socket.on('close', resolve); });
  return client;
}

const voice = (id, language = 'ko', bytes = 32000) => ({
  type: 'voice', id, speaker: '지수', language, audio: Buffer.alloc(bytes).toString('base64'),
});

async function main() {
  const heard = [];
  let broken = false;
  const updateDir = 'test-update-dir';
  fs.mkdirSync(updateDir, { recursive: true });
  fs.writeFileSync(path.join(updateDir, 'app-update.exe'), Buffer.from('MZ-시험용-exe-내용'));
  fs.writeFileSync(path.join(updateDir, 'app-update.json'), JSON.stringify({ version: '22', notes: '점검 기능 추가' }));

  const bridge = startCaptionBridge({
    port: 39765,
    password: PASSWORD,
    timeoutMs: 600,
    updateDir,
    transcribe: async (pcm, language) => {
      if (broken) throw new Error('시험용 오류');
      heard.push([pcm.length, language]);
      return { text: '가자', translation: '走吧(봇 번역)' };
    },
  });
  await wait(300);

  const pc = await connect(39765, { role: 'receiver' });
  const hello = await pc.until('hello');
  check(hello && hello.voice === true, '접속하면 마이크 지원을 알림');
  check((await bridge.translate({ speaker: 'a', text: '안녕', lang: 'ko' })) === null,
    '수신 PC만 있으면 번역 요청 없이 바로 null');
  check(pc.all('caption').length === 0, '수신 PC에는 번역 요청을 보내지 않음');

  const phone = await connect(39765);
  await phone.until('hello');
  pc.send(voice('v1'));
  const request = await phone.until('caption');
  check(request && request.speaker === '지수' && request.text === '가자', '인식한 말을 번역 기기에 보냄');
  check(heard.length === 1 && heard[0][0] === 32000 && heard[0][1] === 'ko', '소리와 언어를 음성인식에 전달');
  const answer = await pc.until('heard');
  check(answer && answer.id === 'v1' && answer.text === '가자', '보낸 PC에 인식 결과를 알림');
  phone.send({
    type: 'translation', ref: request?.id, forward: true, id: 'p1', speaker: '지수',
    original: '가자', text: '走吧', direction: 'ko-zh',
  });
  const translated = await pc.until('translation');
  check(translated && translated.text === '走吧', '번역 기기의 번역이 PC에 도착');
  await wait(900);
  check(pc.all('translation').length === 1, '봇 번역을 겹쳐 보내지 않음');

  const discord = bridge.translate({ speaker: 'b', text: '你好', lang: 'zh' });
  const second = await phone.until('caption', 2);
  phone.send({ type: 'translation', ref: second?.id, forward: false, id: 'p2', speaker: 'b', original: '你好', text: '안녕', direction: 'zh-ko' });
  check((await discord) === '안녕', '디스코드 음성의 번역 요청은 그대로 동작');

  pc.send(voice('bad', 'en'));
  pc.send(voice('short', 'ko', 100));
  await wait(400);
  check(pc.all('heard').length === 1, '잘못된 언어·너무 짧은 소리는 무시');

  phone.socket.close();
  await wait(300);
  pc.send(voice('v2', 'zh'));
  const fallback = await pc.until('translation', 2);
  check(fallback && fallback.text === '走吧(봇 번역)' && fallback.direction === 'zh-ko' && fallback.speaker === '지수',
    '번역 기기가 없으면 봇 번역을 보냄');

  // 번역 기기(아이폰 앱)가 답하지 않아 봇이 직접 고른 번역(구글/PC 모델)도, sendTranslation으로
  // PC 앱(수신기 포함)에 따로 알릴 수 있습니다.
  const beforeFallback = pc.all('translation').length;
  bridge.sendTranslation({ speaker: '유저', original: '你好', text: '봇이 고른 번역', direction: 'zh-ko' });
  const viaFallback = await pc.until('translation', beforeFallback + 1);
  check(viaFallback?.text === '봇이 고른 번역',
    '모바일 번역이 없어도(봇이 직접 고른 번역) 수신 PC에 전달됨: ' + JSON.stringify(viaFallback));

  broken = true;
  const before = pc.all('heard').length;
  pc.send(voice('v3'));
  const error = await pc.until('heard', before + 1);
  check(error && error.error === 'failed', '음성인식 실패를 알림');
  broken = false;

  // 같은 방의 앱 사용자끼리 나누기
  pc.socket.close();
  await wait(300);
  const a = await connect(39765, { role: 'receiver' });
  const b = await connect(39765, { role: 'receiver' });
  const c = await connect(39765, { role: 'receiver' });
  for (const user of [a, b, c]) await user.until('hello');
  check(a.all('hello')[0]?.rooms === true, '방 기능을 알림');
  const worker = await connect(39765);
  await worker.until('hello');
  const room1 = 'a1'.repeat(16);
  const room2 = 'b2'.repeat(16);
  a.send({ type: 'presence', name: '지수', room: room1 });
  b.send({ type: 'presence', name: '小王', room: room1 });
  c.send({ type: 'presence', name: '다른방', room: room2 });
  c.send({ type: 'presence', name: '틀린값', room: 'not a hash' });
  await wait(300);
  const users = (client) => (client.all('members').at(-1)?.users ?? []).slice().sort().join(',');
  check(users(a) === ['小王', '지수'].sort().join(',') && users(a) === users(b), '같은 방의 앱 사용자 목록');
  check(users(c) === '다른방', '다른 방은 따로, 형식이 틀린 값은 무시');
  check(worker.all('members').length === 0, '번역 기기에는 목록을 보내지 않음');

  const count = (client) => client.all('translation').length;
  // number번째 번역 요청에 답합니다.
  const reply = async (number, value) => {
    const asked = await worker.until('caption', number);
    worker.send({
      type: 'translation', ref: asked?.id, forward: true, id: 'w', speaker: '지수',
      original: '가자', text: value, direction: 'ko-zh',
    });
    await wait(300);
    return asked;
  };
  a.send(voice('r1'));
  const asked = await reply(1, '走吧');
  check(count(a) === 1 && count(b) === 1, '말한 사람과 같은 방 사용자에게 번역');
  check(count(c) === 0, '다른 방에는 보내지 않음');
  worker.send({ type: 'translation', ref: asked?.id, forward: true, id: 'w', speaker: '지수', original: '가자', text: '咱们走吧', direction: 'ko-zh' });
  await wait(300);
  check(count(a) === 2 && count(b) === 2 && count(c) === 0, '늦은 의역도 같은 사람들에게만');

  b.socket.close();
  await wait(300);
  check(users(a) === '지수', '나가면 목록에서 빠짐');

  a.send({ type: 'presence', name: '지수', room: '' });
  await wait(200);
  a.send(voice('r2'));
  await reply(2, '혼자');
  check(count(a) === 3 && count(c) === 0, '방에 없으면 본인에게만');

  c.send({ type: 'presence', name: '다른방', room: room2 });
  a.send({ type: 'presence', name: '지수', room: room2 });
  await wait(200);
  worker.socket.close();
  await wait(300);
  a.send(voice('r3'));
  await wait(400);
  check(count(a) === 4 && count(c) === 1, '봇 번역도 같은 방에만');
  const legacy = await connect(39765, { role: 'receiver' });
  await legacy.until('hello');
  legacy.send(voice('r4'));
  await wait(400);
  check(count(a) === 4 && count(c) === 1 && count(legacy) === 1,
    'VRC 모드가 아니면(방 정보 없음) 본인에게만 가고 새어 나가지 않음');

  // 디스코드 봇을 못 쓰는 환경(KOOK 등)에서 마이크를 봇 대신 쓰는 broadcastAll: 방이 없어도
  // 접속한 모두에게 갑니다(사용자가 직접 켠 경우에 한함).
  a.send({ type: 'presence', name: '지수', room: '', broadcastAll: true });
  await wait(200);
  a.send(voice('r5'));
  await wait(400);
  check(count(a) === 5 && count(c) === 2 && count(legacy) === 2,
    'broadcastAll을 켜면 방이 없어도 모두에게 감');
  a.send({ type: 'presence', name: '지수', room: '' });
  await wait(200);
  a.send(voice('r6'));
  await wait(400);
  check(count(a) === 6 && count(c) === 2 && count(legacy) === 2,
    'broadcastAll을 다시 끄면 예전처럼 본인에게만 감');

  // 같은 인스턴스(방)에 있는 사람끼리만 마이크 번역을 공유합니다. 방이 없으면(VRC 모드가
  // 아니거나 로비 등) 본인 말고는 아무에게도 가지 않고, 다른 인스턴스 사람에게도 가지 않습니다.
  const friend = await connect(39765, { role: 'receiver' });
  const focused = await connect(39765, { role: 'receiver' });
  const another = await connect(39765);
  for (const user of [friend, focused, another]) await user.until('hello');
  friend.send({ type: 'presence', name: '친구', room: '' });
  focused.send({ type: 'presence', name: '집중', room: '', focus: true });
  a.send({ type: 'presence', name: '지수', room: '' });
  await wait(300);
  const asked5 = another.all('caption').length;
  const before5 = { a: count(a), friend: count(friend), c: count(c), focused: count(focused) };
  a.send(voice('r5'));
  const request5 = await another.until('caption', asked5 + 1);
  another.send({ type: 'translation', ref: request5?.id, forward: true, id: 'x', speaker: '지수', original: '가자', text: '走', direction: 'ko-zh' });
  await wait(300);
  check(count(a) === before5.a + 1, '방이 없으면(VRC 모드 아님) 본인에게는 번역이 옴');
  check(count(friend) === before5.friend && count(c) === before5.c && count(focused) === before5.focused,
    '방이 없으면 다른 누구에게도 새어 나가지 않음(친구로 지정해도 마찬가지)');
  another.send({ type: 'translation', forward: true, id: 'd1', speaker: '디스코드', original: '你好', text: '안녕', direction: 'zh-ko' });
  await wait(300);
  check(count(c) === before5.c + 1 && count(friend) === before5.friend + 1, '디스코드 번역은 모두에게');
  check(count(focused) === before5.focused, '집중 모드는 디스코드 번역을 받지 않음');

  // 같은 방이면 집중 모드여도 마이크 번역은 받습니다(집중 모드는 디스코드·수동입력 번역만 막음).
  const sharedRoom = 'c3'.repeat(16);
  a.send({ type: 'presence', name: '지수', room: sharedRoom });
  focused.send({ type: 'presence', name: '집중', room: sharedRoom, focus: true });
  await wait(200);
  const asked6 = another.all('caption').length;
  const before6 = { focused: count(focused), friend: count(friend) };
  a.send(voice('r6'));
  const request6 = await another.until('caption', asked6 + 1);
  another.send({ type: 'translation', ref: request6?.id, forward: true, id: 'y', speaker: '지수', original: '가자', text: '走', direction: 'ko-zh' });
  await wait(300);
  check(count(focused) === before6.focused + 1, '같은 방이면 집중 모드도 마이크 번역은 받음');
  check(count(friend) === before6.friend, '방이 다른(없는) 사람에게는 가지 않음');
  friend.socket.close();
  focused.socket.close();
  another.socket.close();
  await wait(200);

  // 입장을 허용한 친구에게만 내 방 알리기
  const owner = await connect(39765, { role: 'receiver' });
  const guest = await connect(39765, { role: 'receiver' });
  const stranger = await connect(39765, { role: 'receiver' });
  for (const user of [owner, guest, stranger]) await user.until('hello');
  check(owner.all('hello')[0]?.invites === true, '방 링크 공유 기능을 알림');
  guest.send({ type: 'presence', name: '손님', room: '' });
  stranger.send({ type: 'presence', name: '남', room: '' });
  const location = 'wrld_1234abcd-0000:12345~hidden(usr_1)~region(jp)';
  owner.send({ type: 'presence', name: '주인', room: '', invite: { location, world: '놀이터', to: ['손님'] } });
  await wait(300);
  const rooms = (client) => client.all('friendRooms').at(-1)?.rooms ?? [];
  check(rooms(guest).length === 1 && rooms(guest)[0].location === location && rooms(guest)[0].name === '주인'
    && rooms(guest)[0].world === '놀이터', '허용한 친구에게 방 알림');
  check(rooms(stranger).length === 0 && rooms(owner).length === 0, '허용하지 않은 사람에게는 알리지 않음');
  owner.send({ type: 'presence', name: '주인', room: '', invite: { location: 'wrld_1:1" --evil', to: ['손님'] } });
  await wait(200);
  check(rooms(guest).length === 0, '형식이 틀린 방 주소는 버림');
  owner.send({ type: 'presence', name: '주인', room: '', invite: { location, to: ['손님'] } });
  await wait(200);
  owner.socket.close();
  await wait(300);
  check(rooms(guest).length === 0, '나가면 방 알림도 사라짐');
  guest.socket.close();
  stranger.socket.close();
  await wait(200);

  const named = await connect(39765, { role: 'receiver', name: '지수 小王' });
  await named.until('hello');
  check(logged.some((line) => line.includes('접속됨 지수 小王 (')), '접속 로그에 프로필 이름');
  legacy.send({ type: 'presence', name: '나중이름', room: '' });
  await wait(200);
  check(logged.some((line) => line.includes('이름 확인') && line.endsWith('→ 나중이름')), '나중에 알게 된 이름 표시');

  // PC 앱의 '서버 점검' 요청
  named.send({ type: 'health' });
  const health = await named.until('health');
  check(Boolean(health) && typeof health.version === 'string' && health.version.length > 0,
    '점검 결과에 다리 버전 포함');
  check(health && Number.isInteger(health.uptimeSeconds) && health.uptimeSeconds >= 0, '가동 시간 포함');
  check(health && health.clients >= 1 && health.receivers >= 1, '접속 수 포함');
  check(health && health.voiceSupported === true && health.roomsSupported === true
    && health.invitesSupported === true, '지원 기능 표시');
  check(health && health.blockedAddresses === 0, '차단된 주소 수 포함');
  check((await named.until('hello'))?.health === true, '접속 로그에 점검 기능을 알림');

  // 앱 업데이트: 새 버전 파일이 있으면 알리고, 요청하면 내용을 보냄
  check((await named.until('hello'))?.latestVersion === '22', '접속하면 새 버전 번호를 알림');
  named.send({ type: 'getUpdate' });
  const update = await named.until('update');
  check(update?.version === '22' && update?.notes === '점검 기능 추가', '업데이트 요청에 버전과 설명');
  check(Buffer.from(update?.data ?? '', 'base64').toString('utf8') === 'MZ-시험용-exe-내용', '받은 내용이 실제 파일과 같음');
  fs.rmSync(updateDir, { recursive: true, force: true });
  named.send({ type: 'getUpdate' });
  const missing = await named.until('update', 2);
  check(missing?.error === 'not-found', '새 버전 파일이 없으면 안내');

  // 관리자 키를 설정하지 않았으면(이 bridge가 그 경우) 업데이트 올리기는 꺼져 있습니다.
  named.send({ type: 'pushUpdate', adminKey: 'anything', version: '30', data: Buffer.from('x').toString('base64') });
  const disabled = await named.until('pushUpdate');
  check(disabled?.error === 'disabled', '관리자 키를 설정하지 않았으면 올리기 꺼짐');
  named.send({ type: 'pushBotSource', adminKey: 'anything', name: 'caption-bridge.cjs', data: Buffer.from('x').toString('base64') });
  const sourceDisabled = await named.until('pushBotSource');
  check(sourceDisabled?.error === 'disabled', '관리자 키를 설정하지 않았으면 봇 소스 올리기도 꺼짐');
  named.send({ type: 'getBotSource', adminKey: 'anything', name: 'caption-bridge.cjs' });
  const getDisabled = await named.until('getBotSource');
  check(getDisabled?.error === 'disabled', '관리자 키를 설정하지 않았으면 봇 소스 받기도 꺼짐');
  named.send({ type: 'adminListClients', adminKey: 'anything' });
  const listDisabled = await named.until('adminClients');
  check(listDisabled?.error === 'disabled', '관리자 키를 설정하지 않았으면 접속자 목록도 꺼짐');
  named.send({ type: 'adminKick', adminKey: 'anything', id: 1 });
  const kickDisabled = await named.until('adminKick');
  check(kickDisabled?.error === 'disabled', '관리자 키를 설정하지 않았으면 접속 끊기도 꺼짐');

  bridge.close();

  // 앱 업데이트를 원격으로 올리는 기능(관리자 키로 보호)
  const updateDir2 = 'test-update-dir-2';
  const sourceDir = 'test-source-dir';
  const pushBridge = startCaptionBridge({
    port: 39767, password: PASSWORD, adminKey: 'admin-secret-1', updateDir: updateDir2, sourceDir,
  });
  await wait(300);
  const admin = await connect(39767, { role: 'receiver' });
  await admin.until('hello');
  admin.send({
    type: 'pushUpdate', adminKey: 'wrong-key', version: '30', notes: '시험',
    data: Buffer.from('x'.repeat(2000)).toString('base64'),
  });
  const rejected = await admin.until('pushUpdate');
  check(rejected?.error === 'unauthorized', '관리자 키가 틀리면 거절');
  const exeContent = 'MZ-push-test-' + 'x'.repeat(1200); // 실제 exe처럼 최소 크기를 넘기려고 채움
  admin.send({
    type: 'pushUpdate', adminKey: 'admin-secret-1', version: '30', notes: '시험용 업데이트',
    data: Buffer.from(exeContent).toString('base64'),
  });
  const accepted = await admin.until('pushUpdate', 2);
  check(accepted?.ok === true, '관리자 키가 맞으면 저장: ' + JSON.stringify(accepted));
  check(fs.readFileSync(path.join(updateDir2, 'app-update.exe')).toString('utf8') === exeContent,
    '올린 내용이 그대로 저장됨');
  check(JSON.parse(fs.readFileSync(path.join(updateDir2, 'app-update.json'), 'utf8')).version === '30',
    '버전 정보도 저장됨');
  admin.send({ type: 'getUpdate' });
  const served = await admin.until('update');
  check(served?.version === '30' && Buffer.from(served.data ?? '', 'base64').toString('utf8') === exeContent,
    '올린 파일을 그대로 다시 내려줌');
  fs.rmSync(updateDir2, { recursive: true, force: true });

  // 접속 비밀번호를 아예 모르는 채로(헤더 없이) 접속해도, 관리자 키만 맞으면 올릴 수 있습니다.
  const noPassword = await connect(39767, { password: null });
  const soloContent = 'MZ-no-password-' + 'y'.repeat(1200);
  noPassword.send({
    type: 'pushUpdate', adminKey: 'admin-secret-1', version: '31', notes: '비밀번호 없이',
    data: Buffer.from(soloContent).toString('base64'),
  });
  const soloResult = await noPassword.until('pushUpdate');
  check(soloResult?.ok === true, '접속 비밀번호 없이도 관리자 키만으로 올릴 수 있음: ' + JSON.stringify(soloResult));
  check(fs.readFileSync(path.join(updateDir2, 'app-update.exe')).toString('utf8') === soloContent,
    '비밀번호 없이 올린 내용도 그대로 저장됨');
  check(noPassword.all('hello').length === 0, '비밀번호 없이는 번역 서버의 다른 기능(hello 등)은 안 옴');
  await wait(100);
  check(noPassword.socket.readyState === WebSocket.CLOSED,
    '비밀번호 없이 올리기를 마치면 접속이 바로 닫힘(오래 열어 두지 않음)');
  fs.rmSync(updateDir2, { recursive: true, force: true });

  // 비밀번호도 없고 관리자 키도 틀렸을 때 역시 접속을 오래 열어 두지 않습니다(자원 소모 방지).
  const noPasswordWrong = await connect(39767, { password: null });
  noPasswordWrong.send({
    type: 'pushUpdate', adminKey: 'wrong-key', version: '32',
    data: Buffer.from('x'.repeat(1200)).toString('base64'),
  });
  const wrongResult = await noPasswordWrong.until('pushUpdate');
  check(wrongResult?.error === 'unauthorized', '비밀번호 없이 보냈어도 관리자 키가 틀리면 거절');
  await wait(100);
  check(noPasswordWrong.socket.readyState === WebSocket.CLOSED,
    '관리자 키가 틀려도 응답 후 바로 닫힘');

  // 봇 자신의 소스 파일(caption-bridge.cjs, test-bridge.js)을 원격으로 올리기(관리자 키로 보호)
  admin.send({
    type: 'pushBotSource', adminKey: 'wrong-key', name: 'caption-bridge.cjs',
    data: Buffer.from('// 가짜').toString('base64'),
  });
  const sourceRejected = await admin.until('pushBotSource');
  check(sourceRejected?.error === 'unauthorized', '봇 소스 올리기도 관리자 키가 틀리면 거절');

  admin.send({
    type: 'pushBotSource', adminKey: 'admin-secret-1', name: '.env',
    data: Buffer.from('DISCORD_TOKEN=몰래-바꿔치기').toString('base64'),
  });
  const sourceInvalid = await admin.until('pushBotSource', 2);
  check(sourceInvalid?.error === 'invalid', '.env처럼 허용 목록에 없는 파일은 거절: ' + JSON.stringify(sourceInvalid));
  check(!fs.existsSync(path.join(sourceDir, '.env')), '.env는 실제로 쓰이지 않음');

  // index.js는 허용 목록에 있어(9차와 달리) 올릴 수 있고, 받아서 먼저 확인할 수도 있습니다.
  const newIndexSource = '// 새 index.js 내용 ' + 'q'.repeat(1200);
  admin.send({
    type: 'pushBotSource', adminKey: 'admin-secret-1', name: 'index.js',
    data: Buffer.from(newIndexSource).toString('base64'),
  });
  const indexAccepted = await admin.until('pushBotSource', 3);
  check(indexAccepted?.ok === true && indexAccepted?.name === 'index.js',
    'index.js도 올릴 수 있음: ' + JSON.stringify(indexAccepted));

  admin.send({ type: 'getBotSource', adminKey: 'wrong-key', name: 'index.js' });
  const getRejected = await admin.until('getBotSource');
  check(getRejected?.error === 'unauthorized', '봇 소스 받기도 관리자 키가 틀리면 거절');

  admin.send({ type: 'getBotSource', adminKey: 'admin-secret-1', name: '.env' });
  const getInvalid = await admin.until('getBotSource', 2);
  check(getInvalid?.error === 'invalid', '.env는 받을 수도 없음: ' + JSON.stringify(getInvalid));

  admin.send({ type: 'getBotSource', adminKey: 'admin-secret-1', name: 'index.js' });
  const getOk = await admin.until('getBotSource', 3);
  check(getOk?.ok === true && Buffer.from(getOk.data ?? '', 'base64').toString('utf8') === newIndexSource,
    '방금 올린 index.js를 그대로 받아 봄: ' + JSON.stringify({ ok: getOk?.ok, name: getOk?.name }));

  const newBridgeSource = '// 새 caption-bridge.cjs 내용 ' + 'z'.repeat(1200);
  admin.send({
    type: 'pushBotSource', adminKey: 'admin-secret-1', name: 'caption-bridge.cjs',
    data: Buffer.from(newBridgeSource).toString('base64'),
  });
  const sourceAccepted = await admin.until('pushBotSource', 4);
  check(sourceAccepted?.ok === true && sourceAccepted?.name === 'caption-bridge.cjs',
    '허용된 파일은 저장됨: ' + JSON.stringify(sourceAccepted));
  check(fs.readFileSync(path.join(sourceDir, 'caption-bridge.cjs'), 'utf8') === newBridgeSource,
    '올린 내용이 그대로 저장됨(봇을 다시 켜야 실제로 적용)');

  // 비밀번호 없이도(관리자 키만으로) 올릴 수 있고, 응답 후 바로 닫힙니다.
  const noPasswordSource = await connect(39767, { password: null });
  const newTestSource = '// 새 test-bridge.js 내용 ' + 'w'.repeat(1200);
  noPasswordSource.send({
    type: 'pushBotSource', adminKey: 'admin-secret-1', name: 'test-bridge.js',
    data: Buffer.from(newTestSource).toString('base64'),
  });
  const soloSource = await noPasswordSource.until('pushBotSource');
  check(soloSource?.ok === true, '비밀번호 없이도 봇 소스를 올릴 수 있음: ' + JSON.stringify(soloSource));
  check(fs.readFileSync(path.join(sourceDir, 'test-bridge.js'), 'utf8') === newTestSource,
    '비밀번호 없이 올린 소스도 그대로 저장됨');
  await wait(100);
  check(noPasswordSource.socket.readyState === WebSocket.CLOSED, '봇 소스를 올린 뒤에도 바로 닫힘');
  fs.rmSync(sourceDir, { recursive: true, force: true });

  // 관리자 화면에서 지금 접속한 사람을 보고, 필요하면 강제로 끊을 수 있습니다(관리자 키로 보호).
  const bob = await connect(39767, { role: 'receiver', name: '밥' });
  await bob.until('hello');
  admin.send({ type: 'adminListClients', adminKey: 'wrong-key' });
  const listRejected = await admin.until('adminClients');
  check(listRejected?.error === 'unauthorized', '접속자 목록도 관리자 키가 틀리면 거절');

  admin.send({ type: 'adminListClients', adminKey: 'admin-secret-1' });
  const list = await admin.until('adminClients', 2);
  check(list?.ok === true && Array.isArray(list.clients), '접속자 목록을 받음: ' + JSON.stringify(list));
  const bobEntry = (list.clients || []).find((c) => c.name === '밥');
  check(Boolean(bobEntry) && bobEntry.role === 'receiver', '목록에 이름과 종류가 들어 있음: ' + JSON.stringify(bobEntry));
  check(list.clients.every((c) => typeof c.id === 'number'), '각 접속마다 번호(id)가 있음');

  admin.send({ type: 'adminKick', adminKey: 'wrong-key', id: bobEntry.id });
  const kickRejected = await admin.until('adminKick');
  check(kickRejected?.error === 'unauthorized', '접속 끊기도 관리자 키가 틀리면 거절');

  admin.send({ type: 'adminKick', adminKey: 'admin-secret-1', id: 999999 });
  const kickMissing = await admin.until('adminKick', 2);
  check(kickMissing?.error === 'not-found', '없는 번호를 끊으려 하면 안내');

  const kickedNotice = bob.until('kicked');
  admin.send({ type: 'adminKick', adminKey: 'admin-secret-1', id: bobEntry.id });
  const kickOk = await admin.until('adminKick', 3);
  check(kickOk?.ok === true, '관리자가 접속을 끊을 수 있음');
  check(Boolean(await kickedNotice), '끊기 전에 끊긴 사람에게 안내를 보냄');
  await wait(200);
  check(bob.socket.readyState === WebSocket.CLOSED, '끊으면 실제로 접속이 닫힘');

  admin.send({ type: 'adminListClients', adminKey: 'admin-secret-1' });
  const listAfter = await admin.until('adminClients', 3);
  check(!(listAfter.clients || []).some((c) => c.name === '밥'), '끊긴 사람은 목록에서 빠짐');

  pushBridge.close();

  const guarded = startCaptionBridge({ port: 39766, password: PASSWORD });
  await wait(300);
  const plain = await connect(39766);
  check((await plain.until('hello'))?.voice === false, '음성인식이 없으면 마이크 미지원');
  for (let i = 0; i < 5; i += 1) {
    const wrong = await connect(39766, { password: 'wrong-pass' });
    await wrong.until('error');
  }
  const after = await connect(39766);
  const blocked = await after.until('error');
  check(Boolean(blocked) && blocked.message.includes('시도') && after.all('hello').length === 0,
    '5번 틀리면 맞는 비밀번호도 잠시 차단');
  guarded.close();

  // 게임·영상 같은 "소스"의 소리를 인식·번역하는 기능(1단계: 나만 보기). index.js가
  // translateSource를 안 넣어 주면 꺼져 있고, 넣어 주면 보낸 사람에게만 결과가 옵니다.
  const noSource = startCaptionBridge({ port: 39768, password: PASSWORD });
  await wait(300);
  const noSourceClient = await connect(39768);
  await noSourceClient.until('hello');
  check(noSourceClient.all('hello')[0]?.sourceTranslation === false, '지원 안 하면 hello에 꺼짐으로 표시');
  noSourceClient.send({
    type: 'sourceVoice', id: 's1', source: '게임', language: 'ko',
    audio: Buffer.alloc(32000).toString('base64'),
  });
  const unsupported = await noSourceClient.until('sourceTranslation');
  check(unsupported?.error === 'unsupported', 'translateSource가 없으면 지원 안 함으로 답함');
  noSource.close();

  const heardSources = [];
  const sourceBridge = startCaptionBridge({
    port: 39769, password: PASSWORD,
    translateSource: async (pcm, language, source) => {
      heardSources.push([pcm.length, language, source]);
      return { text: '가자', translation: '走吧', engine: 'PC 모델' };
    },
  });
  await wait(300);
  const a1 = await connect(39769, { role: 'receiver' });
  const a2 = await connect(39769, { role: 'receiver' });
  await a1.until('hello');
  await a2.until('hello');
  check(a1.all('hello')[0]?.sourceTranslation === true, '지원하면 hello에 켜짐으로 표시');
  // 방·지정 없이도(VRC 모드 여부와 무관하게) 바로 쓸 수 있습니다.
  a1.send({
    type: 'sourceVoice', id: 's2', source: '유튜브', language: 'zh',
    audio: Buffer.alloc(32000).toString('base64'),
  });
  const result = await a1.until('sourceTranslation');
  check(result?.original === '가자' && result?.text === '走吧' && result?.engine === 'PC 모델' && result?.source === '유튜브',
    '소스 번역 결과를 그대로 돌려줌: ' + JSON.stringify(result));
  check(heardSources.length === 1 && heardSources[0][1] === 'zh' && heardSources[0][2] === '유튜브',
    '소리·언어·소스 이름이 그대로 전달됨');
  await wait(200);
  check(a2.all('sourceTranslation').length === 0, '다른 사람에게는 새어 나가지 않음(1단계: 나만 보기)');
  sourceBridge.close();

  console.log(`\n결과: ${passed}개 통과, ${failed}개 실패`);
  process.exit(failed ? 1 : 0);
}

main().catch((error) => {
  console.error('시험 중 오류:', error);
  process.exit(1);
});
