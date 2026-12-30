#!/usr/bin/env python3
"""나눠 줄 파일에 개인 정보(사용자 이름·이메일·이 컴퓨터의 경로·내 장비 파일)와 노래 파일이 없는지, 실행 파일이 창 프로그램인지 본다.
사용: check_release.py <폴더>   찾으면 실패로 끝난다. 찾을 말은 지금 컴퓨터에서 읽는다(이 파일에는 적지 않는다)."""
import fnmatch, getpass, io, os, socket, struct, subprocess, sys, zipfile
from pathlib import Path

git = lambda *a: subprocess.run(["git", "config", *a], capture_output=True, text=True).stdout.strip()
home = str(Path.home())
private = {getpass.getuser(), home, git("user.email"), git("user.name"), git("--global", "user.email"), git("--global", "user.name"),
           socket.gethostname().split(".")[0], *filter(None, os.environ.get("EXTRA_WORDS", "").split(","))}
words = {w for w in private | {"/Users/", "/private/", "/home/", "C:\\Users\\"} if len(w) >= 4}
forbidden = ("my-gear.json", "my-gear-flasks.json", "my-gear*.broken-*.json", "settings.json", "poesessid.dat", "fair-live.json", "fair-weights.json", "trade-wait.json", "update-tried.txt",
             "*.mp3", "*.wav", "*.ogg", "*.m4a", "*.flac")  # 노래는 남의 저작물이라 넣지 않는다
# 이 컴퓨터의 개인 정보는 어느 파일에 있어도 문제다. 흔한 경로 모양(C:\\Users\\ 등)은 마이크로소프트·Velopack 이 만든 파일이면 알리기만 한다
ours = lambda n: n.startswith(("PoE2PriceCheck.", "PriceCore", "pricecheck-cli")) or n.endswith((".txt", ".tsv", ".json", ".nuspec", ".md"))


def files(name, data):
    """파일과, 그것이 zip·nupkg·설치 파일이면 안에 든 파일까지"""
    yield name, data
    if name.endswith((".zip", ".nupkg")) or name.endswith("Setup.exe"):
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            for i in z.infolist():
                if not i.is_dir(): yield from ((f"{name} > {n}", d) for n, d in files(i.filename, z.read(i)))


bad, count, folder = 0, 0, Path(sys.argv[1])
for p in sorted(folder.rglob("*")):
    if not p.is_file(): continue
    for name, data in files(str(p.relative_to(folder)), p.read_bytes()):
        count += 1
        last, low = name.replace("\\", "/").split("/")[-1].split(" > ")[-1], data.lower()
        for w in words:
            if any(w.lower().encode(e) in low for e in ("utf-8", "utf-16-le")):
                problem = w in private or ours(last)
                bad += problem
                print(f"  [{'문제' if problem else '참고: 남이 만든 파일 안'}] {name}: {'(개인 정보)' if w in private else w}")
        if any(fnmatch.fnmatch(last.lower(), f) for f in forbidden) or last.endswith(".pdb"): bad += 1; print(f"  [문제] 들어가면 안 되는 파일: {name}")
        if last == "PoE2PriceCheck.exe" and " > " not in name and data[:2] == b"MZ":
            subsystem = struct.unpack_from("<H", data, struct.unpack_from("<I", data, 0x3C)[0] + 24 + 68)[0]
            if subsystem != 2: bad += 1; print(f"  [문제] {name}: 창 프로그램이 아님({subsystem})")
print(f"검사한 파일 {count}개(묶음 안까지), 찾은 말 {len(words)}가지, 문제 {bad}건")
sys.exit(1 if bad else 0)
