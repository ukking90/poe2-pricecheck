#!/usr/bin/env python3
"""EE2(Exiled Exchange 2, MIT) 데이터를 이 앱이 쓰는 작은 JSON으로 바꾼다.

사용: python3 -I tools/build_data.py <EE2 저장소 경로> <출력 폴더>
입력: renderer/public/data/{ko,en}/{items,stats}.ndjson
출력: <출력 폴더>/{ko,en}.tsv

앱은 이 파일을 처음 시세를 볼 때만 읽고, 한동안 안 쓰면 메모리에서 내린다.
"""
import json
import os
import sys

TYPES = ["explicit", "implicit", "rune", "enchant", "crafted", "fractured",
         "desecrated", "pseudo", "skill", "sanctum"]
NS = {"ITEM": "I", "GEM": "G", "UNIQUE": "U"}


def build_items(path):
    out = []
    for line in open(path, encoding="utf-8"):
        d = json.loads(line)
        if "name" not in d:
            continue
        out.append([
            d["name"],
            d["refName"],
            NS[d["namespace"]],
            (d.get("craftable") or {}).get("category"),
            d.get("tradeTag"),
            (d.get("unique") or {}).get("base"),
        ])
    return out


def flatten_stats(path):
    for line in open(path, encoding="utf-8"):
        d = json.loads(line)
        if "stats" in d:
            # 같은 문구가 여러 스탯에 걸리는 묶음. 앱에서는 옵션 종류(explicit 등)에
            # 거래 id가 있는 후보를 고르는 것으로 단순화한다.
            for s in d["stats"]:
                yield s
        else:
            yield d


def build_stats(path):
    out = []
    for s in flatten_stats(path):
        ids = (s.get("trade") or {}).get("ids") or {}
        t = {k: v[0] for k, v in ids.items() if k in TYPES and v}
        if not t:
            continue
        matchers = []
        for m in s.get("matchers", []):
            row = [m["string"].strip()]
            if "value" in m or m.get("negate"):
                row.append(m.get("value"))
                row.append(1 if m.get("negate") else 0)
            matchers.append(row)
        entry = {"r": s["ref"], "b": s.get("better", 1), "m": matchers, "t": t}
        if (s.get("trade") or {}).get("option"):
            entry["o"] = 1
        if s.get("dp"):
            entry["dp"] = 1
        out.append(entry)
    return out


def esc(v):
    """탭·줄바꿈을 글자로 바꾼다(줄 단위 형식이므로)."""
    if v is None:
        return ""
    return str(v).replace("\\", "\\\\").replace("\t", "\\t").replace("\n", "\\n")


def write_tsv(path, data):
    """앱이 읽는 줄 단위 형식(JSON 보다 읽을 때 메모리가 적게 든다).
    I<TAB>이름<TAB>영어이름<TAB>I|G|U<TAB>분류<TAB>거래태그<TAB>고유템바탕
    S<TAB>영어ref<TAB>better<TAB>option(0/1)<TAB>종류=id|종류=id…
    M<TAB>문구<TAB>고정값<TAB>negate(0/1)     (바로 위 S 에 딸림)
    """
    with open(path, "w", encoding="utf-8") as f:
        f.write("#lang\t" + data["lang"] + "\n")
        for it in data["items"]:
            f.write("I\t" + "\t".join(esc(x) for x in it) + "\n")
        for st in data["stats"]:
            ids = "|".join(f"{k}={v}" for k, v in st["t"].items())
            f.write(f"S\t{esc(st['r'])}\t{st['b']}\t{st.get('o', 0)}\t{ids}\n")
            for m in st["m"]:
                val = m[1] if len(m) > 1 else None
                neg = m[2] if len(m) > 2 else 0
                f.write(f"M\t{esc(m[0])}\t{esc(val)}\t{neg}\n")


def main():
    src, dst = sys.argv[1], sys.argv[2]
    os.makedirs(dst, exist_ok=True)
    for lang in ("ko", "en"):
        base = os.path.join(src, "renderer", "public", "data", lang)
        data = {
            "lang": lang,
            "items": build_items(os.path.join(base, "items.ndjson")),
            "stats": build_stats(os.path.join(base, "stats.ndjson")),
        }
        p = os.path.join(dst, f"{lang}.tsv")
        write_tsv(p, data)
        print(p, len(data["items"]), "items", len(data["stats"]), "stats",
              os.path.getsize(p), "bytes")


if __name__ == "__main__":
    main()
