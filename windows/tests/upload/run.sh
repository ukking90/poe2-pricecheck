#!/bin/bash
# upload.sh 가 파일이 다 올라간 것을 확인한 뒤에만 공개하는지 본다. 진짜 GitHub 은 부르지 않는다: gh 를 흉내 내는 명령을 앞에 둔다.
# 사용: windows/tests/upload/run.sh
set -uo pipefail
win=$(cd "$(dirname "$0")/../.." && pwd); work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
fail=0; check() { if [[ "$2" == "$3" ]]; then echo "[통과] $1"; else echo "[실패] $1 — '$2' (기대 '$3')"; sed 's/^/    /' "$work/out"; fail=$((fail + 1)); fi; }

# 올릴 것처럼 생긴 작은 파일들
w="$work/repo/windows"; up="$w/dist/upload"; mkdir -p "$up" "$work/bin" "$work/x/app"
cp "$win"/{upload.sh,Directory.Build.props,INSTALL.md} "$w/"; echo "바뀐 점" > "$w/dist/notes.md"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$w/Directory.Build.props"); sed -n 's:.*<UpdateRepository[^>]*>\(.*\)</UpdateRepository>.*:\1:p' "$w/Directory.Build.props" > "$work/x/app/PoE2PriceCheck.dll"
for f in "PoE2PriceCheck-$version-full.nupkg" PoE2PriceCheck-win-Setup.exe PoE2PriceCheck-win-Portable.zip; do echo "$f" > "$work/x/app/name"; (cd "$work/x" && zip -q "$up/$f.zip" -r app && mv "$up/$f.zip" "$up/$f"); done
feed() { echo "{\"Assets\":[{\"Type\":\"Full\",\"Version\":\"$1\",\"FileName\":\"PoE2PriceCheck-$1-full.nupkg\",\"SHA256\":\"$2\"}]}" > "$up/releases.win.json"; }
sha=$(shasum -a 256 "$up/PoE2PriceCheck-$version-full.nupkg" | cut -d' ' -f1 | tr a-f A-F); feed "$version" "$sha"; (cd "$up" && shasum -a 256 *.exe *.zip *.nupkg > SHA256SUMS.txt)
commit() { git -C "$work/repo" -c user.name=t -c user.email=t@example.com commit -q --allow-empty -m t; }
built() { git -C "$work/repo" rev-parse HEAD > "$w/dist/commit.txt"; } # release.sh 가 적는 것
git -C "$work/repo" init -q; commit; built

# 가짜 gh: 릴리스 하나를 폴더로 흉내 낸다. $FAKE 에 적힌 대로 잘못된다
cat > "$work/bin/gh" <<'G'
#!/bin/bash
s=$STATE; echo "$1 $2" >> "$s/calls"
case "$1 $2" in
api\ *) [[ $FAKE != unpushed ]];;
"release view") [[ -f $s/draft ]] || { echo "release not found" >&2; exit 1; }
  if [[ "$*" == *isDraft* ]]; then cat "$s/draft"; exit; fi
  if [[ "$*" == *targetCommitish* ]]; then cat "$s/target"; exit; fi
  [[ $FAKE != blind ]] || { echo "연결 끊김" >&2; exit 1; }
  for f in "$s"/files/*; do [[ -f $f ]] && echo "uploaded sha256:$(shasum -a 256 "$f" | cut -d' ' -f1) $(wc -c < "$f" | tr -d ' ') $(basename "$f")"; done; true;;
"release create") echo true > "$s/draft"; echo "$*" | sed 's/.*--target \([^ ]*\).*/\1/' > "$s/target"; [[ "$*" == *"--target $(git -C "$REPO" rev-parse HEAD)"* && "$*" == *--draft* ]] || touch "$s/wrong";;
"release edit") if [[ "$*" == *--draft=false* ]]; then echo false > "$s/draft"; else echo "$*" | sed 's/.*--target \([^ ]*\).*/\1/' > "$s/target"; fi;;
"release upload") f=${!#}; n=$(basename "$f"); tries=$(grep -cx "$n" "$s/tries"); echo "$n" >> "$s/tries"; big=0; [[ $n == PoE2* ]] && big=1
  case $FAKE in
  drop-once) if [[ $big == 1 && $tries == 0 ]]; then exit 0; fi;;           # 성공했다고 하고 빠뜨린다
  cut-once) if [[ $big == 1 && $tries == 0 ]]; then head -c 50 "$f" > "$s/files/$n"; exit 0; fi;; # 반만 올라간다
  same-size) if [[ $n == *Setup* ]]; then tr 'a-m' 'n-z' < "$f" > "$s/files/$n"; exit 0; fi;;     # 크기는 같고 내용이 다르다
  never) if [[ $big == 1 ]]; then echo "HTTP 502" >&2; exit 1; fi;;
  esac; cp "$f" "$s/files/$n";;
