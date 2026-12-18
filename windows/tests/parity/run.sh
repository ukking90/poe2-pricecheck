#!/bin/bash
# 맥에서만: Swift 계산부와 C# 계산부에 같은 템 텍스트·저장된 응답을 먹여 결과를 비교한다.
# 사용: windows/tests/parity/run.sh [작업 폴더]   (실제 거래소·poe.ninja 는 부르지 않음)
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd); root=$(cd "$here/../../.." && pwd)
work=${1:-$(mktemp -d)}; port=${PORT:-18931}
mkdir -p "$work"; rm -rf "$work/swift" "$work/csharp"; mkdir -p "$work/swift" "$work/csharp"
python3 "$here/cases.py" "$root" "$work/cases.json"
python3 "$here/stub.py" "$work/cases.json" "$port" & stub=$!
trap 'kill $stub 2>/dev/null' EXIT
(cd "$here/swift" && swift build --scratch-path "$work/swiftbuild" 2>&1 | tail -1)
dotnet build "$here/csharp" -o "$work/csbuild" -v q -clp:NoSummary
until curl -s "http://127.0.0.1:$port/__log" >/dev/null; do sleep 0.2; done
time "$work/swiftbuild/debug/ParityDump" "$work/cases.json" "$root/Resources/data" "$work/swift" "$port"
curl -s "http://127.0.0.1:$port/__log" > "$work/swift/requests.json"
time dotnet "$work/csbuild/ParityDump.dll" "$work/cases.json" "$root/Resources/data" "$work/csharp" "$port"
curl -s "http://127.0.0.1:$port/__log" > "$work/csharp/requests.json"
python3 "$here/compare.py" "$work/swift" "$work/csharp" "$work/parity.md"
