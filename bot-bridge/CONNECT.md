# 기존 디스코드 봇에 아이폰 자막 앱 연결하기

```
디스코드 → 봇(index.js) → stt.py 음성인식 → 아이폰 앱(번역·표시) → 봇 → 텍스트 채널
```

아이폰이 연결되지 않았거나 4초 안에 답하지 않으면 봇의 기존 번역을 그대로 씁니다.

## 1. 파일과 패키지

1. `caption-bridge.cjs`를 `index.js`가 있는 폴더에 넣습니다.
2. 그 폴더에서 `npm install ws`를 실행합니다.

## 2. .env에 추가

```
APP_PASSWORD=
WS_PORT=8765
```

`APP_PASSWORD`는 직접 정하는 6자 이상의 영문·숫자·기호(`#` 제외)입니다.

## 3. index.js 수정

시작할 때 한 번 (`.env`를 읽은 뒤):

```js
// CommonJS
const { startCaptionBridge } = require('./caption-bridge.cjs');
// ESM이면 위 줄 대신:  import bridgeModule from './caption-bridge.cjs';
//                      const { startCaptionBridge } = bridgeModule;

const captionBridge = process.env.APP_PASSWORD
  ? startCaptionBridge({ port: Number(process.env.WS_PORT || 8765), password: process.env.APP_PASSWORD })
  : null;
```

인식 결과를 텍스트 채널에 올리기 직전 (`res`와 말한 사람 이름 `name`이 있는 곳):

```js
let translation = res.translation;
if (captionBridge && ['zh', 'ko'].includes(res.lang)) {
  const fromPhone = await captionBridge.translate({ speaker: name, text: res.text });
  if (fromPhone) translation = fromPhone;
}
```

메시지를 만들 때 `res.translation` 대신 `translation`을 씁니다. 한국어를 말한 경우
아이폰의 번역은 중국어이므로, 화면의 대상 언어 표시는 `zh`가 되어야 합니다.

중국어 친구들의 말은 `stt.py`의 대상 언어 설정과 관계없이 아이폰이 한국어로 번역합니다.
`TRANSLATE_URL`은 비워 둡니다.

## 4. 아이폰

1. 같은 공유기의 Wi-Fi에 연결합니다.
2. 앱의 **연결**에서 봇 창에 표시된 주소와 `APP_PASSWORD`를 입력합니다.
3. 번역하려면 앱이 화면에 켜져 있어야 합니다.
4. Windows 방화벽 창이 뜨면 Node.js를 **개인 네트워크**에만 허용합니다.

연결은 암호화되지 않으므로 믿을 수 있는 집 네트워크에서만 사용하고,
공유기에서 이 포트를 외부에 열지 않습니다.

## 본 PC 번역 수신 앱 (예정)

같은 주소에 접속해 `{"type":"translation", id, speaker, original, text, direction}`을 받습니다.
같은 `id`가 다시 오면(의역 완료) 이전 내용을 바꿉니다. 헤더 `X-App-Password` 또는
첫 메시지 `{"type":"auth","password":"..."}`로 인증합니다. 아이폰이 기본 화면일 때만 전달합니다.
