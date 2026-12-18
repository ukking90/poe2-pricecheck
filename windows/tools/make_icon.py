#!/usr/bin/env python3
"""앱 아이콘(가격표 모양)을 그려 .ico 로 저장한다. 사용: make_icon.py <out.ico>"""
import struct, sys, zlib


def inside(x, y):
    """(0~1 좌표) 바탕 원 / 가격표 / 구멍"""
    if (x - .5) ** 2 + (y - .5) ** 2 > .48 ** 2: return None
    # 45도 돌린 가격표: u 는 긴 쪽, v 는 짧은 쪽
    u, v = ((x - .5) + (y - .5)) * .7071, ((y - .5) - (x - .5)) * .7071
    tag = -.16 <= u <= .30 and abs(v) <= .17 or -.33 <= u < -.16 and abs(v) <= .17 - (-.16 - u) * .62
    if not tag: return (30, 34, 48)
    if (u + .19) ** 2 + v ** 2 < .042 ** 2: return (30, 34, 48)
    if .0 <= u <= .22 and (abs(v - .05) < .018 or abs(v + .05) < .018): return (126, 78, 10)
    return (245, 176, 46)


def png(n, s=4):
    rows = b""
    for j in range(n):
        rows += b"\0"
        for i in range(n):
            hit = [c for a in range(s) for b in range(s) if (c := inside((i + (a + .5) / s) / n, (j + (b + .5) / s) / n))]
            rows += bytes([*(sum(c[k] for c in hit) // len(hit) for k in range(3)), 255 * len(hit) // s ** 2]) if hit else b"\0\0\0\0"
    chunk = lambda t, d: struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", n, n, 8, 6, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(rows, 9)) + chunk(b"IEND", b"")


sizes = [16, 20, 24, 32, 40, 48, 64, 256]
images = [png(n) for n in sizes]
head, body, at = struct.pack("<HHH", 0, 1, len(sizes)), b"", 6 + 16 * len(sizes)
for n, p in zip(sizes, images):
    head += struct.pack("<BBBBHHII", n % 256, n % 256, 0, 0, 1, 32, len(p), at)
    at += len(p)
    body += p
open(sys.argv[1], "wb").write(head + body)
