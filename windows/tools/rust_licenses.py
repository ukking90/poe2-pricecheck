#!/usr/bin/env python3
"""Velopack 의 설치 파일·Update.exe 에 들어간 Rust 꾸러미의 저작권 표시와 라이선스 본문을 한 파일로 모은다. Velopack 버전을 올릴 때만 다시 돌린다.
사용: rust_licenses.py <Velopack 소스 폴더(그 버전 태그)> <버전> > windows/licenses/velopack-rust-licenses.txt     필요한 것: cargo, 인터넷
여러 라이선스 가운데 고를 수 있는 꾸러미는 MIT(없으면 BSD 등)를 골라 그 본문만 넣는다. 같은 본문은 한 번만 적는다."""
import html, io, json, os, re, subprocess, sys, tomllib, urllib.request, zipfile
from pathlib import Path

src = Path(sys.argv[1]).resolve()
run = lambda *a: subprocess.run(a, cwd=src, capture_output=True, text=True, check=True).stdout
get = lambda url: urllib.request.urlopen(url, timeout=60).read()
kinds = [("gpl", "GNU GENERAL PUBLIC LICENSE"), ("apache", "www.apache.org/licenses/"), ("unlicense", "free and unencumbered software"),
         ("mit", "Permission is hereby granted, free of charge"), ("zlib", "This software is provided 'as-is'")]
kind = lambda text: next((k for k, mark in kinds if mark in text), "other")
clean = lambda b: "\n".join(l.rstrip() for l in b.decode("utf-8-sig", "replace").replace("\r", "").strip("\n").split("\n"))


def choose(expression, texts):
    """쓸 라이선스의 본문만 남긴다. 조건을 모두 따라야 하는 것(AND)은 고를 수 있는 부분만 줄인다"""
    texts = [t for t in texts if kind(t) != "gpl"]  # GPL 이 있는 꾸러미는 모두 다른 것을 고를 수 있다
    if " OR " in expression or "/" in expression:
        found = {kind(t) for t in texts}
        if "mit" in found: texts = [t for t in texts if kind(t) not in ("apache", "unlicense", "zlib")]
        elif "other" in found and " AND " not in expression: texts = [t for t in texts if kind(t) != "apache"]
    return texts


entries = []  # (이름, 버전, 라이선스, 주소, 본문들)
crates = {}
for target in ("i686", "x86_64", "aarch64"):
    tree = run("cargo", "tree", "--locked", "-p", "velopack_bins", "--features", "windows", "--target", f"{target}-pc-windows-msvc", "-e", "normal", "--prefix", "none", "-f", "{p}")
    crates |= {tuple(l.split()[:2]): 0 for l in tree.splitlines() if l and "(/" not in l}
registry = next((Path(os.environ.get("CARGO_HOME", Path.home() / ".cargo")) / "registry/src").iterdir())
apache = clean((registry / "fluent-0.17.0/LICENSE-APACHE").read_bytes())
for name, version in sorted(crates):
    d = registry / f"{name}-{version[1:]}"
    info = tomllib.loads((d / "Cargo.toml").read_text())["package"]
    files = [f for f in sorted(d.rglob("*")) if f.is_file() and re.search(r"licen[sc]e|copying|copyright|notice", f.name, re.I) and f.suffix not in (".rs", ".py", ".toml", ".yml", ".h", ".c")]
    texts = [clean(f.read_bytes()) for f in files]
    # 꾸러미 안에 본문이 없는 것: 원래 저장소나 만든 곳에서 가져온다
    if name == "fluent-langneg": texts = [clean(get("https://raw.githubusercontent.com/projectfluent/fluent-langneg-rs/main/LICENSE-MIT"))]
    if name == "webview2-com-sys":  # 마이크로소프트의 WebView2Loader 가 함께 들어간다
        with zipfile.ZipFile(io.BytesIO(get("https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/1.0.2903.40"))) as z: loader = z.read("LICENSE.txt")
        texts = [clean(get("https://raw.githubusercontent.com/wravery/webview2-rs/main/LICENSE")), clean(loader)]
    if name in ("fs_at", "intl_pluralrules"):  # 저장소에도 본문이 없고 Apache-2.0 을 고를 수 있다고만 적혀 있다
        texts = ["Copyright " + ", ".join(re.sub(r"\s*<.*?>", "", a) for a in info["authors"]) + " (Cargo.toml 의 authors)", apache]
    entries.append((name, version[1:], info["license"], info.get("repository", ""), choose(info["license"], texts) if name != "intl_pluralrules" else texts))

# Rust 표준 라이브러리: 함께 설치된 저작권 문서에서
doc = (Path(run("rustc", "--print", "sysroot").strip()) / "share/doc/rust/COPYRIGHT-library.html").read_text()
mit = clean((registry / "fluent-0.17.0/LICENSE-MIT").read_bytes())
std = "Rust 표준 라이브러리의 저작권은 만든 사람들에게 있다(https://thanks.rust-lang.org).\n\n" + mit[mit.index("Permission is hereby granted"):]
entries.append(("Rust 표준 라이브러리", "", "MIT OR Apache-2.0", "https://github.com/rust-lang/rust", [std]))
for part in re.split(r"<h3>\W*", doc[doc.rindex("Out-of-tree dependencies"):])[1:]:
    title = part[:part.index("</h3>")]
    if re.search(r"sgx|hermit|r-efi|wasi|gnu|aarch64|unwinding", title): continue  # 윈도우용에 쓰이지 않는 것
    license = html.unescape(re.search(r"License:</b> (.*?)</p>", part)[1])
    entries.append((title.rsplit("-", 1)[0] + "(표준 라이브러리)", title.rsplit("-", 1)[1], license, re.search(r'href="(.*?)"', part)[1],
                    choose(license, [clean(html.unescape(t).encode()) for t in re.findall(r"<pre>(.*?)</pre>", part, re.S)])))

numbers = {}
print(f"설치 파일과 Update.exe(Velopack {sys.argv[2]})에 들어 있는 Rust 꾸러미의 저작권 표시와 라이선스 본문\n")
print("- 목록은 그 버전의 소스에서 cargo tree 로 뽑은 윈도우용 의존 꾸러미다. 만들 때만 쓰이고 파일에는 들어가지 않은 것도 조금 섞여 있다.")
print("- 여러 라이선스 가운데 고를 수 있는 꾸러미는 하나를 골라 그 본문만 실었다. 대괄호 안의 수는 아래 본문의 번호다.\n")
for name, version, license, url, texts in entries:
    if not any(len(t) > 400 for t in texts): sys.exit(f"{name} {version}: 라이선스 본문을 찾지 못함")
    refs = [numbers.setdefault(re.sub(r"\s+", " ", t), (len(numbers) + 1, t))[0] for t in texts]
    print(f"{(name + ' ' + version).strip()}  {license}  {url}  {sorted(set(refs))}")
for n, text in numbers.values(): print(f"\n\n{'=' * 30} [{n}] {'=' * 30}\n\n{text}")
print(f"꾸러미 {len(entries)}개, 본문 {len(numbers)}개", file=sys.stderr)
