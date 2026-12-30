#!/bin/bash
# 업데이트를 처음부터 끝까지 시험한다: 시험용 0.2.0·0.2.1·0.2.2 를 만들고, 가짜 GitHub(이 컴퓨터 안)에서 받게 해 Wine 에서 설치·업데이트·제거한다.
# 사용: windows/tests/update/run.sh <작업 폴더>   (한 번 만든 시험용 묶음은 다시 쓴다. 새로 만들려면 폴더를 지운다)
# WINE(실행 파일)과 WINEPREFIX(시험용으로 따로 만든 병)가 있어야 한다. 창이 화면에 뜨지 않게 병의 Graphics 드라이버를 null 로 둔다.
# 진짜 GitHub·거래소는 부르지 않는다.
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd); win=$(cd "$here/../.." && pwd); work=$1; port=18941
export WINEDEBUG=-all
fail=0; check() { if [[ "$2" == "$3" ]]; then echo "[통과] $1"; else echo "[실패] $1 — '$2' (기대 '$3')"; fail=$((fail + 1)); fi; }
has() { if grep -qF -- "$3" <<<"$2"; then echo "[통과] $1"; else echo "[실패] $1 — '$2' 에 '$3' 없음"; fail=$((fail + 1)); fi; }

for v in 0.2.0 0.2.1 0.2.2; do
  if [[ ! -f "$work/$v/upload/releases.win.json" ]]; then
    VERSION=$v NOTES="시험 $v" UPDATE_REPOSITORY="http://127.0.0.1:$port/test/poe2" UPDATE_TEST=true OUT="$work/$v" \
      "$win/release.sh" --skip-tests > "$work/build-$v.log" 2>&1 || { echo "$v 만들기 실패"; tail -5 "$work/build-$v.log"; exit 1; }
  fi
