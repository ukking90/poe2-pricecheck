# Exiled Exchange 2 분석 요약

이 앱이 무엇을 EE2 에서 가져오고 무엇을 바꿨는지 정리한 문서.

- 분석 대상: Exiled Exchange 2(MIT), 커밋 `dc2a099b925dd3812540d1cf4188a3da0a8f68ea`
- 아래 파일 경로는 그 저장소 기준이다.
- "실측"은 2026-12-15 이 맥에서 직접 확인한 값이고, "추정"은 확인하지 않은 것이다.

## 1. 전체 구조

| EE2 (Electron + Vue) | 이 앱 (Swift) |
|---|---|
| `main/`: 전역 단축키, 게임 창 감지, 클립보드, 오버레이 창 | `Sources/PoE2PriceCheck/`: Carbon 단축키, CGEvent 로 Ctrl+C 한 번, NSPanel |
| `renderer/src/parser/`: 템 텍스트 파서 | `Sources/PriceCore/ItemParser.swift`, `StatMatcher.swift` |
| `renderer/src/web/price-check/`: 필터 만들기, 거래소 조회, 화면 | `TradeQuery.swift`, `TradeClient.swift`, `Pricer.swift`, AppKit 창 |
| `renderer/public/data/{lang}/*.ndjson`: 아이템·스탯 사전(언어별) | `tools/build_data.py` 로 `Resources/data/{ko,en}.tsv` 로 줄여 씀 |

EE2 는 Electron 이라 대기 중에도 Chromium 프로세스 여러 개가 떠 있다. 이 앱은 메뉴바 프로세스 하나다.

## 2. 클립보드 처리

- **복사 키**
  - EE2 는 `Ctrl + C` 에 "옵션 보기 키"를 합쳐 보낸다.
  - 그런데 그 키를 사실상 `Ctrl` 로 고정해 두어서 결과는 Ctrl+C 다(`main/src/shortcuts/Shortcuts.ts:283-287`).
  - 이 앱은 설정에서 Ctrl+C(기본)와 Ctrl+Alt+C(고급 복사) 중 고른다.
- **기다리기**
  - EE2 는 클립보드를 48ms 간격으로 최대 500ms 동안 본다(`main/src/shortcuts/HostClipboard.ts:4-5`).
  - 이 앱은 `changeCount` 를 30ms 간격으로 최대 0.6초 동안 본다.
- **복원**
  - EE2 는 읽은 뒤 이전 클립보드 글자를 되돌린다.
  - 이 앱은 글자 말고 다른 형식(이미지 등)까지 통째로 저장했다가 되돌린다.
- **게임 규칙**
  - 키 한 번에 게임 동작 하나(Ctrl+C 한 번)만 보낸다.
  - 게임 메모리·파일·패킷은 건드리지 않는다.

## 3. 템 텍스트 파서

- **구역 나누기**
  - `--------` 줄로 구역을 나눈다.
  - 구역마다 파서 목록을 차례로 돌리고, 처음 성공한 파서가 그 구역을 먹는다(`renderer/src/parser/Parser.ts:130`, `:187`, `SECTION_PARSED`).
  - 이 앱은 같은 구역에서 "작은 정보(레벨·퀄리티 등)"와 "무기·방어 수치"를 둘 다 읽게 했다. EE2 식으로 첫 성공에서 멈추면 한 구역에 섞인 퀄리티 줄 때문에 DPS 를 놓쳤다(테스트로 확인).
- **첫 구역**
  - 첫 구역은 `아이템 종류:` / `아이템 희귀도:` / 이름 / 바탕 템 순서다.
  - 한국어 고정 문구는 EE2 `renderer/public/data/ko/client_strings.js` 에서 옮겼다(`ClientStrings.swift`).
- **고급 복사 머리줄**
  - 형식은 `{ 접두어 속성 부여 "이름" (등급: 1) — 태그 }` 다.
  - 한국어 정규식은 `client_strings.js:159` `MODIFIER_LINE` 에 있다.
  - 이 앱은 등급(tier)과 값 범위 `56(50-70)` 을 읽어 최소·최대로 쓴다.
- **옵션 종류 표식**
  - 간단 복사에서 ` (implicit)`·` (rune)`·` (desecrated)` 같은 표식은 한국어 클라이언트에서도 영어로 붙는 것으로 EE2 가 처리한다(`parser/advanced-mod-desc.ts`).
  - 실제 한국어 클라이언트 복사본으로는 확인하지 않았다(**추정**).
- **스탯 맞추기**
  - EE2 는 숫자를 `#` 로 바꾼 문장으로 스탯 사전을 찾는다(`parser/stat-translations.ts`).
  - 이 앱도 같은 방식이다. 숫자 일부를 그대로 두는 조합까지 시도하고, "감소 → 증가 음수" 같은 negate 매처를 처리한다.

## 4. 거래소 조회

- **주소**
  - 언어가 ko 면 `poe.kakaogames.com` 이고, 나머지는 `www.pathofexile.com` 이다(`renderer/src/web/Config.ts:104`).
