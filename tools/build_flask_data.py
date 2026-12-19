#!/usr/bin/env python3
"""플라스크·호신부 옵션 표(최고 등급)와 종류 목록을 앱이 쓰는 작은 JSON 으로 만든다.

사용: python3 -I tools/build_flask_data.py <poe2db 자료 폴더> <출력 폴더>
입력: <poe2db 자료 폴더>/{mods,bases}.json  (poe2db.tw 의 Life_Flasks·Mana_Flasks·Charms 쪽을 옮긴 것)
      <출력 폴더>/en.tsv                     (tools/build_data.py 가 만든 사전. 옵션 문구 → 영어 ref)
출력: <출력 폴더>/flask-charm-options.json

사실만 담는다: 어떤 옵션이 좋은지는 이 자료에 없다.
"""
import json
import os
import re
import sys

PAGES = [("lifeFlask", "Life_Flasks"), ("manaFlask", "Mana_Flasks"), ("charm", "Charms")]

# 영어 ref → 화면 문구(# 자리에 값, "+#"이면 부호를 붙임)와, 템 속성 줄에 이미 반영되는 수치
# (amount 회복량, used 사용당 충전, max 충전 최대치, seconds 호신부 지속시간)
LABELS = {
    "#% increased Amount Recovered": ("회복량 +#%", "amount"),
    "#% increased Life Recovered": ("생명력 회복 +#%", None),
    "#% increased Mana Recovered": ("마나 회복 +#%", None),
    "Removes #% of Life Recovered from Mana when used": ("회복한 생명력의 #%만큼 마나 제거", None),
    "Removes #% of Mana Recovered from Life when used": ("회복한 마나의 #%만큼 생명력 제거", None),
    "Instant Recovery": ("전부 즉시 회복", None),
    "Grants #% of Life Recovery to Minions": ("소환수도 생명력 회복 #%", None),
    "#% more Recovery if used while on Low Life": ("낮은 생명력에서 회복 #% 증폭", None),
    "#% more Recovery if used while on Low Mana": ("낮은 마나에서 회복 #% 증폭", None),
    "#% increased Recovery rate": ("회복 속도 +#%", None),
    "#% of Recovery applied Instantly": ("회복량의 #% 즉시 회복", None),
    "#% Chance to gain a charge when you kill an enemy": ("처치 시 #%로 충전 획득", None),
    "#% increased Charges gained": ("얻는 충전량 +#%", None),
    "#% increased Charges per use": ("사용당 충전 소모 +#%", "used"),
    "#% increased maximum Charges": ("충전 최대치 +#%", "max"),
    "Gains # Charges per Second": ("1초마다 충전 #", None),
    "Recover # Life when Used": ("사용 시 생명력 # 회복", None),
    "Recover # Mana when Used": ("사용 시 마나 # 회복", None),
    "Also grants # Guard": ("가호 # 부여", None),
    "#% increased Duration": ("지속시간 +#%", "seconds"),
}

# 호신부가 발동하는 때(게임 문구를 짧게): 영어 고정 옵션 → 짧은 말
WHEN = {
    "Used when you become Frozen": "동결될 때",
    "Used when you start Bleeding": "출혈할 때",
    "Used when you become Poisoned": "중독될 때",
    "Used when you become Ignited": "점화될 때",
    "Used when you become Shocked": "감전될 때",
    "Used when you become Stunned": "기절할 때",
    "Used when you are affected by a Slow": "감속될 때",
    "Used when you take Fire damage from a Hit": "화염 명중 피해를 받을 때",
    "Used when you take Cold damage from a Hit": "냉기 명중 피해를 받을 때",
    "Used when you take Lightning damage from a Hit": "번개 명중 피해를 받을 때",
    "Used when you take Chaos damage from a Hit": "카오스 명중 피해를 받을 때",
    "Used when you kill a Rare or Unique enemy": "희귀·고유 적을 처치할 때",
    "Used when you become Cursed": "저주받을 때",
}

