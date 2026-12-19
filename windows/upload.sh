#!/bin/bash
# release.sh 가 모아 둔 파일(windows/dist/upload)을 GitHub 릴리스로 올린다. 기본은 무엇을 할지 보여 주기만 한다.
# 사용: windows/upload.sh                   보여 주기만
#       windows/upload.sh --really-upload   초안(draft)으로 올린다. GitHub 에서 확인하고 Publish 를 눌러야 앱들이 새 버전을 본다(0.3.1 이상은 켤 때 저절로 깔린다)
# GitHub 로그인은 gh 명령(gh auth login)의 것을 쓴다. 이 저장소와 앱에는 토큰을 두지 않는다.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd); up="$here/dist/upload"
prop() { sed -n "s:.*<$1[^>]*>\(.*\)</$1>.*:\1:p" "$here/Directory.Build.props"; }
version=$(prop Version); repo=$(prop UpdateRepository); slug=${repo#https://github.com/}
[[ "$repo" != *__* ]] || { echo "저장소 주소가 아직 임시값입니다. Directory.Build.props 의 UpdateRepository 를 정하고 release.sh 부터 다시 하세요."; exit 1; }
[[ -f "$up/PoE2PriceCheck-$version-full.nupkg" ]] || { echo "$version 묶음이 없습니다. release.sh 를 먼저 돌리세요."; exit 1; }
(cd "$up" && shasum -a 256 -c SHA256SUMS.txt)
# 올릴 파일 하나하나의 앱이 지금 주소로 만든 것이고(아니면 엉뚱한 곳을 본다) 시험용 조종 코드(UPDATE_TEST=true)가 없는지
dll=$(mktemp); trap 'rm -f "$dll"' EXIT
for f in "PoE2PriceCheck-$version-full.nupkg" PoE2PriceCheck-win-Setup.exe PoE2PriceCheck-win-Portable.zip; do
  unzip -p "$up/$f" '*/PoE2PriceCheck.dll' > "$dll" 2>/dev/null || true # 설치 파일은 앞에 실행 코드가 붙어 있어 unzip 이 경고(1)로 끝난다
  [[ -s "$dll" ]] || { echo "$f 안에서 앱을 찾지 못했습니다. release.sh 를 다시 돌리세요."; exit 1; }
  grep -qa "$repo" "$dll" || { echo "$f 안의 저장소 주소가 다릅니다. release.sh 를 다시 돌리세요."; exit 1; }
  ! grep -qa UpdateTestDriver "$dll" || { echo "$f 는 시험용으로 만든 것입니다. release.sh 를 다시 돌리세요."; exit 1; }
done

{ cat "$here/dist/notes.md"; echo; cat "$here/INSTALL.md"; echo; echo '### SHA-256'; echo '```'; grep -E 'Setup.exe|Portable.zip' "$up/SHA256SUMS.txt"; echo '```'; } > "$here/dist/release-body.md"
cmd=(gh release create "v$version" --repo "$slug" --draft --title "v$version" --notes-file "$here/dist/release-body.md" "$up"/*)
if [[ "${1:-}" == "--really-upload" ]]; then "${cmd[@]}"; else
  echo; echo "올리지 않았습니다. 올린다면: $slug 저장소에 v$version 초안으로 아래 파일을 올립니다."; ls -l "$up"
  echo; echo "정말 올리려면: windows/upload.sh --really-upload"
fi
