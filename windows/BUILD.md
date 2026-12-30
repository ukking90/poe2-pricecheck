# 윈도우판 만들기 (개발자용)

맥에서 빌드·시험하고 윈도우용 설치 파일까지 만든다.

## 왜 C#/.NET 10 + WPF 인가

| | C#/.NET + WPF (고름) | Swift 를 윈도우에서 |
|---|---|---|
| 맥에서 윈도우용 빌드 | 된다(`EnableWindowsTargeting`) | 맥에서 윈도우용을 만드는 공식 방법을 찾지 못했다(2026-12 확인). 윈도우 SDK 가 따로 있어야 한다 |
| 계산부 시험 | 맥에서 `dotnet test` 가 그대로 돈다 | 계산부는 그대로지만 파일 잠금(flock)·malloc·URLSession 부분을 윈도우용으로 고쳐야 한다 |
| 화면·트레이·단축키 | WPF 와 윈도우 API 를 바로 쓴다 | Swift 에 딸려 오는 윈도우 화면 도구가 없어 Win32 를 손으로 엮어야 한다 |
| 대가 | 계산부를 다시 썼다 → 맥 결과와 37,817건을 맞대 확인(`tests/parity/RESULT.md`) | — |

.NET 10 은 지금의 장기 지원판(LTS, 2028-11 까지)이다.

## 준비물

- .NET SDK 10, vpk(Velopack) 1.2.161, python3. 길(PATH)에 없으면 `~/.local/share/poe2-win-tools/{dotnet,vpk}` 에서 찾는다.
- vpk 설치: `dotnet tool install vpk --version 1.2.161 --tool-path ~/.local/share/poe2-win-tools/vpk`

## 새 버전 내기

1. `Directory.Build.props` 의 `<Version>` 을 올리고 `CHANGELOG.md` 에 `## 버전` 과 바뀐 점을 적는다.
2. `windows/release.sh` — 시험 → 빌드 → 라이선스·개인 정보 검사 → 설치 파일·zip·업데이트 파일. `windows/dist/upload/` 에 모인다. **아무것도 올리지 않는다.**
3. `windows/upload.sh` — 무엇을 어디에 올릴지 보여 주기만 한다. 정말 올리려면 push 한 뒤 `--really-upload` 를 붙인다. 그때도 초안(draft)으로만 올라간다.
   올릴 파일 5개가 다 있고, `releases.win.json` 이 이번 버전의 묶음을 가리키고, 지금 커밋으로 만든 것(`dist/commit.txt`)일 때만 한다.
   올라간 파일의 이름·크기·SHA-256 을 이 컴퓨터의 것과 맞춰 보고, 빠지거나 덜 올라간 것은 다시 올린다. 끝내 안 맞으면 실패로 끝난다.
4. `windows/upload.sh --publish` — 한 번 더 맞춰 보고 모두 같을 때만 공개한다. 공개해야 앱들이 새 버전을 본다. GitHub 화면에서 Publish 를 누르면 이 확인을 건너뛰게 된다.
   **공개하면 0.3.1 이상은 다음에 켤 때 저절로 그 버전이 된다.** 공개하기 전에 윈도우에서 켜지는지 본다.

시험용 변수(`VERSION`·`NOTES`·`UPDATE_REPOSITORY`·`UPDATE_TEST`)가 남아 있으면 `release.sh` 가 멈추고, 시험용 조종 코드가 든 묶음이면 `upload.sh` 가 멈춘다.

저장소 주소는 `Directory.Build.props` 의 `<UpdateRepository>` 한 곳에만 있다. 주소에 `__` 가 들어 있으면(아직 정하지 않음) 앱은 업데이트를 확인하지 않고, `upload.sh` 는 멈춘다.
한번 나눠 준 앱은 그때의 주소를 계속 보므로, 저장소 이름을 바꾸면 GitHub 이 옛 주소를 새 주소로 넘겨 주는 동안만 이어진다.

## 업데이트 방식

- 켤 때 새 버전이 있으면 저절로 받아 적용하고 다시 켠다. 켜 둔 동안에는 하루 한 번 묻기만 하고, 적용은 누를 때나 다음에 켤 때 한다.
  적용을 시작하기 전에 그 버전을 설정 폴더의 `update-tried.txt` 에 적는다. 다시 켜졌는데 그 버전이 아니면 실패로 보고, 같은 버전은 저절로 다시 하지 않는다.
  설치 폴더에 쓸 수 없는 곳(관리자 허락 창이 뜨는 곳)에서도 저절로 하지 않는다.
- Velopack 과 공개 GitHub Releases 를 쓴다. 맥에서 설치 파일까지 만들 수 있고, 바꿔 끼우기·실패하면 되돌리기·윈도우 앱 목록 등록을 이미 많은 앱이 쓰는 코드가 한다.
  윈도우 PC 가 없어 직접 만든 바꿔 끼우기 코드를 확인할 수 없는 점이 가장 큰 까닭이다.
- 바뀐 부분만 받는 방식(delta)은 쓰지 않는다. Velopack 1.2.161 은 합쳐 만든 결과의 해시를 확인하지 않는다(`src/bins/src/commands/patch.rs` 에 주석 처리돼 있음).
  늘 전체(약 75MB)를 받아 릴리스 목록의 SHA-256 과 맞춰 본다. Velopack 이 한 번, 적용 바로 전에 앱이 한 번 더 본다.