esac
G
chmod +x "$work/bin/gh"; export PATH="$work/bin:$PATH" REPO="$work/repo"
export STATE FAKE
new() { STATE=$(mktemp -d "$work/state.XXXX"); FAKE=$1; mkdir "$STATE/files"; touch "$STATE/tries" "$STATE/calls"; }
both() { { "$w/upload.sh" --really-upload && "$w/upload.sh" --publish; } > "$work/out" 2>&1; echo "$? $(cat "$STATE/draft" 2>/dev/null) $(ls "$STATE/files" | wc -l | tr -d ' ')"; } # 끝난 값, 아직 초안인지, 올라간 파일 수

new ok; LC_ALL=C "$w/upload.sh" > "$work/out" 2>&1; check "인자 없이는 GitHub 에 아무것도 하지 않음" "$? $(wc -l < "$STATE/calls" | tr -d ' ')" "0 0"
new ok; check "모두 올라가면 공개" "$(both)" "0 false 5"; check "초안으로 만들고 태그를 지금 커밋에 맞춤" "$([[ -e "$STATE/wrong" ]] && echo 틀림)" ""
check "이미 공개한 버전은 건드리지 않음" "$(both)" "1 false 5"
new drop-once; check "큰 파일 셋이 빠지면 다시 올린 뒤 공개" "$(both) $(wc -l < "$STATE/tries" | tr -d ' ')" "0 false 5 8"
new cut-once; check "반만 올라간 파일도 다시 올린 뒤 공개" "$(both)" "0 false 5"
new same-size; check "크기가 같아도 내용이 다르면 공개하지 않음" "$(both)" "1 true 5"
new never; check "끝내 안 올라가면 초안으로 두고 멈춤" "$(both)" "1 true 2"
FAKE=ok; check "그 초안에 이어 올려 공개" "$(both)" "0 false 5"
new blind; check "GitHub 에 묻지 못하면 공개하지 않음" "$(both)" "1 true 0"
new unpushed; check "커밋을 push 하지 않았으면 아무것도 만들지 않음" "$(both)" "1  0"
new ok; "$w/upload.sh" --really-upload > "$work/out" 2>&1; rm "$STATE/files/PoE2PriceCheck-win-Setup.exe"; "$w/upload.sh" --publish > "$work/out" 2>&1; check "공개 바로 전에 빠져 있어도 공개하지 않음" "$? $(cat "$STATE/draft")" "1 true"

# 올릴 폴더가 온전하고 지금 커밋으로 만든 것일 때만
stops() { new ok; check "$1" "$(both) $(wc -l < "$STATE/calls" | tr -d ' ')" "1  0 0"; } # GitHub 에 아무것도 하지 않고 멈춤
mv "$up/releases.win.json" "$work/feed"; stops "releases.win.json 이 없으면 멈춤"
feed 0.3.1 "$sha"; stops "releases.win.json 이 다른 버전 것이면 멈춤"
feed "$version" "${sha/[0-9]/F}F"; stops "releases.win.json 의 SHA-256 이 묶음과 다르면 멈춤"
echo '{}' > "$up/releases.win.json"; stops "releases.win.json 에 묶음이 없으면 멈춤"
mv "$work/feed" "$up/releases.win.json"; mv "$up/PoE2PriceCheck-win-Portable.zip" "$work/zip"; stops "zip 이 없으면 멈춤"; mv "$work/zip" "$up/PoE2PriceCheck-win-Portable.zip"
echo x > "$up/divine-power.mp3"; stops "모르는 파일이 섞여 있으면 멈춤"; rm "$up/divine-power.mp3"
touch "$up/.DS_Store"; new ok; check "폴더를 열어 봐서 생긴 숨은 파일은 상관없고 올리지도 않음" "$(both)" "0 false 5"
rm "$w/dist/commit.txt"; stops "어느 커밋으로 만들었는지 모르면 멈춤"
(built; echo "+ 커밋하지 않은 변경" >> "$w/dist/commit.txt"); stops "커밋하지 않은 변경으로 만들었으면 멈춤"
built; commit; stops "만든 뒤 커밋이 바뀌었으면 멈춤"; built
new ok; "$w/upload.sh" --really-upload > "$work/out" 2>&1; commit; "$w/upload.sh" --publish > "$work/out" 2>&1; check "초안을 올린 뒤 커밋이 바뀌면 공개하지 않음" "$? $(cat "$STATE/draft")" "1 true"
built; "$w/upload.sh" --publish > "$work/out" 2>&1; check "초안의 태그가 붙을 커밋이 다르면 공개하지 않음" "$? $(cat "$STATE/draft")" "1 true"
check "다시 올리면 태그를 지금 커밋으로 고쳐 공개" "$(both) $([[ "$(cat "$STATE/target")" == "$(git -C "$REPO" rev-parse HEAD)" ]] && echo 같음)" "0 false 5 같음"
echo; [[ $fail == 0 ]] && echo "모두 통과" || echo "실패 ${fail}건"; exit $fail
