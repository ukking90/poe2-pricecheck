#!/usr/bin/env python3
"""Swift 계산부와 C# 계산부에 똑같이 먹일 사례를 만든다(고정 난수라 늘 같음). 사용: cases.py <저장소 루트> <out.json>"""
import json, random, sys
from pathlib import Path

root, out = Path(sys.argv[1]), Path(sys.argv[2])
rnd = random.Random(20261219)
data = {}
for lang in ("ko", "en"):
    items, mods, stat = [], [], None
    for line in (root / f"Resources/data/{lang}.tsv").read_text(encoding="utf-8").split("\n"):
        f = line.split("\t")
        un = lambda s: s.replace("\\n", "\n").replace("\\t", "\t")
        if f[0] == "I": items.append(dict(name=f[1], ref=f[2], ns=f[3], cat=f[4] if len(f) > 4 else "", tag=f[5] if len(f) > 5 else "", base=f[6] if len(f) > 6 else ""))
        if f[0] == "S": stat = f
        if f[0] == "M": mods.append(dict(text=un(f[1]), ref=stat[1], ids=stat[4] if len(stat) > 4 else ""))
    data[lang] = dict(items=items, mods=mods)

W = {
    "ko": dict(cls="아이템 종류: ", rar="아이템 희귀도: ", R=dict(normal="일반", magic="마법", rare="희귀", unique="고유", currency="화폐", gem="젬"),
               ilvl="아이템 레벨: ", req="요구 사항: 레벨 {0}, 힘 {1}", stack="중첩 개수: ", q="퀄리티: +{0}% (augmented)", phys="물리 피해: ", ele="원소 피해: ",
               fire="화염 피해: ", aps="초당 공격 횟수: ", crit="치명타 명중 확률: ", ar="방어도: ", ev="회피: ", es="에너지 보호막: ", sp="정신력: ", cor="타락", unid="미확인",
               pre="접두어 속성 부여", suf="접미어 속성 부여", imp="고정 속성 부여", tier="등급", glv="레벨: ", sup="상급 ", sock="홈: S S", lang="ko",
               un=" — 변경이 불가능한 값", frac="분열된 "),
    "en": dict(cls="Item Class: ", rar="Rarity: ", R=dict(normal="Normal", magic="Magic", rare="Rare", unique="Unique", currency="Currency", gem="Gem"),
               ilvl="Item Level: ", req="Requires: Level {0}, {1} (augmented) Str", stack="Stack Size: ", q="Quality: +{0}% (augmented)", phys="Physical Damage: ",
               ele="Elemental Damage: ", fire="Fire Damage: ", aps="Attacks per Second: ", crit="Critical Hit Chance: ", ar="Armour: ", ev="Evasion Rating: ",
               es="Energy Shield: ", sp="Spirit: ", cor="Corrupted", unid="Unidentified", pre="Prefix Modifier", suf="Suffix Modifier", imp="Implicit Modifier",
               tier="Tier", glv="Level: ", sup="Superior ", sock="Sockets: S S", lang="en", un=" — Unscalable Value", frac="Fractured "),
}
WEAPONS = ["Bow", "Crossbow", "One Hand Mace", "Two Hand Mace", "Warstaff", "Spear", "Staff", "Wand", "Sceptre", "Talisman"]
ARMOUR = ["Body Armour", "Boots", "Gloves", "Helmet", "Shield", "Buckler", "Focus", "Targe"]
OTHER = ["Ring", "Amulet", "Belt", "Quiver", "Jewel", "Charm", "Flask", "TowerAugment"]
MARK = [" (implicit)", " (rune)", " (enchant)", " (crafted)", " (fractured)", " (desecrated)", ""]


def number(adv):
    v = rnd.choice([rnd.randint(1, 9), rnd.randint(1, 120), rnd.randint(1, 120), round(rnd.uniform(0.1, 9.9), 1)])
    if not adv: return str(v)
    lo, hi = v - rnd.randint(0, 5) if isinstance(v, int) else round(v * 0.8, 1), v + rnd.randint(0, 6) if isinstance(v, int) else round(v * 1.3, 1)
    return f"{v}({lo}-{hi})"


def fill(text, adv):
    while "#" in text: text = text.replace("#", number(adv), 1)
    return text


