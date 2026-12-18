#!/usr/bin/env python3
"""거래소·poe.ninja 를 흉내 내는 로컬 서버. 저장해 둔 응답과 만든 매물만 준다(실제 거래소를 부르지 않음).
리그 이름이 "<상황>.<사례>" 라서 상황별로 다르게 답하고, 받은 요청을 차례로 적어 둔다. 사용: stub.py <cases.json> <포트>"""
import json, sys, threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, unquote, urlparse

here = Path(__file__).parent
R = json.loads((here / "responses.json").read_text(encoding="utf-8"))
C = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))
fixtures = here / "../../../Tests/PriceCoreTests/Fixtures"
REAL = {k: json.loads((fixtures / f"kakao_fetch_{k}.json").read_text(encoding="utf-8"))["result"] for k in ("boots", "crossbow")}
BY_ID = {l["id"]: l for ls in list(C["pool"].values()) + list(REAL.values()) for l in ls}
CATEGORY = {}
for lang in ("ko", "en"):
    for line in (here / f"../../../Resources/data/{lang}.tsv").read_text(encoding="utf-8").split("\n"):
        f = line.split("\t")
        if f[0] == "I" and f[3] == "I": CATEGORY[f[1]] = f[4]
BANDS = {(None, 5): 0, (5, 20): 1, (20, 80): 2, (80, 400): 3, (400, None): 4}
log, seen, gate = [], {}, threading.Lock()
LIMITS = {"X-Rate-Limit-Rules": "Ip", "X-Rate-Limit-Ip": "3000:10:60", "X-Rate-Limit-Ip-State": "1:10:0"}


class Stub(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    def log_message(self, *a): pass

    def answer(self, body, status=200, headers={}):
        raw = json.dumps(body, ensure_ascii=False).encode() if body is not None else b"oops"
        self.send_response(status)
        for k, v in {"Content-Type": "application/json", "Content-Length": str(len(raw)), **headers}.items(): self.send_header(k, v)
        self.end_headers()
        self.wfile.write(raw)

    def do_GET(self): self.handle_it(None)
    def do_POST(self): self.handle_it(json.loads(self.rfile.read(int(self.headers.get("Content-Length") or 0)) or b"{}"))

    def handle_it(self, body):
        u = urlparse(self.path)
        path, query = unquote(u.path), {k: v[0] for k, v in parse_qs(u.query).items()}
        if path == "/__log":
            with gate: out = list(log); log.clear(); seen.clear()
            return self.answer(out)
        host = self.headers.get("X-Orig-Host", "")
        if "fetch" in path: league = query.get("query", "").split("~")[0]
        else: league = query.get("league") or path.rsplit("/", 1)[-1]
        with gate: log.append(dict(league=league, host=host, method=self.command, path=path, query=query, body=body, agent=bool(self.headers.get("User-Agent")), cookie=self.headers.get("Cookie")))
        scenario = league.split(".")[0]
        if host == "poe.ninja":
            if scenario == "NoNinja": return self.answer(None, 500)
            return self.answer(R["ninja"].get(query["type"], {"lines": [], "items": []}))
        if path.endswith("data/leagues"): return self.answer(R["leagues"], headers=LIMITS)
        if scenario == "ApiError": return self.answer({"error": {"code": 2, "message": "Unknown item base type"}}, 400, LIMITS)
        if scenario == "HttpError": return self.answer(None, 503)
        if scenario == "Limited": return self.answer({"error": {"code": 3, "message": "Rate limit exceeded"}}, 429, {"Retry-After": "77"})
        if "/exchange/" in path: return self.answer(R["exchange"], headers=LIMITS)
        if "/fetch/" in path: return self.answer({"result": [BY_ID.get(i) for i in path.rsplit("/", 1)[-1].split(",")]}, headers=LIMITS)
        # 검색
        with gate: n = seen[league] = seen.get(league, 0) + 1
        if scenario == "Nothing" or (scenario == "Empty" and n == 1): return self.answer({"id": f"{league}~q{n}", "result": [], "total": 0}, headers=LIMITS)
        filters = body["query"].get("filters", {})
        cls = filters.get("type_filters", {}).get("filters", {}).get("category", {}).get("option")
        if cls:
            p = filters["trade_filters"]["filters"]["price"]
            ids = [l["id"] for l in C["pool"][f"{cls}|{BANDS[(p.get('min'), p.get('max'))]}"]]
        else:
            cat = CATEGORY.get(body["query"].get("type"), "")
            cls = {"Boots": "armour.boots", "Crossbow": "weapon.crossbow"}.get(cat, "accessory.ring")
            real = [l["id"] for l in REAL.get({"Boots": "boots", "Crossbow": "crossbow"}.get(cat), [])]
            few = 2 if len(json.dumps(body)) % 5 == 0 else 60  # 매물이 적은 경우도
            ids = (real + [l["id"] for l in C["pool"][f"{cls}|{len(json.dumps(body, ensure_ascii=False)) % 3}"]])[:few]
        self.answer({"id": f"{league}~q{n}", "result": ids, "total": len(ids)}, headers=LIMITS)


ThreadingHTTPServer(("127.0.0.1", int(sys.argv[2])), Stub).serve_forever()
