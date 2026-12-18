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
  cp "$work/$1/upload/PoE2PriceCheck-win-Setup.exe" "$c/t/setup.exe"; wine 'C:\t\setup.exe' --silent; start "$exe"; }
start() { "$WINE" "$1" >/dev/null 2>&1 & for _ in $(seq 60); do sleep 0.3; grep -q 켜짐 "$log" 2>/dev/null && break; done; }
kept() { check "$1" "$(cd "$data" && cat settings.json my-gear.json poesessid.dat | shasum)" "$before"; }

echo "== 설치와 확인"; set_ "mode=ok&show=0.2.0"; install 0.2.0
before=$(cd "$data" && cat settings.json my-gear.json poesessid.dat | shasum)
check "시작 메뉴 바로 가기" "$([[ -f "$menu" ]] && echo 있음)" 있음
has "설치된 버전으로 켜짐" "$(cat "$log")" "[0.2.0] 켜짐 Idle"
for _ in $(seq 60); do sleep 0.3; grep -q 'Checking' "$log" && break; done; sleep 2
has "켠 지 10초 뒤 저절로 확인, 새 버전 없음" "$(tail -1 "$log")" "[0.2.0] Idle"
set_ show=0.2.1; requests > /dev/null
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

echo "== 업데이트"
set_ mode=ok; requests > /dev/null; out=$(say update '[0.2.1] 켜짐' 200)
has "누르면 받고 다시 켜짐" "$out" "[0.2.1] 켜짐 Idle"
r=$(requests); check "새 버전 하나만 받음" "$(head -1 <<<"$r" | tr ' ' '\n' | grep nupkg)" "PoE2PriceCheck-0.2.1-full.nupkg"; has "토큰을 보내지 않음" "$r" "토큰: 없음"
sleep 3; check "하나만 떠 있음" "$(running)" 1; kept "설정·내 장비·로그인 값 그대로"
has "윈도우 앱 목록의 버전" "$("$WINE" reg query 'HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\PoE2PriceCheck' /v DisplayVersion 2>/dev/null)" 0.2.1

echo "== 게임 중"
set_ show=0.2.2; rm -rf "$c/t/window"; cp -R "$work/smoke" "$c/t/window"
say check 'Available 0.2.2' >/dev/null
"$WINE" 'C:\t\window\AppSmoke.exe' --window "Path of Exile 2" 60 >/dev/null 2>&1 & sleep 6
has "받는 동안 게임이 앞에 있으면 적용하지 않고 기다림" "$(say update Ready 200)" "Ready 0.2.2"
sleep 5; check "게임 중에 꺼지지 않음" "$(running) $(tail -1 "$log" | cut -d']' -f1)" "1 [0.2.1"
has "다시 누르면 적용" "$(say update '[0.2.2] 켜짐' 200)" "[0.2.2] 켜짐"; kept "설정·내 장비·로그인 값 그대로(0.2.2)"

echo "== 여러 버전 건너뛰기, 덮어 설치, 휴대용"
set_ show=0.2.2; install 0.2.0; say check 'Available 0.2.2' >/dev/null; requests >/dev/null
has "0.2.0 → 0.2.2" "$(say update '[0.2.2] 켜짐' 200)" "[0.2.2] 켜짐"
install 0.2.0; cp "$work/0.2.1/upload/PoE2PriceCheck-win-Setup.exe" "$c/t/setup.exe"; wine 'C:\t\setup.exe' --silent; sleep 1
check "켜 둔 채 새 설치 파일로 덮어 설치: 앞 버전은 꺼짐" "$(running)" 0; kept "설정 그대로(덮어 설치)"
rm -f "$log"; start "$exe"; has "덮어 설치한 버전으로 켜짐" "$(cat "$log")" "[0.2.1] 켜짐"
"${WINE}server" -k; rm -rf "$c/t/portable" "$log"; mkdir -p "$c/t/portable"; unzip -q "$work/0.2.1/upload/PoE2PriceCheck-win-Portable.zip" -d "$c/t/portable"
start 'C:\t\portable\current\PoE2PriceCheck.exe'; say check 'Available 0.2.2' >/dev/null
has "설치하지 않는 zip 도 업데이트됨" "$(say update '[0.2.2] 켜짐' 200)" "[0.2.2] 켜짐"; "${WINE}server" -k

echo "== 제거"; rm -f "$log"; start "$exe"; check "켜 둔 채" "$(running)" 1
wine "$whome\\AppData\\Local\\PoE2PriceCheck\\Update.exe" --silent uninstall; sleep 8
# Update.exe 는 3초 뒤 윈도우의 choice 명령으로 스스로 지운다. Wine 에는 그 명령이 없어 남는다
check "앱이 꺼지고 설치 폴더가 비워짐" "$(running) $(ls "$root" 2>/dev/null | grep -v '^Update.exe$' | wc -l | tr -d ' ')" "0 0"
check "시작 메뉴에서 사라짐" "$([[ -e "$menu" ]] && echo 남음)" ""
check "앱 목록에서 사라짐" "$("$WINE" reg query 'HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\PoE2PriceCheck' /v DisplayVersion 2>/dev/null | grep -c DisplayVersion)" 0
check "설정과 내 장비는 남고 로그인 값은 지워짐" "$(ls "$data" | tr '\n' ' ')" "my-gear.json settings.json "
echo; [[ $fail == 0 ]] && echo "모두 통과" || echo "실패 ${fail}건"; exit $fail