def stress():
    """사전의 모든 옵션 문구에 숫자를 넣어 20줄씩 한 템으로"""
    for lang, d in data.items():
        for adv in (False, True):
            texts = [fill(m["text"], adv) + (MARK[i % 7] if not adv else "") for i, m in enumerate(d["mods"]) if m["text"].strip()]
            for i in range(0, len(texts), 20):
                w = W[lang]
                head = f"{w['cls']}x\n{w['rar']}{w['R']['rare']}\nStress {i}\nx\n--------\n"
                body = "\n".join(texts[i:i + 20])
                if adv: body = "\n".join(f"{{ {w['pre'] if j % 2 else w['suf']} \"n\" ({w['tier']}: {j % 9 + 1}) — t }}\n{t}" for j, t in enumerate(texts[i:i + 20]))
                yield f"stress-{lang}-{'adv' if adv else 'simple'}-{i}", head + body


def made(lang, i):
    d, w = data[lang], W[lang]
    rarity = rnd.choice(["rare"] * 5 + ["magic", "magic", "normal", "unique", "unique", "currency", "gem"])
    adv = rnd.random() < 0.6
    if rarity in ("currency", "gem"):
        pool = [x for x in d["items"] if (x["ns"] == "G") == (rarity == "gem") and (rarity == "gem" or x["cat"] in ("Currency", "SoulCore", "Omen", "UncutSkillGem", "Map", "MapFragment"))]
        it = rnd.choice(pool)
        t = [f"{w['cls']}x", f"{w['rar']}{w['R'][rarity]}", it["name"], "--------", f"{w['stack']}{rnd.randint(1, 40)}/{rnd.choice([10, 20, 5000])}", "--------",
             f"{w['glv']}{rnd.randint(1, 20)}", w["q"].format(rnd.randint(1, 20)), "--------", "blah"]
        return f"made-{lang}-{i}", "\n".join(t)
    cat = rnd.choice(WEAPONS + ARMOUR * 2 + OTHER)
    bases = [x for x in d["items"] if x["ns"] == "I" and x["cat"] == cat]
    if not bases: return made(lang, i)
    base = rnd.choice(bases)
    name = [f"테스트 {i}", base["name"]]
    unid = rnd.random() < 0.1
    if rarity == "unique":
        uniques = [x for x in d["items"] if x["ns"] == "U" and x["base"]]
        u = rnd.choice(uniques)
        b = next((x for x in d["items"] if x["ref"] == u["base"] and x["ns"] == "I"), None)
        if b: base, cat = b, b["cat"]
        name = [base["name"]] if unid else [u["name"], base["name"]]
    if rarity == "magic": name = [f"날쌘 {base['name']} of x" if rnd.random() < 0.7 else base["name"]]
    if rarity == "normal": name = [(w["sup"] if rnd.random() < 0.3 else "") + base["name"]]
    if rarity == "rare" and unid: name = [base["name"]]
    t = [f"{w['cls']}{cat}", f"{w['rar']}{w['R'][rarity]}", *name, "--------"]
    prop = [w["q"].format(rnd.randint(1, 30))] if rnd.random() < 0.4 else []
    if cat in WEAPONS:
        lo = rnd.randint(5, 1200)
        prop += [f"{w['phys']}{lo:,}-{lo * 2:,} (augmented)"] if rnd.random() < 0.8 else []
        if rnd.random() < 0.4: prop += [f"{w['ele']}{rnd.randint(1, 50)}-{rnd.randint(60, 90)} (fire), {rnd.randint(1, 9)}-{rnd.randint(10, 400)} (lightning)"]
        elif rnd.random() < 0.3: prop += [f"{w['fire']}{rnd.randint(1, 50)}-{rnd.randint(60, 90)} (augmented)"]
        prop += [f"{w['crit']}{rnd.choice(['5.00', '8.25'])}%", f"{w['aps']}{rnd.uniform(0.8, 2.4):.2f}"]
    if cat in ARMOUR:
        for k in ("ar", "ev", "es"):
            if rnd.random() < 0.5: prop += [f"{w[k]}{rnd.randint(1, 2500):,} (augmented)"]
        if rnd.random() < 0.1: prop += [f"{w['sp']}{rnd.randint(10, 60)}"]
    if prop: t += prop + ["--------"]
    t += [w["req"].format(rnd.randint(1, 90), rnd.randint(1, 200)), "--------", w["sock"], "--------", f"{w['ilvl']}{rnd.randint(1, 86)}", "--------"]
    if unid: return f"made-{lang}-{i}", "\n".join(t + [w["unid"]])
    common = [m for m in d["mods"] if any(k in m["ref"] for k in ("Resistance", "maximum Life", "Movement Speed", "to Level of all", "Attack Speed", "Adds #",
              "increased Armour", "increased Evasion", "Energy Shield", "to Strength", "to Dexterity", "Mana", "Spirit", "Rarity of Items", "Physical Damage"))]
    lines = []
    if rnd.random() < 0.4: lines += ([f"{{ {w['imp']} — x }}"] if adv else []) + [fill(rnd.choice(common)["text"], adv) + ("" if adv else " (implicit)"), "--------"]
    for j in range(rnd.randint(1, 4 if rarity == "magic" else 7)):
        m = rnd.choice(common if rnd.random() < 0.8 else d["mods"])
        if adv: lines += [f"{{ {w['frac'] if rnd.random() < 0.05 else ''}{rnd.choice([w['pre'], w['suf']])} \"이름\" ({w['tier']}: {rnd.randint(1, 10)}) — 원소, 저항 }}"]
        lines += [fill(m["text"], adv) + (rnd.choice(MARK) if not adv and rnd.random() < 0.2 else "") + (w["un"] if rnd.random() < 0.05 else "")]
    t += lines
    if rnd.random() < 0.15: t += ["--------", w["cor"]]
    return f"made-{lang}-{i}", "\n".join(t)