done
[[ -d "$work/smoke" ]] || dotnet build "$win/tests/AppSmoke" -o "$work/smoke" -v q -clp:NoSummary
ls -l "$work"/0.2.?/upload/*.nupkg | awk '{print $5, $NF}' | sed "s|$work/||"

c="$WINEPREFIX/drive_c"; user=$(ls "$c/users" | grep -vE '^(Public|Default)$' | head -1); home="$c/users/$user"; whome="C:\\users\\$user"
root="$home/AppData/Local/PoE2PriceCheck"; data="$home/AppData/Roaming/PoE2PriceCheck"; menu="$home/AppData/Roaming/Microsoft/Windows/Start Menu/Programs/PoE2 시세 확인.lnk"
tmp="$home/AppData/Local/Temp"; log="$tmp/poe2-update-test/log.txt"; exe="$whome\\AppData\\Local\\PoE2PriceCheck\\current\\PoE2PriceCheck.exe"
wine() { "$WINE" "$@" >/dev/null 2>&1; }
python3 "$here/server.py" $port "0.2.0=$work/0.2.0/upload" "0.2.1=$work/0.2.1/upload" "0.2.2=$work/0.2.2/upload" & server=$!
trap 'kill $server 2>/dev/null; "${WINE}server" -k 2>/dev/null' EXIT
set_() { curl -s "http://127.0.0.1:$port/__set?$1" >/dev/null; }
requests() { curl -s "http://127.0.0.1:$port/__log" | python3 -c 'import json,sys; r=json.load(sys.stdin); print(" ".join(x["path"].split("/")[-1] for x in r)); print("토큰:", [x["auth"] for x in r if x["auth"]] or "없음")'; }
running() { pgrep -f 'current\\PoE2PriceCheck.exe' | wc -l | tr -d ' '; }
# 명령을 주고, 로그에 바라는 말이 새로 나올 때까지 기다린다
say() { local n=$(wc -l < "$log"); echo "$1" > "$tmp/poe2-update-test/cmd.txt"; for _ in $(seq ${3:-100}); do sleep 0.3; tail -n +$((n + 1)) "$log" | grep -qF -- "$2" && break; done; tail -n +$((n + 1)) "$log"; }
install() { # 처음부터 깨끗하게 $1 버전 설치하고 켠다
  "${WINE}server" -k 2>/dev/null; rm -rf "$root" "$data" "$tmp/poe2-update-test" "$menu"; mkdir -p "$data" "$c/t"
  # 거래소를 부르지 않게 닿지 않는 주소를 넣어 둔다
  echo '{"league": "", "tradeHost": "127.0.0.1:9", "checkForUpdates": true, "previewSeconds": 7}' > "$data/settings.json"
  echo '{"slots":{"boots":{"savedAt":"2026-12-16T14:48:21Z","text":"내 장비"}},"version":1}' > "$data/my-gear.json"; echo 잠긴값 > "$data/poesessid.dat"
  echo "사용자가 넣어 둔 노래" > "$data/divine-power.mp3"
  cp "$work/$1/upload/PoE2PriceCheck-win-Setup.exe" "$c/t/setup.exe"; wine 'C:\t\setup.exe' --silent; start "$exe"; }
start() { "$WINE" "$1" >/dev/null 2>&1 & for _ in $(seq 60); do sleep 0.3; grep -q 켜짐 "$log" 2>/dev/null && break; done; }
wait_log() { for _ in $(seq ${2:-100}); do sleep 0.3; grep -qF -- "$1" "$log" && return; done; } # 로그에 그 말이 나올 때까지(거의 ${2:-100}×0.3초)
stop() { "${WINE}server" -k 2>/dev/null; sleep 0.5; }
ons() { grep -c 켜짐 "$log"; }
runkey='HKCU\Software\Microsoft\Windows\CurrentVersion\Run'; approved='HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
listed() { "$WINE" reg query "$1" /v PoE2PriceCheck 2>/dev/null | tr -d '\r' | sed -n 's/^ *PoE2PriceCheck  *REG_[A-Z]*  *//p'; } # 시작 목록에 적힌 것
boot() { stop; rm -f "$log"; wine wineboot; for _ in $(seq 60); do sleep 0.3; grep -q 켜짐 "$log" 2>/dev/null && break; done; } # 윈도우를 껐다 켠 것처럼: 시작 목록에 있는 것만 켜진다
# 0.2.0 을 깔고 끈 다음, 그 뒤에 일어날 일을 정해 놓고($1) 새로 켠다
fresh() { set_ "mode=ok&show=0.2.0"; install 0.2.0; stop; rm -f "$log" "$tmp/poe2-update-test/window.txt"; set_ "$1"; requests > /dev/null; start "$exe"; }
kept() { check "$1" "$(cd "$data" && cat settings.json my-gear.json poesessid.dat divine-power.mp3 | shasum)" "$before"; }

echo "== 설치와 확인"; set_ "mode=ok&show=0.2.0"; install 0.2.0
before=$(cd "$data" && cat settings.json my-gear.json poesessid.dat divine-power.mp3 | shasum)
check "시작 메뉴 바로 가기" "$([[ -f "$menu" ]] && echo 있음)" 있음
has "설치된 버전으로 켜짐" "$(cat "$log")" "[0.2.0] 켜짐 Idle"
wait_log Checking 20; sleep 2
has "켜자마자 확인, 최신이면 그대로" "$(tail -1 "$log")" "[0.2.0] Idle"
check "최신이면 받지도 다시 켜지도 않음" "$(requests | head -1 | grep -c nupkg) $(ons)" "0 1"

echo "== 켜 둔 동안의 확인: 알리기만"
set_ show=0.2.1
has "새 버전을 알아봄" "$(say check Available)" "Available 0.2.1"
sleep 4; check "저절로 받지 않음" "$(requests | head -1 | grep -c nupkg)" 0
check "저절로 바꾸지 않음(받아 둔 묶음)" "$(ls "$root/packages" | grep -c 0.2.1)" 0

