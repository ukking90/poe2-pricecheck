#!/usr/bin/env python3
"""Swift 결과와 C# 결과를 값까지 맞대 보고 표로 적는다. 사용: compare.py <swift 폴더> <csharp 폴더> [표.md]"""
import json, sys
from collections import defaultdict
from pathlib import Path

a, b = Path(sys.argv[1]), Path(sys.argv[2])
TOL = 1e-9
TIME_TOL = 1e-6  # 요청 한도의 초: Swift Date(2001년부터 센 배정밀도 초)와 .NET DateTime(100ns 단위)의 표현 차이
worst = 0.0


def prune(v):
    """없는 값과 null 은 같은 것으로 본다"""
    if isinstance(v, dict): return {k: prune(x) for k, x in v.items() if x is not None}
    return [prune(x) for x in v] if isinstance(v, list) else v


def diff(x, y, path="", tol=TOL):
    global worst
    num = lambda v: isinstance(v, (int, float)) and not isinstance(v, bool)
    if num(x) and num(y):
        d = abs(x - y) / max(1, abs(x), abs(y))
        if d <= tol == TOL: worst = max(worst, d)
        return [] if d <= tol else [(path, x, y)]
    if isinstance(x, dict) and isinstance(y, dict): return [d for k in sorted(x.keys() | y.keys()) for d in diff(x.get(k), y.get(k), f"{path}.{k}", tol)]
    if isinstance(x, list) and isinstance(y, list) and len(x) == len(y): return [d for i, (p, q) in enumerate(zip(x, y)) for d in diff(p, q, f"{path}[{i}]", tol)]
    return [] if x == y and type(x) == type(y) else [(path, x, y)]


load = lambda p: prune(json.loads(p.read_text(encoding="utf-8")))
A, B = load(a / "out.json"), load(b / "out.json")


def requests(p):
    """사례(리그 이름)마다 보낸 요청 목록. 한꺼번에 보내는 poe.ninja 요청은 순서가 정해져 있지 않아 정렬해서 본다"""
    by = defaultdict(list)
    for r in load(p / "requests.json"): by[r.pop("league")].append(r)
    return {k: [r for r in v if r["host"] != "poe.ninja"] + sorted((r for r in v if r["host"] == "poe.ninja"), key=lambda r: json.dumps(r, sort_keys=True)) for k, v in by.items()}


# 화폐 교환 매물: 거래소 응답이 개체(사전)라 Swift 에서는 값이 같은 매물끼리의 순서가 실행할 때마다 바뀐다 → 값·id 순으로 맞춰 본다
for side in (A, B):
    for g in side.values():
        for q in g.values():
            if isinstance(q, dict) and q.get("source") == "거래소 화폐 교환": q["listings"].sort(key=lambda l: (l["amount"], l["id"]))

A["8 보낸 요청(주소·본문·차례)"], B["8 보낸 요청(주소·본문·차례)"] = requests(a), requests(b)
def saved(p):
    """기억한 칸과 글. 플라스크·호신부는 옆 파일(my-gear-flasks.json)에 있다"""
    out = {}
    for f in sorted(p.glob("my-gear*.json")) + sorted(p.glob("worn/*/*.json")):
        j = load(f); rel = str(f.relative_to(p)); out[f"{rel}|version"] = j["version"]
        out |= {f"{rel}|{k}": v["text"] for k, v in j["slots"].items()}
    return out


A["9 저장 파일(my-gear.json, my-gear-flasks.json)"], B["9 저장 파일(my-gear.json, my-gear-flasks.json)"] = saved(a), saved(b)
rows, kinds = [], defaultdict(list)
for g in sorted(A.keys() | B.keys()):
    x, y = A.get(g, {}), B.get(g, {})
    bad = 0
    for k in sorted(x.keys() | y.keys()):
        ds = diff(x.get(k), y.get(k), tol=TIME_TOL if g.startswith("4") else TOL)
        bad += bool(ds)
        for path, p, q in ds: kinds[(g, "".join(c for c in path if not c.isdigit()))].append((k, p, q))
    rows.append((g, len(x.keys() | y.keys()), bad))
lines = ["| 비교 | 사례 | 같음 | 다름 |", "|---|---:|---:|---:|"] + [f"| {g} | {n} | {n - d} | {d} |" for g, n, d in rows]
lines += [f"| 합계 | {sum(r[1] for r in rows)} | {sum(r[1] - r[2] for r in rows)} | {sum(r[2] for r in rows)} |", "", f"숫자는 상대 오차 {TOL:g} 안이면 같음으로 봤다(실제 최대 {worst:.1e}). 요청 한도의 초만 {TIME_TOL:g}."]
seen = defaultdict(int)
for g, qs in A.items():
    if not g.startswith("7"): continue
    for q in qs.values():
        for key in ("verdict", "source"): seen[q.get(key, "오류")] += 1
        seen["적정가 " + q.get("fair", {}).get("kind", "없음")] += 1
# 플라스크·호신부 사례가 여러 경우를 정말 지나갔는지
words = ["차이 없음", "수치는 같음", "읽은 수치는 같음", "수치를 견줄 수 없음", "읽지 못함", "회복량 ", "지속시간 ", "사용당 충전", "퀄리티", "그 밖의 속성", "옵션: ", "이 템만", "내 것만", "하는 일이 다름", "기억 전", "미확인이라", "이 고유의 범위", "최고 등급", "최고 1등급은"]
got = [("\n".join(v["lines"] + v["options"])) for k, v in A.get("3b 플라스크·호신부 기억·비교", {}).items() if "lines" in v]
lines += ["", "플라스크·호신부 비교가 지나간 경우: " + ", ".join(f"{w.strip(': ')} {sum(w in x for x in got)}" for w in words)]
lines += ["", "조회 사례가 지나간 경우: " + ", ".join(f"{k} {v}" for k, v in sorted(seen.items(), key=lambda p: -p[1]))]
print("\n".join(lines))
for (g, path), xs in sorted(kinds.items()):
    print(f"\n[다름] {g} {path}: {len(xs)}건")
    for k, p, q in xs[:3]: print(f"    {k}\n      swift: {str(p)[:200]}\n      c#   : {str(q)[:200]}")
if len(sys.argv) > 3: Path(sys.argv[3]).write_text("\n".join(lines) + "\n", encoding="utf-8")
sys.exit(1 if kinds else 0)