NUM = re.compile(r"\(([\d.]+)-([\d.]+)\)|(?<![\w.#])([\d.]+)")


def matchers(path):
    """옵션 문구 → (영어 ref, 부호). 앱의 StatMatcher 와 같은 사전을 쓴다."""
    out, ref = {}, None
    for line in open(path, encoding="utf-8"):
        f = line.rstrip("\n").split("\t")
        if f[0] == "S":
            ref = f[1]
        elif f[0] == "M" and ref and f[1] not in out:
            out[f[1]] = (ref, -1 if f[3] == "1" else 1)
    return out


def stat(line, known):
    """"(93-100)% increased Life Recovered" → {ref, label, prop, best}"""
    nums = []
    for m in NUM.finditer(line):
        a, b = (float(m[1]), float(m[2])) if m[1] else (float(m[3]),) * 2
        nums.append((min(a, b), max(a, b)))
    key = NUM.sub("#", line)
    if key not in known:
        sys.exit(f"사전에 없는 옵션 문구: {line}")
    ref, sign = known[key]
    label, prop = LABELS[ref]
    out = {"ref": ref, "label": label}
    if prop:
        out["prop"] = prop
    if nums:
        assert len(nums) == 1, line
        # 크기가 작은 쪽 → 큰 쪽(감소형은 둘 다 음수: 앱 파서의 부호와 같음)
        out["best"] = [int(v) if v == int(v) else v for v in (nums[0][0] * sign, nums[0][1] * sign)]
    return out


def main():
    src, dst = sys.argv[1], sys.argv[2]
    mods = json.load(open(os.path.join(src, "mods.json"), encoding="utf-8"))
    bases = json.load(open(os.path.join(src, "bases.json"), encoding="utf-8"))
    known = matchers(os.path.join(dst, "en.tsv"))

    options, urls, kinds = {}, [], []
    for slot, page in PAGES:
        c = mods["classes"][page]
        urls.append(c["url_en"])
        rows = [m for m in c["prefixes"] + c["suffixes"] if m["tier"] == 1]
        options[slot] = [{"gen": m["gen"], "tiers": m["tiers_in_group"], "level": m["ilvl"],
                          "stats": [stat(t, known) for t in m["text_en"].split("\n")]} for m in rows]
        for b in bases["classes"][page]["bases"]:
            k = {"ref": b["name_en"], "name": b["name_kr"], "slot": slot}
            if slot == "charm":
                k["short"] = re.sub(r"의?\s*호신부$", "", b["name_kr"])
                k["when"] = WHEN[b["implicits"][0]]
            kinds.append(k)

    data = {
        "checked": mods["fetched"][:10],
        "game": "Path of Exile 2 1.0",
        "source": "poe2db.tw",
        "urls": urls,
        "note": "best 는 그 옵션 최고 등급(1등급)의 범위, level 은 그 등급이 붙기 시작하는 아이템 레벨이다. "
                "어떤 옵션이 좋은지는 이 자료에 없다.",
        "bases": kinds,
        "options": options,
    }
    path = os.path.join(dst, "flask-charm-options.json")
    with open(path, "w", encoding="utf-8") as f:
        # 한 항목이 한 줄(고친 곳이 diff 에 보이게)
        f.write("{\n")
        for k in ("checked", "game", "source", "urls", "note"):
            f.write(f"  {json.dumps(k)}: {json.dumps(data[k], ensure_ascii=False)},\n")
        f.write('  "bases": [\n' + ",\n".join("    " + json.dumps(k, ensure_ascii=False) for k in kinds) + "\n  ],\n")
        f.write('  "options": {\n' + ",\n".join(
            f'    "{s}": [\n' + ",\n".join("      " + json.dumps(o, ensure_ascii=False) for o in os_) + "\n    ]"
            for s, os_ in options.items()) + "\n  }\n}\n")
    json.load(open(path, encoding="utf-8"))
    print(path, len(kinds), "kinds", {s: len(o) for s, o in options.items()}, os.path.getsize(path), "bytes")


if __name__ == "__main__":
    main()