echo "== 잘못된 상황"
set_ mode=limit;    has "호출 한도" "$(say check 한도)" "GitHub 호출 한도에 걸렸어요"
set_ mode=down;     has "GitHub 이 막힘" "$(say check 연결)" "인터넷이나 GitHub 에 연결하지 못했어요"
set_ mode=nohash;   has "해시 없는 릴리스 거절" "$(say check SHA)" "SHA-256 이 없어"
set_ mode=insecure; has "HTTPS 가 아닌 주소 거절" "$(say check HTTPS)" "HTTPS 가 아닌"
set_ mode=slow;     has "30초 넘게 답이 없으면 그만둠" "$(say check 연결 150)" "연결하지 못했어요"
set_ mode=corrupt;  has "새 버전 다시 보임" "$(say check 'Available 0.2.1 0% ')" "Available 0.2.1"
has "깨진 파일 거절" "$(say update '깨졌거나' 200)" "받은 파일이 깨졌거나 바뀌어 적용하지 않았어요"
check "깨진 파일이 남지 않음" "$(ls "$root/packages" | grep -c '0.2.1-full.nupkg$')" 0
check "앱은 그대로 켜져 있음(0.2.0)" "$(running) $(tail -1 "$log" | cut -d']' -f1)" "1 [0.2.0"
# 정상으로 받아 둔 뒤 디스크에서 바뀐 경우
cp "$work/0.2.1/upload/PoE2PriceCheck-0.2.1-full.nupkg" "$root/packages/"; printf 'X' | dd of="$root/packages/PoE2PriceCheck-0.2.1-full.nupkg" bs=1 seek=5000000 conv=notrunc 2>/dev/null
has "받아 둔 파일이 바뀌었으면 거절" "$(say update '깨졌거나' 200)" "적용하지 않았어요"

echo "== 눌러서 업데이트"
set_ mode=ok; requests > /dev/null; out=$(say update '[0.2.1] 켜짐' 200)
has "누르면 받고 다시 켜짐" "$out" "[0.2.1] 켜짐 Idle"
r=$(requests); check "새 버전 하나만 받음" "$(head -1 <<<"$r" | tr ' ' '\n' | grep nupkg)" "PoE2PriceCheck-0.2.1-full.nupkg"; has "토큰을 보내지 않음" "$r" "토큰: 없음"
sleep 3; check "하나만 떠 있음" "$(running)" 1; kept "설정·내 장비·로그인 값 그대로"
has "누른 사람에게는 설정 창으로 끝난 것을 보임" "$(tail -5 "$log")" "창 [PoE2 시세 확인 설정]"
has "윈도우 앱 목록의 버전" "$("$WINE" reg query 'HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\PoE2PriceCheck' /v DisplayVersion 2>/dev/null)" 0.2.1

echo "== 게임 중에 누르기"
set_ show=0.2.2; rm -rf "$c/t/window"; cp -R "$work/smoke" "$c/t/window"
say check 'Available 0.2.2' >/dev/null
"$WINE" 'C:\t\window\AppSmoke.exe' --window "Path of Exile 2" 60 >/dev/null 2>&1 & sleep 6
has "받는 동안 게임이 앞에 있으면 적용하지 않고 기다림" "$(say update Ready 200)" "Ready 0.2.2"
sleep 5; check "게임 중에 꺼지지 않음" "$(running) $(tail -1 "$log" | cut -d']' -f1)" "1 [0.2.1"
has "다시 누르면 적용" "$(say update '[0.2.2] 켜짐' 200)" "[0.2.2] 켜짐"; kept "설정·내 장비·로그인 값 그대로(0.2.2)"

