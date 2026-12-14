# Caption Translator

한국어 / 중국어 / 영어 실시간 음성 번역 자막 시스템입니다. Discord 음성 채널의 대화를 실시간으로 인식·번역해서 각자의 기기에 자막으로 보여줍니다.

이 저장소는 아래 세 프로젝트를 하나로 모은 모노레포입니다. 각각 독립적으로 설치/실행합니다.

| 폴더 | 설명 |
| --- | --- |
| [`bot-bridge/`](bot-bridge) | Discord 봇 + 음성 인식(STT) + 번역. 그룹마다 각자 자신의 봇으로 실행합니다. |
| [`pc-receiver/`](pc-receiver) | Windows용 자막 수신 클라이언트. VR(OpenVR) 오버레이, RTSS 오버레이, VRChat 연동 지원. |
| [`ios-app/`](ios-app) | iOS / Android 자막 수신 앱 소스. GitHub Actions로 IPA/APK를 빌드합니다. |

## 시작하기

1. 그룹의 대표 1명이 `bot-bridge`를 실행할 서버(또는 상시 켜진 PC)를 준비하고, 자신만의 Discord 봇 토큰으로 봇을 띄웁니다.
2. 그룹원들은 각자 플랫폼에 맞는 수신 클라이언트를 설치합니다.
   - PC: [`pc-receiver`](pc-receiver) README 참고
   - iPhone / Android: [`ios-app`](ios-app) README 참고
3. 봇이 표시하는 주소/비밀번호를 클라이언트에 입력하면 연결됩니다.

각 폴더의 README에 더 자세한 설치 방법이 있습니다.

## 라이선스 / 주의사항

- 각 클라이언트는 공개 빌드 기준으로 서버 주소가 내장되어 있지 않습니다. 첫 실행 시 직접 입력해야 합니다.
- 비밀 값(Discord 토큰, 관리자 키, 서버 주소 등)은 어떤 경우에도 이 저장소에 커밋하지 마세요. `.env` 파일은 각 폴더의 `.gitignore`로 제외됩니다.
