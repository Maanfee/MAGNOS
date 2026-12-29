#!/usr/bin/env python3
"""The red box the kernel draws when it stops (os/M12.Kernel/Core/PanicScreen.cs),
read back from a screen picture (QEMU's `screendump`, a PPM): its cells compared
with the glyphs of lib/M12.CoreLib/ConsoleFont.cs, the text printed. Exit 1:
no box on the picture.   panic_screen.py picture.ppm ConsoleFont.cs"""
import re, sys

data = open(sys.argv[1], "rb").read()
head = data.split(b"\n", 3)
w, h = map(int, head[1].split())
pix = head[3]
src = open(sys.argv[2], encoding="utf-8").read()
font = bytes(int(x, 16) for x in re.findall(r"0x([0-9A-Fa-f]{2})\b", src[src.index("return new byte[]"):]))
assert len(font) == 4096, len(font)
glyphs = {}
for c in range(32, 127):
    glyphs.setdefault(font[c * 16:c * 16 + 16], chr(c))
scale = max(1, w // 800)                       # PanicScreen.Initialize
RED, WHITE = b"\xa0\x00\x00", b"\xff\xff\xff"
lines = []
for r in range(h // (16 * scale)):
    text = ""
    for c in range(w // (8 * scale)):
        g = []
        for y in range(16):
            bits = 0
            for x in range(8):
                at = ((r * 16 + y) * scale * w + (c * 8 + x) * scale) * 3
                p = pix[at:at + 3]
                if p == WHITE:
                    bits |= 0x80 >> x
                elif p != RED:
                    bits = None
                    break
            if bits is None:
                break
            g.append(bits)
        if len(g) < 16:
            text = None
            break
        text += glyphs.get(bytes(g), "□")
    if text is None:
        break
    lines.append(text.rstrip())
if not lines:
    print("(no box)")
    sys.exit(1)
print("\n".join(lines))