echo "== 켤 때 저절로"
fresh show=0.2.2; wait_log '[0.2.2] 켜짐' 300; sleep 4
has "누르지 않아도 여러 버전을 건너 새 버전으로(0.2.0 → 0.2.2)" "$(cat "$log")" "[0.2.2] 켜짐"
check "명령 없이, 하나만 떠 있음" "$(grep -c 명령 "$log") $(running)" "0 1"; kept "설정·내 장비·로그인 값 그대로(저절로)"
check "창을 열지 않음" "$(grep '창 \[' "$log")" ""
check "화면이 멈춘 적 없음" "$(grep '화면 멈춤' "$log")" ""
r=$(requests); check "새 버전 하나만 받음(저절로)" "$(head -1 <<<"$r" | tr ' ' '\n' | grep nupkg)" "PoE2PriceCheck-0.2.2-full.nupkg"; has "토큰을 보내지 않음(저절로)" "$r" "토큰: 없음"
check "기록이 남지 않음" "$(ls "$data" | tr '\n' ' ')" "divine-power.mp3 my-gear.json poesessid.dat settings.json "

# 게임이 앞에 있어도 하고, 게임은 앞에서 밀려나지 않는다
set_ "mode=ok&show=0.2.0"; install 0.2.0; stop; rm -f "$log" "$tmp/poe2-update-test/window.txt"; set_ show=0.2.1
"$WINE" 'C:\t\window\AppSmoke.exe' --window "Path of Exile 2" 40 >/dev/null 2>&1 & sleep 6
start "$exe"; wait_log '[0.2.1] 켜짐' 100; has "게임이 앞에 있어도 저절로" "$(cat "$log")" "[0.2.1] 켜짐"
for _ in $(seq 150); do [[ -f "$tmp/poe2-update-test/window.txt" ]] && break; sleep 0.3; done
check "그동안 게임은 앞에 그대로" "$(cat "$tmp/poe2-update-test/window.txt")" "밀려남 0번, 앞에 있음 True, 클립보드 사용자가 복사해 둔 것"

# 게임에서 시세를 보는 중이면 끝난 다음에: 12초 동안 계속 누른다
set_ "mode=ok&show=0.2.0"; install 0.2.0; stop; rm -f "$log" "$tmp/poe2-update-test/window.txt"; set_ show=0.2.1
"$WINE" 'C:\t\window\AppSmoke.exe' --window "Path of Exile 2" 45 18 >/dev/null 2>&1 & sleep 3
start "$exe"; wait_log '[0.2.1] 켜짐' 150; out=$(grep -E '누르기 끝|켜짐|Ready' "$log" | sed -E 's/ (Idle|0%).*//; s/, 복사.*//' | uniq | tr '\n' '|')
check "받아 두고 기다렸다가 다 본 뒤에 적용" "$out" "[0.2.0] 켜짐|[0.2.0] Ready 0.2.1|[게임] 누르기 끝|[0.2.1] 켜짐|"
for _ in $(seq 150); do [[ -f "$tmp/poe2-update-test/window.txt" ]] && break; sleep 0.3; done
check "복사해 둔 것도 그대로" "$(cat "$tmp/poe2-update-test/window.txt")" "밀려남 0번, 앞에 있음 True, 클립보드 사용자가 복사해 둔 것"

# 꺼지는 순간까지 쉬지 않고 무작위로 눌러도 키가 눌린 채 남지 않는다(PRESSES 번 되풀이)
during=0; stuck=0; done_=0
for _ in $(seq ${PRESSES:-3}); do
  set_ "mode=ok&show=0.2.0"; install 0.2.0; stop; rm -f "$log"; set_ show=0.2.1
  "$WINE" 'C:\t\window\AppSmoke.exe' --window "Path of Exile 2" 32 30 random >/dev/null 2>&1 & sleep 2
  start "$exe"; wait_log '누르기 끝' 150; wait_log '[0.2.1] 켜짐' 60
  sed -n '1,/누르기 끝/p' "$log" | grep -qF '[0.2.1] 켜짐' && during=$((during + 1))
  grep -qF '[0.2.1] 켜짐' "$log" && done_=$((done_ + 1)); grep -q '눌린 채 남음 0번' "$log" || stuck=$((stuck + 1))