def listing(i, cls, band):
    """거래소 매물 받기 응답 모양(학습·적정가용)"""
    ko = data["ko"]
    cat = {"armour.boots": "Boots", "weapon.crossbow": "Crossbow", "accessory.ring": "Ring"}[cls]
    base = rnd.choice([x for x in ko["items"] if x["ns"] == "I" and x["cat"] == cat])
    pool = {"Boots": ["#% increased Movement Speed", "# to maximum Life", "#% to Fire Resistance", "#% to Cold Resistance", "# to Dexterity", "#% increased Evasion Rating"],
            "Crossbow": ["# to Level of all Projectile Skills", "#% increased Physical Damage", "Adds # to # Fire Damage", "# to Accuracy Rating", "#% increased Attack Speed"],
            "Ring": ["# to maximum Life", "#% increased Rarity of Items found", "#% to Lightning Resistance", "#% to all Elemental Resistances", "# to Strength", "# to maximum Mana"]}[cat]
    mods, worth = [], 0.0
    for ref in rnd.sample(pool, rnd.randint(2, 5)):
        m = next(x for x in ko["mods"] if x["ref"] == ref and "#" in x["text"])
        sid = next((p.split("=")[1] for p in m["ids"].split("|") if p.startswith("explicit=")), None)
        if not sid: continue
        v = rnd.randint(5, 35) if "Movement" in ref or "%" in ref else rnd.randint(1, 4) if "Level" in ref else rnd.randint(10, 120)
        worth += {"#% increased Movement Speed": v / 12, "# to maximum Life": v / 60, "# to Level of all Projectile Skills": v / 1.5, "#% increased Rarity of Items found": v / 15}.get(ref, v / 200)
        mods.append(dict(description=m["text"].replace("#", str(v), 1).replace("#", str(v * 2)), hash="stat." + sid, mods=[dict(tier="P3", magnitudes=[dict(min=str(v - 2), max=str(v + 3))])]))
    ext = {}
    if cat == "Boots": ext = dict(ev=rnd.randint(40, 500), **({"ar": rnd.randint(30, 300)} if rnd.random() < 0.4 else {}))
    if cat == "Crossbow": ext = dict(pdps=round(rnd.uniform(40, 600), 2), edps=round(rnd.uniform(0, 200), 2)); worth += ext["pdps"] / 150
    cur, amount = rnd.choice([("exalted", 1), ("exalted", 1), ("chaos", 14), ("divine", 264)])
    target = {0: 2, 1: 10, 2: 40, 3: 160, 4: 800}[band] * (0.5 + worth / 2) * rnd.uniform(0.8, 1.25)
    return dict(id=f"{cls[-4:]}{band}n{i}", listing=dict(price=dict(type="~b/o", amount=round(max(target / amount, 0.1), 2), currency=cur), indexed="2026-12-14T07:17:01Z", account=dict(name="seller")),
                item=dict(baseType=base["name"], rarity="Rare", ilvl=rnd.randint(20, 82), extended=ext, explicitMods=mods))