- **검색**
  - `POST /api/trade2/search/{리그}` (`price-check/trade/pathofexile-trade.ts:1295`).
- **매물**
  - `GET /api/trade2/fetch/{id,…}?query={검색 id}` 로, 한 번에 10개까지 받는다(`pathofexile-trade.ts:1339`).
- **화폐 교환**
  - `POST /api/trade2/exchange/{리그}` 에 `engine: "new"` 와 have/want 를 보낸다(`price-check/trade/pathofexile-bulk.ts:79`).
- **카카오 거래소 차이(실측)**
  - 리그 id 는 해외와 같다(`Conquerors of Wraeclast`).
  - 템 이름(name/type)은 **한국어로 보내야 한다**. 영어로 보내면 `Unknown item name` 이 돌아온다.
  - 로그인 쿠키 없이도 검색·매물 조회가 됐다.
- **레이트리밋**
  - EE2 는 `x-rate-limit-rules` 와 각 규칙의 `-ip`·`-ip-state` 헤더를 읽어 대기열을 맞춘다(`price-check/trade/common.ts:63-70`, `trade/RateLimiter.ts`).
  - 이 앱도 같은 헤더를 따른다(`RateLimiter.swift`).
  - 카카오 검색 실측 규칙: `5:10:60,15:60:300,30:300:1800,600:21600:3600`.
  - 429 를 받으면 Retry-After 만큼 막는다.
  - 미리보기는 3초 넘게 기다려야 하면 기다리지 않고 "몇 초 뒤 다시"를 보여 준다.

## 5. 필터(검색 조건) 고르기

- **EE2**
  - 희귀템 옵션 필터를 기본으로 꺼 둔다(`price-check/filters/create-stat-filters.ts:361` 기본값 `disabled = true`).
  - "정확히" 쪽에서는 등급 1~2 옵션만 켠다(`create-stat-filters.ts:150-155`).
  - 어느 옵션이 값을 올리는지는 사용자가 골라야 한다.
- **이 앱** (`TradeQuery.swift`)
  - **무기**: 물리·원소·전체 DPS 가운데 하나를 85% 이상으로 건다. 무기 자체 옵션(물리 피해 % 증가 등)은 DPS 에 이미 들어 있어 따로 걸지 않는다.
  - **방어구**: 최종 방어·회피·에너지 보호막 값을 85% 이상으로 건다.
  - **원소 저항**: 합계 pseudo 하나로 묶는다.
  - **나머지**: 옵션별 무게표에서 희귀템은 상위 4개, 마법템은 상위 2개를 켠다.
  - **결과가 0건일 때**: 가장 약한 조건 하나를 빼고 한 번 더 찾는다.
  - 무게표는 고정값이다. 실제 매물 가격으로 얻은 값이 아니다(`simplified:` 주석 있음).

## 6. 시세(poe.ninja)

- **EE2**
  - 자체 중계 서버 `api.exiledexchange2.dev` 를 거쳐 poe.ninja 데이터를 받는다(`renderer/src/web/background/Prices.ts:173-200`).
- **이 앱**
  - 중계를 쓰지 않고 poe.ninja 를 직접 부른다.
  - 화폐류: `poe.ninja/poe2/api/economy/exchange/current/overview?league=…&type=Currency|Runes|Essences|…`. 값은 디바인 단위다.
  - 고유템: `poe.ninja/poe2/api/economy/stash/current/item/overview?league=…&type=UniqueWeapons|UniqueArmours|…`.
  - 받은 값은 메모리에 5분만 두고, 디스크에 저장하지 않는다(사용자 요청: 시세는 자주 바뀜).

## 7. 한국어 지원 정리

| 항목 | 내용 |
|---|---|
| 거래소 | `poe.kakaogames.com` 자동(템 텍스트가 한국어일 때). 설정에서 주소를 바꿀 수 있음 |
| 이름 | 검색할 때 한국어 이름을 그대로 보냄(카카오 거래소 요구) |
| 스탯 | EE2 한국어 사전(`data/ko/stats.ndjson`)을 TSV 로 줄여 씀(ko.tsv 약 0.9MB, 스탯 3,134개, 아이템 4,521개) |
| 화면 | 판정(버려/팔아/비쌈!), 화폐 이름(엑잘·카오스·디바인), 상대 시간 모두 한국어 |
| 언어 판별 | 첫 줄이 `아이템 종류:` 면 한국어, `Item Class:` 면 영어 |

## 8. 일부러 옮기지 않은 것

- **오버레이 웹뷰·위젯(지도 검사, 스톱워치 등)**: 가볍게 원칙 때문에 시세 확인만 남겼다.
- **EE2 중계 서버**: 남의 서버 부담을 피하고 의존을 줄이려고 쓰지 않았다.
- **게임 창 위치 추적(창 핸들 감시)**: 마우스 위치 옆에 띄우는 것으로 대신했다. 폴링이 없다.