done
echo "   (누르는 사이에 업데이트된 것 ${during}번)"; check "쉬지 않고 눌러도 모두 업데이트되고, 눌린 채 남는 키 없음" "$done_ $stuck" "${PRESSES:-3} 0"

# 기다리는 사이 설정에서 끄면 적용하지 않고 누르기를 기다린다
set_ "mode=ok&show=0.2.0"; install 0.2.0; stop; rm -f "$log"; set_ show=0.2.1
"$WINE" 'C:\t\window\AppSmoke.exe' --window "Path of Exile 2" 22 18 >/dev/null 2>&1 & sleep 3
start "$exe"; wait_log 'Ready 0.2.1' 60; say off off 10 > /dev/null; wait_log '누르기 끝' 100; sleep 12
check "그사이 설정에서 끄면 하지 않음" "$(ons) $(running) $(grep -F '[0.2.0] Ready' "$log" | wc -l | tr -d ' ')" "1 1 1"
has "그때 누르면 적용" "$(say update '[0.2.1] 켜짐' 200)" "[0.2.1] 켜짐"

echo "== 켤 때 저절로 하다 잘못됨: 지금 버전으로 켜져 있고 까닭만 남는다"
bad() { # $1 이름, $2 상황, $3 까닭, $4 기다릴 횟수
  fresh "show=0.2.1&mode=$2"; wait_log "$3" ${4:-100}; sleep 2
  has "$1" "$(tail -1 "$log")" "$3"; check "  그대로 켜져 있음, 창 없음" "$(ons) $(running) $(grep -c '창 \[' "$log") $(grep -c '화면 멈춤' "$log")" "1 1 0 0"; }
bad "네트워크 끊김" down "연결하지 못했어요"
bad "답이 없음(30초)" slow "연결하지 못했어요" 150
bad "호출 한도" limit "GitHub 호출 한도에 걸렸어요"
bad "해시 없는 릴리스" nohash "SHA-256 이 없어"
bad "받다 끊김" cut "Available 0.2.1 0% 업데이트하지 못했어요"
bad "해시가 다른 파일" corrupt "받은 파일이 깨졌거나 바뀌어 적용하지 않았어요"
set_ mode=ok; stop; rm -f "$log"; start "$exe"; wait_log '[0.2.1] 켜짐' 200; has "받다 실패한 것은 다음에 켤 때 다시 해서 됨" "$(cat "$log")" "[0.2.1] 켜짐"; kept "설정·내 장비·로그인 값 그대로(실패 뒤)"

