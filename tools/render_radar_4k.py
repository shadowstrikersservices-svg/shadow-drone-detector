#!/usr/bin/env python3
"""4K plate of the 5D box radar. The matrix is shown mid-turn. Identifier models and their cells are not drawn."""

import json
import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
PICTURE = ROOT / "identifiers" / "picture.json"
OUT = Path("/opt/cursor/artifacts/shadow-radar-5d-4k.png")
COPY = ROOT / "identifiers" / "shadow-radar-5d-4k.png"

W, H = 3840, 2160
SCALE = 2
BG = (0, 0, 0, 255)
RED = (225, 6, 0, 255)
GREY = (138, 138, 138, 255)
SILVER = (184, 184, 184, 255)
CHROME = (242, 242, 242, 255)
WHITE = (255, 255, 255, 255)

FONT = "/usr/share/fonts/truetype/macos/Inter-Regular.ttf"
FONT_MED = "/usr/share/fonts/truetype/macos/Inter-Medium.ttf"
FONT_SEMI = "/usr/share/fonts/truetype/macos/Inter-SemiBold.ttf"


def font(path, size):
    return ImageFont.truetype(path, size * SCALE)


def sx(value):
    return int(round(value * SCALE))


def text(draw, value, xy, face, fill, anchor="lt"):
    draw.text((sx(xy[0]), sx(xy[1])), value, font=face, fill=fill, anchor=anchor)


def meters(value):
    if value is None:
        return "—"
    if abs(value - round(value)) < 0.05:
        return f"{value:.0f} m"
    return f"{value:.1f} m"