# 플라스크·호신부: 옵션 표의 모든 옵션과 고유템을 두 언어, 고급·일반 복사로. 못 읽는 줄·빠진 줄·쉼표 소수점도 섞는다
F = {
    "ko": dict(cls=dict(lifeFlask="생명력 플라스크", manaFlask="마나 플라스크", charm="호신부"), life="생명력", mana="마나", un="미확인",
               over="{s}초 동안 {n} {k} 회복", every="{s}초마다 {n} {k} 회복", lasts="{s}초 지속", uses="사용 시 충전 {m} 중 {u} 소모", now="현재 충전량: {u}", odd=["{s}초 동안 {k} {n} 회복", "지속 {s}초", "충전 {u}/{m} 사용"],
               job=["동결에 면역", "냉각에 면역", "냉기 저항 +25%"], when="동결될 때 사용", unknown="처음 보는 옵션 12{r}% 증가", hint="(플라스크는 사용하면 효과가 적용됩니다)"),
    "en": dict(cls=dict(lifeFlask="Life Flasks", manaFlask="Mana Flasks", charm="Charms"), life="Life", mana="Mana", un="Unidentified",
               over="Recovers {n} {k} over {s} Seconds", every="Recovers {n} {k} every {s} Seconds", lasts="Lasts {s} Seconds", uses="Consumes {u} of {m} Charges on use", now="Currently has {u} Charges", odd=["Restores {n} {k} in {s} Seconds", "Lasts for {s}", "Uses {u}/{m} Charges"],
               job=["Grants Immunity to Freeze", "Grants Immunity to Chill", "+25% to Cold Resistance"], when="Used when you become Frozen", unknown="12{r}% increased Something New", hint="(Flasks apply their effect when used)"),
}
TABLE = json.loads((root / "Resources/data/flask-charm-options.json").read_text(encoding="utf-8"))
frnd = random.Random(19)


