#!/usr/bin/env python3
"""나눠 줄 폴더에 든 파일마다 라이선스가 함께 들어 있는지 본다. 사용: check_licenses.py <앱 폴더>
MIT 가 아닌 파일은 licenses/README.txt 에 이름이 적혀 있어야 한다. .NET 이 바뀌어 모르는 네이티브 파일이 생기면 실패로 끝나 사람이 보게 한다."""
import re, sys
from pathlib import Path

app = Path(sys.argv[1]); lic = app / "licenses"
need = ["README.txt", "netcore.app-LICENSE.txt", "netcore.app-THIRD-PARTY-NOTICES.txt", "windowsdesktop.app-LICENSE.txt", "wpf-THIRD-PARTY-NOTICES.txt",
        "winforms-THIRD-PARTY-NOTICES.txt", "dotnet-library-license.txt", "windows-sdk-license.txt", "velopack-LICENSE.txt", "velopack-rust-licenses.txt"]
bad = [f"licenses/{n} 없음" for n in need if not (lic / n).is_file() or (lic / n).stat().st_size < 200] + [f"{n} 없음" for n in ("LICENSE.txt", "NOTICE.txt") if not (app / n).is_file()]
# license-information-windows.md 기준: MIT 가 아닌 것
special = {"coreclr.dll", "Microsoft.DiaSymReader.Native.amd64.dll", "PresentationNative_cor3.dll", "vcruntime140_cor3.dll", "wpfgfx_cor3.dll", "D3DCompiler_47_cor3.dll"}
listed = (lic / "README.txt").read_text(encoding="utf-8") if (lic / "README.txt").is_file() else ""
bad += [f"{n} 이 licenses/README.txt 에 없음" for n in special if (app / n).is_file() and n not in listed]
# Velopack 을 올리고 Rust 꾸러미 라이선스를 다시 모으지 않은 경우(tools/rust_licenses.py)
velopack = re.search(r'"Velopack/([\d.]+)"', (app / "PoE2PriceCheck.deps.json").read_text())[1]
if (lic / "velopack-rust-licenses.txt").is_file() and f"(Velopack {velopack})" not in (lic / "velopack-rust-licenses.txt").read_text(encoding="utf-8").split("\n")[0]:
    bad.append(f"velopack-rust-licenses.txt 가 Velopack {velopack} 의 것이 아님")
# MIT 인 네이티브 파일(관리 코드가 아닌 것). 여기에도 위에도 없는 것이 나타나면 라이선스를 확인해야 한다
mit = {"clretwrc.dll", "clrgc.dll", "clrgcexp.dll", "clrjit.dll", "hostfxr.dll", "hostpolicy.dll", "mscordaccore.dll", "mscordbi.dll", "mscorrc.dll", "msquic.dll",
       "PenImc_cor3.dll", "System.IO.Compression.Native.dll", "createdump.exe", "PoE2PriceCheck.exe", "pricecheck-cli.exe"}


def native(p):
    d = p.read_bytes(); pe = int.from_bytes(d[0x3C:0x40], "little")
    return int.from_bytes(d[pe + 24 + 112 + 14 * 8:pe + 24 + 112 + 14 * 8 + 4], "little") == 0 if d[pe + 24:pe + 26] == b"\x0b\x02" else False


unknown = [p.name for p in app.iterdir() if p.suffix in (".dll", ".exe") and native(p) and p.name not in special | mit and not p.name.startswith("mscordaccore_")]
bad += [f"{n}: 라이선스를 모르는 네이티브 파일" for n in unknown]
for b in bad: print("  [문제]", b)
print(f"라이선스 확인: 파일 {len(need) + 2}개, MIT 가 아닌 파일 {sum((app / n).is_file() for n in special)}개, 문제 {len(bad)}건")
sys.exit(1 if bad else 0)