- 앱에 토큰이 없다. 릴리스 목록은 GitHub API(토큰 없이 한 주소에서 한 시간 60번), 파일은 공개 다운로드 주소로 받는다.
- **남는 위험**: 파일에 서명이 없다. 해시는 파일과 같은 곳(릴리스)에 있으므로, 저장소 계정이 뚫리면 목록과 파일을 함께 바꾼 가짜 업데이트를 앱이 가려내지 못한다.
  **켤 때 저절로 적용하므로(0.3.1부터) 그런 가짜는 사용자가 아무것도 누르지 않아도, 앱을 켜기만 하면 모든 사용자에게 깔린다.** 누를 때만 하던 때보다 위험이 크다. 잘못 만든 버전도 그만큼 빨리 퍼진다.
  계정에 2단계 인증을 켜고, 올리기 권한이 있는 토큰을 만들지 않는 것이 지금의 방어다. 더 막으려면 코드 서명 인증서를 사서 `vpk pack --signParams` 로 서명한다.

## 시험

```sh
dotnet test windows/tests/PriceCore.Tests
windows/tests/parity/run.sh             # Swift 계산부와 결과 비교(맥에서만, 거래소를 부르지 않음)
windows/tests/update/run.sh <작업 폴더>  # 시험용 0.2.0~0.2.2 를 만들어 가짜 GitHub 에서 업데이트(Wine)
windows/tests/upload/run.sh             # upload.sh 가 지금 커밋으로 만든 파일이 다 올라간 것을 확인한 뒤에만 공개하는지(가짜 gh)
windows/tests/update/real.sh <작업 폴더> 0.2.0 0.2.1   # 공개한 뒤: 진짜 GitHub 에서 앞 버전을 받아 깔고 뒤 버전으로 업데이트(Wine)
dotnet run --project windows/src/PriceCli -- <템 텍스트 파일> [리그] [--detail]   # 실제 조회
```

## 구조

| 위치 | 내용 |
|---|---|
| `src/PriceCore/` | 계산부(맥 앱 `Sources/PriceCore` 를 옮김). 화면과 무관 |
| `src/PoE2PriceCheck/` | 트레이 앱(WPF). 복사 키 `CopyKeys.cs`, 클립보드 `ClipboardKeeper.cs`, 업데이트 `Updater.cs`, 윈도우 켤 때 저절로 시작 `StartAtLogin.cs`, 디바인 노래 `DivineSongPane.cs`(규칙은 `PriceCore/DivineSong.cs`) |
| `src/PriceCli/` | 명령줄 도구. 적정가 실시간 검증(`--fair … --eval N --save`) |
| `tests/PriceCore.Tests/` | 맥 시험 100건을 옮긴 것 + 새로 생긴 조각. 맥의 화면 시험 2건(글이 잘리는지)은 AppSmoke 에 있다 |
| `tests/parity/` | Swift·C# 결과 비교 |
| `tests/AppSmoke/` | 창·클립보드·단축키·암호화를 윈도우 API 로 확인하는 프로그램. `Regression.cs` 는 검증에서 나온 문제의 재현. 배포물에는 없다 |
| `tests/update/` | 설치·업데이트·시작 등록·제거 시험 |
| `licenses/` | 함께 나눠 주는 것들의 라이선스. `tools/check_licenses.py` 가 빠진 것을 잡는다. Velopack 버전을 올리면 `tools/rust_licenses.py` 로 Rust 꾸러미 것을 다시 모은다 |

데이터(`Resources/data`)와 고정 파일(`Tests/PriceCoreTests/Fixtures`)은 저장소의 원본을 빌드 때 가져다 쓴다.
`tests/parity/swift/Sources/PriceCore` 는 맥 앱 계산부를 가리키는 심볼릭 링크다.

맥 시험과 이름이 다른 것: `testCopySettingMigration` → `CopySettingDefaultIsAdvanced`. 옛 설정을 옮기는 기능이 윈도우판에 없어 기본값 확인만 옮겼다.

## 맥 앱보다 엄격한 것

- 자리를 잡고 기다리던 거래소 요청도 보내기 직전에 차단을 다시 확인한다.
- 거래소 차단이 풀리는 때를 파일(`trade-wait.json`)에 적어 앱을 다시 켜도 지킨다.

## AppSmoke 돌리기

윈도우 PC 에서: `dotnet run --project windows/tests/AppSmoke -- shots` (약 4분. 그동안 키보드·마우스를 만지지 않는다)

맥에서는 Wine 으로 돌릴 수 있다. 따로 만든 병(WINEPREFIX)에 `HKCU\Software\Wine\Drivers` 의 `Graphics=null` 을 넣으면 화면에 창이 뜨지 않는다.
한글을 보려면 그 병에 "Malgun Gothic" 이름의 글꼴이 있어야 한다.

Wine 은 진짜 윈도우가 아니다. 여기서 통과해도 `CHECKLIST.md` 는 윈도우 PC 에서 따로 해야 한다.