echo "== 적용이 실패하면 되풀이하지 않음"
fresh "show=0.2.1&mode=badzip"; wait_log '지난번에 적용하지 못했어요' 200; sleep 15
check "한 번 받아 해 보고, 지금 버전으로 다시 켜져 기다림" "$(ons) $(running) $(requests | head -1 | tr ' ' '\n' | grep -c nupkg)" "2 1 1"
has "누르기를 기다림" "$(tail -1 "$log")" "Available 0.2.1 0% 새 버전 0.2.1 을 지난번에 적용하지 못했어요"
check "창을 열지 않음(실패)" "$(grep '창 \[' "$log")" ""
for _ in 1 2; do stop; rm -f "$log"; requests > /dev/null; start "$exe"; wait_log '지난번에 적용하지 못했어요. ' 50; sleep 4
check "다시 켜도 저절로 하지 않음" "$(ons) $(requests | head -1 | grep -c nupkg) $(tail -1 "$log" | cut -d' ' -f2)" "1 0 Available"; done
stop; rm -f "$log"; set_ mode=ok; start "$exe"; wait_log '지난번에 적용하지 못했어요. ' 50
has "누르면 다시 해 봄(이번에는 됨)" "$(say update '[0.2.1] 켜짐' 200)" "[0.2.1] 켜짐"; kept "설정·내 장비·로그인 값 그대로(적용 실패 뒤)"
fresh "show=0.2.1&mode=mislabel"; wait_log '[0.2.1] Available 0.2.9' 300; sleep 15
check "적용은 됐는데 그 버전이 아니어도 한 번만" "$(ons) $(running) $(tail -1 "$log")" "2 1 [0.2.1] Available 0.2.9 0% 새 버전 0.2.9 을 지난번에 적용하지 못했어요. 업데이트를 눌러 다시 해 보세요"
set_ "mode=ok&show=0.2.2"; stop; rm -f "$log"; start "$exe"; wait_log '[0.2.2] 켜짐' 200; has "그 뒤에 나온 다른 버전은 저절로" "$(cat "$log")" "[0.2.2] 켜짐"
set_ "mode=ok&show=0.2.0"; install 0.2.0; stop; mkdir "$data/update-tried.txt"; rm -f "$log"; set_ show=0.2.1; start "$exe"; wait_log '설정 폴더에 쓸 수 없어' 200; sleep 5
check "기록을 남길 수 없으면 저절로 하지 않음" "$(ons) $(tail -1 "$log")" "1 [0.2.0] Available 0.2.1 0% 업데이트하지 못했어요 — 설정 폴더에 쓸 수 없어 저절로 적용하지 않았어요. 업데이트를 눌러 주세요"; rm -rf "$data/update-tried.txt"

echo "== 설정에서 끔"
set_ "mode=ok&show=0.2.0"; install 0.2.0; stop; sed -i.bak 's/"checkForUpdates": true/"checkForUpdates": false/' "$data/settings.json"; rm -f "$data/settings.json.bak" "$log"; set_ show=0.2.1; requests > /dev/null; start "$exe"; sleep 12
check "묻지도 업데이트하지도 않음" "$(requests | head -1) $(ons) $(tail -1 "$log")" " 1 [0.2.0] 켜짐 Idle "

echo "== 덮어 설치, 휴대용"
set_ show=0.2.0; install 0.2.0; cp "$work/0.2.1/upload/PoE2PriceCheck-win-Setup.exe" "$c/t/setup.exe"; wine 'C:\t\setup.exe' --silent; sleep 1
check "켜 둔 채 새 설치 파일로 덮어 설치: 앞 버전은 꺼짐" "$(running)" 0; kept "설정 그대로(덮어 설치)"
rm -f "$log"; start "$exe"; has "덮어 설치한 버전으로 켜짐" "$(cat "$log")" "[0.2.1] 켜짐"
stop; rm -rf "$c/t/portable" "$log"; mkdir -p "$c/t/portable"; unzip -q "$work/0.2.1/upload/PoE2PriceCheck-win-Portable.zip" -d "$c/t/portable"; set_ show=0.2.2
start 'C:\t\portable\current\PoE2PriceCheck.exe'; wait_log '[0.2.2] 켜짐' 200
has "설치하지 않는 zip 도 켤 때 저절로 업데이트됨" "$(cat "$log")" "[0.2.2] 켜짐"; stop
# 쓸 수 없는 폴더에 푼 것: 관리자 허락 창이 게임 앞에 뜨지 않게 저절로 하지 않는다
rm -rf "$c/t/portable" "$log"; mkdir -p "$c/t/portable"; unzip -q "$work/0.2.1/upload/PoE2PriceCheck-win-Portable.zip" -d "$c/t/portable"; chmod a-w "$c/t/portable"
start 'C:\t\portable\current\PoE2PriceCheck.exe'; wait_log '관리자 허락' 60; sleep 6
check "쓸 수 없는 폴더면 저절로 하지 않음" "$(ons) $(tail -1 "$log")" "1 [0.2.1] Available 0.2.2 0% 설치한 폴더를 바꾸려면 관리자 허락이 필요해 저절로 하지 않았어요. 업데이트를 눌러 주세요"; stop; chmod u+w "$c/t/portable"; set_ show=0.2.1; install 0.2.1

