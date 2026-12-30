#!/bin/bash
# 새 버전 내기: 시험 → win-x64 빌드 → 라이선스·개인 정보 검사 → 설치 파일·업데이트 묶음 만들기. 맥에서 돌린다. 아무것도 올리지 않는다.
# 사용: windows/release.sh [--skip-tests]
#   1) Directory.Build.props 의 <Version> 을 올리고 CHANGELOG.md 에 그 버전 내용을 적는다
#   2) 이 스크립트를 돌린다 → windows/dist/upload/ 에 올릴 파일이 모인다
#   3) 올리기는 따로: windows/upload.sh (기본은 무엇을 올릴지 보여 주기만 한다)
# 필요한 것: .NET 10 SDK, vpk(Velopack) 1.2.161, python3. 길(PATH)에 없으면 ~/.local/share/poe2-win-tools 에서 찾는다.
# 시험용(tests/update/run.sh 가 쓴다): VERSION, NOTES, UPDATE_REPOSITORY, OUT, UPDATE_TEST=true
set -euo pipefail
# 시험용 변수가 셸에 남은 채 나눠 줄 것을 만들면 시험용 조종 코드나 다른 주소가 들어간다. 시험은 늘 OUT 을 따로 준다
if [[ -z "${OUT:-}" && -n "${VERSION:-}${NOTES:-}${UPDATE_REPOSITORY:-}${UPDATE_TEST:-}" ]]; then
  echo "시험용 변수가 남아 있어 멈춥니다. 먼저: unset VERSION NOTES UPDATE_REPOSITORY UPDATE_TEST"; exit 1
fi
here=$(cd "$(dirname "$0")" && pwd); root=$(cd "$here/.." && pwd)
tools="$HOME/.local/share/poe2-win-tools"
if ! command -v dotnet >/dev/null && [[ -x "$tools/dotnet/dotnet" ]]; then
  export DOTNET_ROOT="$tools/dotnet" DOTNET_CLI_HOME="$tools/home" NUGET_PACKAGES="$tools/nuget" PATH="$tools/dotnet:$PATH"
fi
vpk=$(command -v vpk || echo "$tools/vpk/vpk")
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
prop() { sed -n "s:.*<$1[^>]*>\(.*\)</$1>.*:\1:p" "$here/Directory.Build.props"; }
version=${VERSION:-$(prop Version)}; repo=${UPDATE_REPOSITORY:-$(prop UpdateRepository)}; dist=${OUT:-$here/dist}
props=(-c Release -r win-x64 --self-contained -v q "-p:Version=$version" "-p:UpdateRepository=$repo" "-p:UpdateTest=${UPDATE_TEST:-false}")

notes=${NOTES:-$(awk -v v="## $version" '$0 == v {on = 1; next} /^## / {on = 0} on' "$here/CHANGELOG.md" | sed '/./,$!d')}
[[ -n "$notes" ]] || { echo "CHANGELOG.md 에 '## $version' 내용이 없습니다"; exit 1; }

[[ "${1:-}" == "--skip-tests" ]] || dotnet test "$here/tests/PriceCore.Tests" -v q

# 무엇으로 만들었는지 적어 두면 upload.sh 가 지금 커밋과 맞춰 본다. 커밋하지 않은 변경이 있으면 커밋과 같지 않다고 적는다
state() { git -C "$root" rev-parse HEAD 2>/dev/null || return 0; [[ -z "$(git -C "$root" status --porcelain)" ]] || echo "+ 커밋하지 않은 변경"; }
made_from=$(state)

rm -rf "$dist"; mkdir -p "$dist/upload"
app="$dist/app"
dotnet publish "$here/src/PoE2PriceCheck" "${props[@]}" -p:PublishReadyToRun=true -o "$app"
# 명령줄 도구는 같은 폴더의 .NET 을 같이 쓴다(제 파일만 옮겨 담는다)
dotnet publish "$here/src/PriceCli" "${props[@]}" -o "$dist/cli"
cp "$dist"/cli/pricecheck-cli.{exe,dll,deps.json,runtimeconfig.json} "$app/"; rm -rf "$dist/cli"

# 라이선스: 우리 것, 저장소에 모아 둔 것, .NET 꾸러미에 들어 있는 것
cp "$root/LICENSE" "$app/LICENSE.txt"; cp "$root/NOTICE" "$app/NOTICE.txt"; cp -R "$here/licenses" "$app/licenses"
runtime=$(sed -n 's/.*"version": "\(.*\)".*/\1/p' "$app/PoE2PriceCheck.runtimeconfig.json" | head -1)
packs=$(dotnet nuget locals global-packages --list | sed 's/^[^:]*: //')
for p in microsoft.netcore.app microsoft.windowsdesktop.app; do
  for f in "$packs"/$p.runtime.win-x64/"$runtime"/{LICENSE,THIRD-PARTY-NOTICES}*; do
    name=$(basename "$f"); [[ ! -f "$f" ]] || cp "$f" "$app/licenses/${p#microsoft.}-${name%.*}.txt"
  done
done
python3 "$here/tools/check_licenses.py" "$app"
# 메모장이 한글을 바로 읽게 BOM 과 CRLF 로
python3 -c 'import sys; open(sys.argv[2], "w", encoding="utf-8-sig", newline="\r\n").write(open(sys.argv[1], encoding="utf-8").read())' "$here/README.md" "$app/사용법.txt"
python3 "$here/tools/check_release.py" "$app"

# 바뀐 부분만 담은 업데이트(delta)는 만들지 않는다(까닭은 Updater.cs)
packed="$dist/packed"; mkdir -p "$packed"
echo "$notes" > "$dist/notes.md"
"$vpk" '[win]' pack -u PoE2PriceCheck -v "$version" -p "$app" -e PoE2PriceCheck.exe -r win10-x64 -o "$packed" --packTitle "PoE2 시세 확인" \
  --packAuthors "poe2-pricecheck contributors" -i "$here/src/PoE2PriceCheck/app.ico" --shortcuts StartMenuRoot --delta None --releaseNotes "$dist/notes.md"

# 올릴 것만 모은다
python3 - "$packed" "$dist/upload" "$version" <<'PY'
import json, shutil, sys
from pathlib import Path
packed, upload, version = Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3]
feed = json.loads((packed / "releases.win.json").read_text(encoding="utf-8-sig"))
[asset] = feed["Assets"]
assert (asset["Type"], asset["Version"]) == ("Full", version) and len(asset["SHA256"]) == 64, asset
for name in ["releases.win.json", asset["FileName"], "PoE2PriceCheck-win-Setup.exe", "PoE2PriceCheck-win-Portable.zip"]: shutil.copy(packed / name, upload)
PY
python3 "$here/tools/check_release.py" "$dist/upload"
(cd "$dist/upload" && shasum -a 256 *.exe *.zip *.nupkg > SHA256SUMS.txt)
[[ "$(state)" == "$made_from" ]] && echo "$made_from" > "$dist/commit.txt" || echo "만드는 사이에 바뀜" > "$dist/commit.txt"
ls -l "$dist/upload"; cat "$dist/upload/SHA256SUMS.txt"
if [[ "$repo" == *__* ]]; then
  echo; echo "주의: 저장소 주소(Directory.Build.props 의 UpdateRepository)가 아직 임시값이라, 이 빌드는 새 버전을 확인하지 않습니다. 나눠 주기 전에 주소를 정하고 다시 만드세요."
fi