def flask(lang, slot, i, options, unique=None, clean=False):
    """옵션 표의 옵션들(또는 고유 이름 하나)로 템 하나. clean 이면 늘 다 읽히는 모양"""
    d, w, f, adv = data[lang], W[lang], F[lang], frnd.random() < 0.5
    odd = lambda p: not clean and frnd.random() < p
    num = lambda v: f"{v:,}" if frnd.random() < 0.7 else str(v)
    sec = lambda: frnd.choice(["3", "5", "3.60", "3,30", "4.5", "2.89"])
    aug = lambda: " (augmented)" if frnd.random() < 0.5 else ""
    bases = [x for x in d["items"] if x["ns"] == "I" and x["cat"] == ("Charm" if slot == "charm" else "Flask") and (slot == "charm" or x["ref"].endswith("Life Flask" if slot == "lifeFlask" else "Mana Flask"))]
    base = unique["base"] if unique else frnd.choice(bases)["name"]
    if unique: base = next((x["name"] for x in d["items"] if x["ref"] == unique["base"] and x["ns"] == "I"), base)
    if not unique and slot == "charm" and odd(0.05): base = "정화의 호신부" if lang == "ko" else "Cleansing Charm"
    unid = odd(0.06)
    rarity = "unique" if unique else "magic" if options else "normal"
    name = [base] if unid or rarity == "normal" else [unique["name"], base] if unique else [f"날쌘 {base}" if frnd.random() < 0.7 else base]
    vals = dict(n=num(frnd.choice([46, 310, 355, 920, 1104, 1642])) + aug(), k=f["life" if slot == "lifeFlask" else "mana"], s=sec(), u=f"{frnd.choice([7, 10, 20, 29, 40])}{aug()}", m=f"{frnd.choice([40, 66, 75])}{aug()}")
    prop = [w["q"].format(frnd.randint(1, 20))] if frnd.random() < 0.6 else []
    first = f["lasts"] if slot == "charm" else f["every"] if frnd.random() < 0.15 else f["over"]
    if odd(0.12): first = f["odd"][1 if slot == "charm" else 0]
    if not odd(0.05): prop.append(first.format(**vals))
    if not odd(0.05): prop.append((f["odd"][2] if odd(0.08) else f["uses"]).format(**vals))
    prop.append(f["now"].format(**vals))
    if slot == "charm": prop.append(frnd.choice(f["job"]))
    t = [f"{w['cls']}{f['cls'][slot]}", f"{w['rar']}{w['R'][rarity]}", *name, "--------", *prop, "--------", w["req"].format(60, 1), "--------", f"{w['ilvl']}{frnd.randint(1, 86)}", "--------"]
    if unid: return f"flask-{lang}-{i}", "\n".join(t + [f["un"]])
    if slot == "charm": t += ([f"{{ {w['imp']} }}"] if adv else []) + [f["when"] + ("" if adv or odd(0.2) else " (implicit)"), "--------"]
    for o in options:
        if adv: t.append(f"{{ {w['pre' if o['gen'] == 'prefix' else 'suf']} \"이름\" ({w['tier']}: {frnd.randint(1, max(o['tiers'], 1))}) — x }}")
        for s in o["stats"]:
            pool = [m["text"] for m in d["mods"] if m["ref"] == s["ref"]]
            sign = "감소" if lang == "ko" else "reduced"
            less = [x for x in pool if sign in x or "less" in x]
            text = frnd.choice(less if s.get("best") and s["best"][0] < 0 and less else [x for x in pool if x not in less] or pool)
            lo, hi = sorted(abs(b) for b in s.get("best") or [1, 1])
            v = frnd.choice([lo, hi, round(lo * 0.6, 2)])
            v = int(v) if v == int(v) else v
            t.append(text.replace("#", f"{v}({lo:g}-{hi:g})" if adv and frnd.random() < 0.8 else str(v)))
    if unique:
        refs = frnd.sample([m for m in d["mods"] if "Flask" in m["ref"] or "Charg" in m["ref"] or "Recover" in m["ref"]], frnd.randint(1, 4))
        for m in refs: t += ([f"{{ {w['R']['unique']} }}"] if adv else []) + [fill(m["text"], adv)]
    if odd(0.12): t += ([f"{{ {w['pre']} \"이름\" }}"] if adv else []) + [f["unknown"].format(r="(10-15)" if adv else "")]
    return f"flask-{lang}-{i}", "\n".join(t + ["--------", f["hint"]] + (["--------", w["cor"]] if frnd.random() < 0.1 else []))


def flasks():
    n = 0
    for lang in ("ko", "en"):
        for slot, options in TABLE["options"].items():
            pre, suf = ([o for o in options if o["gen"] == g] for g in ("prefix", "suffix"))
            combos = [[a] for a in options] + [[a, b] for a in pre for b in suf] + [[]] * 8
            for c in combos * 2: yield flask(lang, slot, n := n + 1, c)
        for u in [x for x in data[lang]["items"] if x["ns"] == "U" and any(b["ref"] == x["base"] and b["cat"] in ("Flask", "Charm") for b in data[lang]["items"])]:
            cat = next(b for b in data[lang]["items"] if b["ref"] == u["base"])
            slot = "charm" if cat["cat"] == "Charm" else "lifeFlask" if u["base"].endswith("Life Flask") else "manaFlask"
            for _ in range(4): yield flask(lang, slot, n := n + 1, [], unique=u)


