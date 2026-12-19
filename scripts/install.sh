#!/bin/zsh
# 릴리스 빌드 → .app 조립 → ad-hoc 서명 → ~/Applications 에 설치.
# 사용: scripts/install.sh [--open]
set -euo pipefail
cd "$(dirname "$0")/.."

APP_NAME="PoE2PriceCheck"
DEST_DIR="$HOME/Applications"
BUILD_DIR="build"
APP="$BUILD_DIR/$APP_NAME.app"

swift build -c release --product "$APP_NAME"
BIN="$(swift build -c release --show-bin-path)/$APP_NAME"

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources/data"
cp "$BIN" "$APP/Contents/MacOS/$APP_NAME"
cp Resources/Info.plist "$APP/Contents/Info.plist"
cp Resources/data/ko.tsv Resources/data/en.tsv Resources/data/build-crossbow-tactician.json \
  Resources/data/flask-charm-options.json Resources/data/flask-charm-usage.json "$APP/Contents/Resources/data/"
cp LICENSE NOTICE "$APP/Contents/Resources/"

# ad-hoc 서명(개발자 인증서 없음). 다시 설치하면 서명이 바뀌어 손쉬운 사용 권한을 다시 켜야 할 수 있다.
codesign --force --sign - --options runtime --timestamp=none "$APP"
codesign --verify --strict "$APP"

# 실행 중이면 끄고 바꾼다
if pgrep -x "$APP_NAME" >/dev/null; then
  osascript -e "tell application id \"local.poe2-pricecheck-mac\" to quit" >/dev/null 2>&1 || true
  sleep 1
  pkill -x "$APP_NAME" 2>/dev/null || true
fi
mkdir -p "$DEST_DIR"
rm -rf "$DEST_DIR/$APP_NAME.app"
cp -R "$APP" "$DEST_DIR/"
echo "설치됨: $DEST_DIR/$APP_NAME.app"

if [[ "${1:-}" == "--open" ]]; then
  open "$DEST_DIR/$APP_NAME.app"
fi
