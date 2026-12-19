#!/bin/bash
# 공개된 릴리스를 진짜 GitHub 에서 받아 Wine 에 설치하고, 설정 창의 "지금 확인"(과 "업데이트")을 눌러 본다. 앱 파일은 고치지 않는다.
# 사용: windows/tests/update/real.sh <작업 폴더> <설치할 버전>            새 버전이 있는지 확인만
#       windows/tests/update/real.sh <작업 폴더> <설치할 버전> <새 버전>   새 버전으로 업데이트까지(0.3.1 이상은 켜기만, 그 앞은 설정 창에서 누름)
# WINE 과 WINEPREFIX(시험용으로 따로 만든 병, Graphics=null)가 있어야 한다. GitHub 은 몇 번만, 거래소는 부르지 않는다.
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd); win=$(cd "$here/../.." && pwd); work=$1; from=$2; to=${3:-}
export WINEDEBUG=-all
repo=$(sed -n 's:.*<UpdateRepository[^>]*>\(.*\)</UpdateRepository>.*:\1:p' "$win/Directory.Build.props")
fail=0; check() { if [[ "$2" == *"$3"* ]]; then echo "[통과] $1 — $2"; else echo "[실패] $1 — '$2' (기대 '$3')"; fail=$((fail + 1)); fi; }

mkdir -p "$work/$from"
for f in PoE2PriceCheck-win-Setup.exe SHA256SUMS.txt; do [[ -f "$work/$from/$f" ]] || curl -fsSL -o "$work/$from/$f" "$repo/releases/download/v$from/$f" || { echo "$f 를 받지 못함"; exit 1; }; done
check "받은 설치 파일의 SHA-256" "$(cd "$work/$from" && grep Setup.exe SHA256SUMS.txt | shasum -a 256 -c 2>&1)" "OK"
dotnet build "$here/press" -o "$work/press" -v q -clp:NoSummary || exit 1

c="$WINEPREFIX/drive_c"; user=$(ls "$c/users" | grep -vE '^(Public|Default)$' | head -1); home="$c/users/$user"
root="$home/AppData/Local/PoE2PriceCheck"; data="$home/AppData/Roaming/PoE2PriceCheck"; press="$home/AppData/Local/Temp/poe2-press"; log="$press/log.txt"
exe="C:\\users\\$user\\AppData\\Local\\PoE2PriceCheck\\current\\PoE2PriceCheck.exe"
trap '"${WINE}server" -k 2>/dev/null' EXIT
"${WINE}server" -k 2>/dev/null; rm -rf "$root" "$data" "$press" "$c/t/press"; mkdir -p "$data" "$c/t"; cp -R "$work/press" "$c/t/press"
# 거래소를 부르지 않게 닿지 않는 주소를 넣는다. 리그를 비워 두면 적정가 학습도 시작하지 않는다
echo '{"league": "", "tradeHost": "127.0.0.1:9", "checkForUpdates": true, "previewSeconds": 7}' > "$data/settings.json"
echo '{"slots":{"boots":{"savedAt":"2026-12-16T14:48:21Z","text":"내 장비"}},"version":1}' > "$data/my-gear.json"
echo 잠긴값 > "$data/poesessid.dat"
before=$(cd "$data" && cat settings.json my-gear.json poesessid.dat | shasum)
cp "$work/$from/PoE2PriceCheck-win-Setup.exe" "$c/t/setup.exe"; "$WINE" 'C:\t\setup.exe' --silent >/dev/null 2>&1

wait_for() { for _ in $(seq "${2:-100}"); do sleep 0.3; grep -qF -- "$1" "$log" 2>/dev/null && return 0; done; return 1; }
export DOTNET_STARTUP_HOOKS='C:\t\press\press.dll'
"$WINE" "$exe" >/dev/null 2>&1 &
wait_for "[$from] 켜짐"; check "설치한 버전으로 켜짐" "$(head -1 "$log")" "[$from] 켜짐"
if [[ -n "$to" && "$(printf '0.3.1\n%s\n' "$from" | sort -V | head -1)" == 0.3.1 ]]; then
  wait_for "[$to] 켜짐" 1000; sleep 5
  check "켜기만 해도 저절로 새 버전으로" "$(grep 켜짐 "$log" | tr '\n' ' ')" "[$from] 켜짐 [$to] 켜짐"
  check "설정·내 장비·로그인 값 그대로" "$(cd "$data" && cat settings.json my-gear.json poesessid.dat | shasum)" "$before"
  check "창을 열지 않음" "$(wc -l < "$log" | tr -d ' ')" 2
  cat "$log"; echo; [[ $fail == 0 ]] && echo "모두 통과" || echo "실패 ${fail}건"; exit $fail
fi
DOTNET_STARTUP_HOOKS= "$WINE" "$exe" >/dev/null 2>&1; sleep 14 # 한 번 더 켜면 설정 창이 열린다. 저절로 하는 확인까지 기다린다(0.3.0 까지는 켠 지 10초 뒤)
echo "지금 확인" > "$press/cmd.txt"; sleep 12
want=${to:+새 버전 $to 이 있어요}; want=${want:-최신 버전이에요}
check "지금 확인" "$(grep -v 누 "$log" | tail -1)" "$want" # 저절로 확인해 이미 알아냈으면 단추가 없어 누르지 못한다
if [[ -n "$to" ]]; then
  echo "업데이트" > "$press/cmd.txt"; wait_for "[$to] 켜짐" 1000
  check "누르면 받고 새 버전으로 켜짐" "$(grep 켜짐 "$log" | tail -1)" "[$to] 켜짐"
  check "설정·내 장비·로그인 값 그대로" "$(cd "$data" && cat settings.json my-gear.json poesessid.dat | shasum)" "$before"
fi
echo "== 설정 창에 보인 글"; cat "$log"
echo "== 앱 기록의 확인 부분"; grep -iE "check|release|update" "$home/AppData/Local/velopack/velopack_PoE2PriceCheck.log" 2>/dev/null | grep -viE "locator|Update.exe" | tail -12
echo; [[ $fail == 0 ]] && echo "모두 통과" || echo "실패 ${fail}건"; exit $fail
