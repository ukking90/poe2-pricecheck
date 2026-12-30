#!/bin/bash
# release.sh 가 모아 둔 파일(windows/dist/upload)을 GitHub 릴리스로 올린다. 기본은 무엇을 할지 보여 주기만 한다.
# 사용: windows/upload.sh                   보여 주기만
#       windows/upload.sh --really-upload   초안(draft)으로 올리고, GitHub 에 올라간 파일의 이름·크기·SHA-256 을 이 컴퓨터의 것과 하나씩 맞춰 본다.
#                                           빠지거나 덜 올라간 것은 세 번까지 다시 올리고, 그래도 안 맞으면 실패로 끝난다(초안은 남고 공개되지 않는다)
#       windows/upload.sh --publish         한 번 더 맞춰 보고 모두 같을 때만 공개한다. 공개하면 앱들이 새 버전을 본다(0.3.1 이상은 켤 때 저절로 깔린다)
# 먼저 이 커밋을 push 해 두어야 한다. 태그는 지금 커밋에 붙는다.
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

release() { gh release "$1" "v$version" --repo "$slug" "${@:2}"; }
# GitHub 에 제대로 올라가지 않은 파일들. GitHub 에 묻지 못하면 실패(다 올라간 것으로 치지 않는다)
missing() {
  local there f; there=$(release view --json assets --jq '.assets[] | "\(.state) \(.digest) \(.size) \(.name)"') || return 1
  for f in "$up"/*; do
    grep -qxF "uploaded sha256:$(shasum -a 256 "$f" | cut -d' ' -f1) $(wc -c < "$f" | tr -d ' ') $(basename "$f")" <<<"$there" || echo "$f"
  done
}
case "${1:-}" in
--really-upload)
  commit=$(git -C "$here" rev-parse HEAD)
  gh api "repos/$slug/commits/$commit" --silent || { echo "지금 커밋(${commit:0:7})이 GitHub 에 없습니다. 먼저: git push origin main"; exit 1; }
  if draft=$(release view --json isDraft --jq .isDraft 2>/dev/null); then
    [[ "$draft" == true ]] || { echo "v$version 은 이미 공개돼 있습니다. 바꾸지 않았습니다."; exit 1; }
    echo "이미 있는 v$version 초안에 이어 올립니다."
    release edit --draft --target "$commit" --title "v$version" --notes-file "$here/dist/release-body.md"
  else
    release create --draft --target "$commit" --title "v$version" --notes-file "$here/dist/release-body.md"
  fi
  # 한꺼번에 올리다 큰 파일이 빠진 적이 있어 하나씩 올린다. 명령이 성공했다고 해도 믿지 않고 GitHub 에 있는 것을 본다
  for try in 1 2 3; do
    files=$(missing) || { echo "올라간 파일을 확인하지 못했습니다. 공개하지 않았습니다. 이 명령을 다시 하세요."; exit 1; }
    [[ -n "$files" ]] || break
    while read -r f; do echo "올리는 중($try/3): $(basename "$f")"; release upload --clobber "$f" </dev/null || true; done <<<"$files"
  done
  files=$(missing) && [[ -z "$files" ]] || { echo "아직 제대로 올라가지 않은 파일이 있어 멈춥니다(공개하지 않음):"; echo "$files"; exit 1; }
  echo "초안에 모두 올라갔고 이름·크기·SHA-256 이 같습니다. 공개하려면: windows/upload.sh --publish";;
--publish)
  files=$(missing) && [[ -z "$files" ]] || { echo "올라간 파일이 이 컴퓨터의 것과 다르거나 확인하지 못해 공개하지 않았습니다:"; echo "$files"; exit 1; }
  release edit --draft=false --latest
  echo "v$version 을 공개했습니다.";;
"")
  echo; echo "올리지 않았습니다. 올린다면: $slug 저장소에 v$version 초안으로 아래 파일을 올립니다."; ls -l "$up"
  echo; echo "정말 올리려면: windows/upload.sh --really-upload && windows/upload.sh --publish";;
*) echo "모르는 인자: $1"; exit 1;;
esac