fixtures = root / "Tests/PriceCoreTests/Fixtures"
fixed = [(p.stem, p.read_text(encoding="utf-8")) for p in sorted(fixtures.glob("*.txt"))]
made_items = [made(lang, i) for lang in ("ko", "en") for i in range(500)]
made_flasks = list(flasks())
priced = fixed + [m for m in made_items if rnd.random() < 0.12] + made_flasks[::40]
# 칸을 고르는 순서대로 기억한 뒤 모든 플라스크·호신부와 견준다. 장비 묶음을 바꿔 가며 여러 번
worn = []
for lang in ("ko", "en"):
    for clean in (True, False):
        for k in range(6):
            o = lambda slot: [frnd.choice([x for x in TABLE["options"][slot] if x["gen"] == g]) for g in ("prefix", "suffix")]
            worn.append([dict(slot=frnd.choice([None, *(["charm1", "charm2", "charm3"] if s == "charm" else [])]), text=flask(lang, s, 0, o(s), clean=clean)[1]) for s in ("lifeFlask", "manaFlask", "charm", "charm", "charm", "charm")])
fx = dict(fixed)
worn.append([dict(slot=s, text=fx[n]) for s, n in [(None, "ko_life_flask_magic"), (None, "ko_mana_flask_normal"), ("charm1", "ko_charm_unique"), ("charm2", "en_charm_normal"), (None, "ko_charm_new_base"), (None, "ko_charm_unique")]])
worn.append([dict(slot=None, text=fx["ko_mana_flask_normal"])])
worn.append([])
limiter = []
t = 1_000_000.0
rules = ["5:10:60,15:60:300,30:300:1800,600:21600:3600", "12:4:60,16:12:60,50:300:300", "2:10:60,15:60:300"]
for _ in range(3000):
    t += rnd.choice([0, 0.2, 1, 3, 12, 70, 400])
    kind, op = rnd.choice(["search", "fetch"]), rnd.random()
    if op < 0.6: limiter.append(dict(op="reserve", kind=kind, t=t, max=rnd.choice([0, 3, 15])))
    elif op < 0.9:
        r = rnd.choice(rules)
        st = ",".join(f"{rnd.randint(0, int(x.split(':')[0]) + 1) if rnd.random() < 0.3 else 1}:{x.split(':')[1]}:{rnd.choice([0] * 30 + [60, 300])}" for x in r.split(","))
        h = {"x-rate-limit-rules": "Ip", "x-rate-limit-ip": r, "x-rate-limit-ip-state": st}
        if rnd.random() < 0.3: h |= {"x-rate-limit-rules": "Account,Ip", "x-rate-limit-account": "3:5:60,40:300:600", "x-rate-limit-account-state": f"{rnd.randint(0, 3)}:5:0,{rnd.randint(0, 40)}:300:0"}
        limiter.append(dict(op="update", kind=kind, t=t, headers=h))
    else: limiter.append(dict(op="penalize", kind=kind, t=t, retry=rnd.choice([5, 60, 200])))
money = [[d, e] for d in (0.0009, 0.00473, 0.0095, 0.0125, 0.02, 0.05, 0.0625, 0.999, 1, 1.05, 1.25, 1.35, 2.25, 2.45, 9.95, 10.5, 11.5, 250) for e in (0, 100, 150, 264)]
money += [[rnd.uniform(0, 3), rnd.choice([100, 264.0, 258.3])] for _ in range(2000)]
json.dump(dict(
    items=[dict(id=a, text=b) for a, b in fixed + list(stress()) + made_items + made_flasks],
    worn=worn,
    gear=[dict(slot=s, text=x) for s, x in [(None, dict(fixed)["ko_magic_boots"]), ("weapon", dict(fixed)["ko_rare_crossbow"]), ("weapon2", dict(fixed)["en_crossbow_simple"]), (None, dict(fixed)["en_ring_implicit_advanced"]),
                                             ("offhand", dict(fixed)["ko_unique_focus"]), ("offhand2", dict(fixed)["en_unique_focus_advanced"])]
          + [(None, b) for a, b in made_items if a.endswith(tuple("13579")) and a.startswith("made-ko-4")]],
    priced=[a for a, _ in priced],
    scenarios=["Normal", "Empty", "Nothing", "NoNinja", "ApiError", "HttpError", "Limited"],
    limiter=limiter, money=money,
    pool={f"{cls}|{band}": [listing(i, cls, band) for i in range(100)] for cls in ("armour.boots", "weapon.crossbow", "accessory.ring") for band in range(5)},
), out.open("w", encoding="utf-8"), ensure_ascii=False)
print("items", len(fixed), "+", len(made_items), "+ 플라스크·호신부", len(made_flasks), "priced", len(priced))
