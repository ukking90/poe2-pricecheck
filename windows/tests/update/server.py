#!/usr/bin/env python3
"""GitHub Releases 를 흉내 내는 로컬 서버. 사용: server.py <포트> <버전=묶음 폴더>…
/__set?show=0.2.1 이면 그 버전까지만 보이고, /__set?mode=… 로 잘못된 상황을 만든다. 받은 요청은 /__log 로 본다.
  ok        정상
  down      연결을 끊는다(GitHub 이 막힘)
  limit     403(호출 한도)
  slow      답하지 않고 붙잡는다
  corrupt   업데이트 파일의 한 바이트를 바꿔 보낸다
  cut       업데이트 파일을 반만 보내고 끊는다
  nohash    릴리스 목록에서 SHA-256 을 뺀다
  badzip    해시는 목록과 맞지만 풀 수 없는 업데이트 파일을 준다(적용이 실패한다)
  mislabel  첫 번째 묶음을 0.2.9 라고 내놓는다(적용해도 버전이 0.2.9 가 되지 않는다)
  insecure  파일 주소를 http 바깥 주소로 준다"""
import hashlib, json, sys, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlparse

port, releases = int(sys.argv[1]), dict(a.split("=", 1) for a in sys.argv[2:])
state, log = dict(mode="ok", show=next(iter(releases))), []
key = lambda v: tuple(map(int, v.split(".")))


class Fake(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    def log_message(self, *a): pass

    def send(self, data, status=200, kind="application/json"):
        self.send_response(status); self.send_header("Content-Type", kind); self.send_header("Content-Length", str(len(data))); self.end_headers(); self.wfile.write(data)

    def do_GET(self):
        u = urlparse(self.path)
        if u.path == "/__set": state.update({k: v[0] for k, v in parse_qs(u.query).items()}); return self.send(b"ok")
        if u.path == "/__log": out = json.dumps(log).encode(); log.clear(); return self.send(out)
        log.append(dict(path=self.path, auth=self.headers.get("Authorization"), agent=self.headers.get("User-Agent")))
        mode = state["mode"]
        if mode == "down": self.connection.close(); self.close_connection = True; return
        if mode == "limit": return self.send(b'{"message":"API rate limit exceeded"}', 403)
        if mode == "slow": time.sleep(40); self.close_connection = True; return
        base = "http://updates.example.com/dl" if mode == "insecure" else f"http://127.0.0.1:{port}/dl"
        files = dict(releases)
        if mode == "mislabel": files["0.2.9"] = files[state["show"]]
        if u.path == "/api/v3/repos/test/poe2/releases":
            shown = sorted((v for v in files if key(v) <= key(state["show"]) or mode == "mislabel" and v == "0.2.9"), key=key, reverse=True)
            return self.send(json.dumps([dict(name=f"v{v}", tag_name=f"v{v}", prerelease=False, published_at=f"2026-12-{10 + i:02}T00:00:00Z",
                assets=[dict(name=f.name, url=f"{base}/{v}/{f.name}", browser_download_url=f"{base}/{v}/{f.name}", content_type="application/octet-stream")
                        for f in sorted(Path(files[v]).iterdir())] + ([dict(name="PoE2PriceCheck-0.2.9-full.nupkg", url=f"{base}/{v}/relabeled", browser_download_url=f"{base}/{v}/relabeled")] if v == "0.2.9" else []))
                for i, v in reversed(list(enumerate(sorted(shown, key=key))))]).encode())
        _, dl, version, name = (u.path + "///").split("/")[:4]
        folder = Path(files.get(version, "/nonexistent"))
        f = next(folder.glob("*-full.nupkg")) if name == "relabeled" else folder / name
        if dl != "dl" or not f.is_file(): return self.send(b"{}", 404)
        data = bytearray(f.read_bytes())
        garbage = b"not a zip " * 100000
        if version == "0.2.9" and name.endswith(".json"):
            data = data.replace(state["show"].encode(), b"0.2.9")
        if mode == "badzip" and version == state["show"] and name.endswith(".nupkg"): data = bytearray(garbage)
        if mode == "badzip" and version == state["show"] and name.endswith(".json"):
            feed = json.loads(data)
            for a in feed["Assets"]: a.update(SHA1=hashlib.sha1(garbage).hexdigest().upper(), SHA256=hashlib.sha256(garbage).hexdigest().upper(), Size=len(garbage))
            data = json.dumps(feed).encode()
        if mode == "cut" and name.endswith(".nupkg"):
            self.send_response(200); self.send_header("Content-Length", str(len(data))); self.end_headers(); self.wfile.write(data[:len(data) // 2]); self.close_connection = True; return
        if mode == "corrupt" and name.endswith(".nupkg"): data[len(data) // 2] ^= 0xFF
        if mode == "nohash" and name.endswith(".json"):
            feed = json.loads(data)
            for a in feed["Assets"]: a.pop("SHA256", None)
            data = json.dumps(feed).encode()
        self.send(bytes(data), kind="application/octet-stream")


ThreadingHTTPServer(("127.0.0.1", port), Fake).serve_forever()