def main():
    picture = json.loads(PICTURE.read_text())
    image = Image.new("RGBA", (W * SCALE, H * SCALE), BG)
    draw = ImageDraw.Draw(image)
    f_title = font(FONT_SEMI, 48)
    f_label = font(FONT_MED, 16)
    f_sub = font(FONT, 20)
    f_small = font(FONT, 16)
    f_dec = font(FONT, 18)

    text(draw, "SHADOW STRIKER SERVICES INCORPORATED", (72, 48), f_label, RED)
    text(draw, "5D box radar", (72, 78), f_title, WHITE)
    text(draw, "X and Y are the decimal matrix. Z is sea, ground, and air. W is the reading. V is the turn. Identifier models stay off the box.", (72, 148), f_sub, GREY)

    box_left, box_top, box_w, box_h = 160, 210, 3520, 1860
    draw.rectangle([sx(box_left), sx(box_top), sx(box_left + box_w), sx(box_top + box_h)], outline=SILVER, width=sx(2))
    text(draw, "5D BOX", (box_left + 18, box_top + 14), f_label, RED)
    echo = picture["echoRangeMeters"]
    text(draw, f"{meters(echo)} ring    echo {picture['echoLevelDbfs']:.0f} dBFS", (box_left + box_w - 18, box_top + 14), f_small, GREY, anchor="rt")
    scale = 720
    ox = box_left + box_w * 0.5
    oy = box_top + 980

    turn = math.radians(32)
    turn_cos = math.cos(turn)
    turn_sin = math.sin(turn)

    def project(x, y, z):
        dx = x - 0.5
        dy = y - 0.5
        xr = 0.5 + dx * turn_cos - dy * turn_sin
        yr = 0.5 + dx * turn_sin + dy * turn_cos
        return (ox + (xr - yr) * 0.8660254 * scale, oy + (xr + yr) * 0.5 * scale - z * scale)

    def segment(a, b, fill, width=1):
        draw.line([(sx(a[0]), sx(a[1])), (sx(b[0]), sx(b[1]))], fill=fill, width=max(1, sx(width)))

    outer = []
    inner = []
    for i in range(8):
        x = 1 if i & 1 else 0
        y = 1 if i & 2 else 0
        z = 1 if i & 4 else 0
        outer.append(project(x, y, z))
        inner.append(project(0.28 + x * 0.44, 0.28 + y * 0.44, 0.28 + z * 0.44))
    for i in range(8):
        bit = 1
        while bit <= 4:
            j = i | bit
            if j != i:
                segment(outer[i], outer[j], SILVER, 2)
                segment(inner[i], inner[j], (*CHROME[:3], 160), 1)
            bit *= 2
        segment(outer[i], inner[i], (*SILVER[:3], 120), 1)

    for n in range(12):
        t = n / 11
        segment(project(t, 0, 0), project(t, 1, 0), (*SILVER[:3], 90), 1)
        segment(project(0, t, 0), project(1, t, 0), (*SILVER[:3], 90), 1)
        if n % 2 == 0 or n == 11:
            dec = f"{n / 10:.1f}"
            text(draw, dec, project(t, -0.07, 0), f_dec, GREY, anchor="mm")
            text(draw, dec, project(-0.07, t, 0), f_dec, GREY, anchor="mm")

    for n in range(0, 12, 2):
        t = n / 11
        segment(project(t, 0, 0), project(t, 0, 1), (*SILVER[:3], 70), 1)
        segment(project(0, t, 0), project(0, t, 1), (*SILVER[:3], 70), 1)
        segment(project(t, 1, 0), project(t, 1, 1), (*SILVER[:3], 70), 1)
        segment(project(1, t, 0), project(1, t, 1), (*SILVER[:3], 70), 1)
        segment(project(t, 0, 1), project(t, 1, 1), (*SILVER[:3], 70), 1)
        segment(project(0, t, 1), project(1, t, 1), (*SILVER[:3], 70), 1)

    for name, z in (("SEA", 0.16), ("GROUND", 0.5), ("AIR", 0.84)):
        segment(project(0, 0, z), project(1, 0, z), (*RED[:3], 70), 1)
        segment(project(1, 0, z), project(1, 1, z), (*RED[:3], 70), 1)
        segment(project(1, 1, z), project(0, 1, z), (*RED[:3], 70), 1)
        segment(project(0, 1, z), project(0, 0, z), (*RED[:3], 70), 1)
        edge = project(0, 1, z)
        text(draw, name, (edge[0] - 14, edge[1]), f_label, RED, anchor="rm")

    text(draw, "X", project(0.5, -0.16, 0), f_label, CHROME, anchor="mm")
    text(draw, "Y", project(-0.16, 0.5, 0), f_label, CHROME, anchor="mm")
    text(draw, "Z", project(0, -0.02, 1.08), f_label, CHROME, anchor="mm")
    text(draw, "W", project(0.22, 0.22, 0.9), f_label, CHROME, anchor="mm")

    radius = min(0.47, (echo / 257.25) * 0.5)
    ring = [project(0.5 + math.sin(step / 64 * math.tau) * radius, 0.5 - math.cos(step / 64 * math.tau) * radius, 0.02) for step in range(65)]
    draw.line([(sx(p[0]), sx(p[1])) for p in ring], fill=RED, width=sx(2))
    sweep = math.radians(38)
    segment(project(0.5, 0.5, 0), project(0.5 + math.sin(sweep) * 0.5, 0.5 - math.cos(sweep) * 0.5, 0), CHROME, 2)
    vx = 0.5 + math.sin(sweep) * 0.5
    vy = 0.5 - math.cos(sweep) * 0.5
    segment(project(vx, vy, 0), project(vx, vy, 1), CHROME, 2)
    segment(project(vx, vy, 1), project(0.5, 0.5, 1), (*CHROME[:3], 140), 1)
    text(draw, "V", project(vx, vy, 1), f_label, CHROME, anchor="mm")

    OUT.parent.mkdir(parents=True, exist_ok=True)
    final = image.resize((W, H), Image.Resampling.LANCZOS).convert("RGB")
    final.save(OUT, "PNG", optimize=True)
    final.save(COPY, "PNG", optimize=True)
    print(OUT, COPY, final.size)


if __name__ == "__main__":
    main()