echo "== 윈도우 켤 때 저절로 시작"
set_ "mode=ok&show=0.2.0"; install 0.2.0; stop; wine reg delete "$runkey" /v PoE2PriceCheck /f; boot
check "기본은 꺼짐: 윈도우를 켜도 켜지지 않음" "$(listed "$runkey") $(running)" " 0"
start "$exe"; has "켜면 등록됨" "$(say startup '시작 등록' 20)" "시작 등록 True On"
want="\"$exe\" --startup"; check "지금 사용자의 시작 목록에 current 폴더의 앱" "$(listed "$runkey")" "$want"
boot; sleep 4; check "윈도우를 켜면 저절로 켜지고 창이 없음" "$(ons) $(running) $(grep -c '창 \[' "$log")" "1 1 0"
"$WINE" "$exe" --startup >/dev/null 2>&1; sleep 2; check "이미 켜져 있는데 또 저절로 켜도 창이 없음" "$(running) $(grep -c '창 \[' "$log")" "1 0"
"$WINE" "$exe" >/dev/null 2>&1; wait_log '창 [' 20; check "사용자가 또 켜면 설정 창이 열림(전과 같음)" "$(running) $(grep '창 \[' "$log")" "1 [0.2.0] 창 [PoE2 시세 확인 설정]"
stop; mv "$data/settings.json" "$c/t/settings.keep"; boot; sleep 4; check "설정 파일이 없어도(처음 켠 것으로 보여도) 창이 없음" "$(ons) $(grep -c '창 \[' "$log")" "1 0"; stop; mv "$c/t/settings.keep" "$data/settings.json"
set_ show=0.2.1; boot; wait_log '[0.2.1] 켜짐' 200; sleep 4
check "저절로 켜진 앱이 새 버전으로 업데이트되고 창이 없음" "$(ons) $(running) $(grep -c '\[0.2.1\] 켜짐' "$log") $(grep -c '창 \[' "$log")" "2 1 1 0"
check "업데이트 뒤에도 등록은 그대로" "$(listed "$runkey")" "$want"
boot; sleep 2; check "다시 윈도우를 켜면 새 버전이 켜짐" "$(ons) $(grep -c '\[0.2.1\] 켜짐' "$log")" "1 1"
wine reg add "$approved" /v PoE2PriceCheck /t REG_BINARY /d 020000000000000000000000 /f

echo "== 제거"; stop; rm -f "$log"; start "$exe"; check "켜 둔 채" "$(running)" 1
wine "$whome\\AppData\\Local\\PoE2PriceCheck\\Update.exe" --silent uninstall; sleep 8
# Update.exe 는 3초 뒤 윈도우의 choice 명령으로 스스로 지운다. Wine 에는 그 명령이 없어 남는다
check "앱이 꺼지고 설치 폴더가 비워짐" "$(running) $(ls "$root" 2>/dev/null | grep -v '^Update.exe$' | wc -l | tr -d ' ')" "0 0"
check "시작 메뉴에서 사라짐" "$([[ -e "$menu" ]] && echo 남음)" ""
check "앱 목록에서 사라짐" "$("$WINE" reg query 'HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\PoE2PriceCheck' /v DisplayVersion 2>/dev/null | grep -c DisplayVersion)" 0
check "시작 목록에서도 사라짐" "$(listed "$runkey")$(listed "$approved")" ""
check "설정과 내 장비, 넣어 둔 노래는 남고 로그인 값은 지워짐" "$(ls "$data" | tr '\n' ' ')" "divine-power.mp3 my-gear.json settings.json "
echo; [[ $fail == 0 ]] && echo "모두 통과" || echo "실패 ${fail}건"; exit $fail
