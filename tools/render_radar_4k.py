#!/usr/bin/env python3
"""4K plate of the 4D box radar and the identifier pictures with their readings."""

import json
import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
PICTURE = ROOT / "identifiers" / "picture.json"
IMAGES = ROOT / "identifiers" / "images"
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


def paste_photo(canvas, filename, x, y, size):
    photo = Image.open(IMAGES / filename).convert("RGBA")
    box = sx(size)
    photo.thumbnail((box, box), Image.Resampling.LANCZOS)
    plate = Image.new("RGBA", (box, box), (0, 0, 0, 0))
    plate.paste(photo, ((box - photo.width) // 2, (box - photo.height) // 2), photo)
    canvas.alpha_composite(plate, (sx(x), sx(y)))


def main():
    picture = json.loads(PICTURE.read_text())
    entries = picture["entries"]
    image = Image.new("RGBA", (W * SCALE, H * SCALE), BG)
    draw = ImageDraw.Draw(image)
    f_title = font(FONT_SEMI, 48)
    f_label = font(FONT_MED, 16)
    f_sub = font(FONT, 20)
    f_small = font(FONT, 16)
    f_name = font(FONT_SEMI, 32)
    f_body = font(FONT, 22)
    f_tiny = font(FONT, 15)

    text(draw, "SHADOW STRIKER SERVICES INCORPORATED", (72, 48), f_label, RED)
    text(draw, "4D box radar", (72, 78), f_title, WHITE)
    text(draw, "X and Y are the decimal board. Z is sea, ground, and air. W is the reading.", (72, 148), f_sub, GREY)

    box_left, box_top, box_w, box_h = 72, 210, 1520, 1860
    draw.rectangle([sx(box_left), sx(box_top), sx(box_left + box_w), sx(box_top + box_h)], outline=SILVER, width=sx(2))
    text(draw, "4D BOX", (box_left + 18, box_top + 14), f_label, RED)
    echo = picture["echoRangeMeters"]
    text(draw, f"{meters(echo)} ring    echo {picture['echoLevelDbfs']:.0f} dBFS", (box_left + box_w - 18, box_top + 14), f_small, GREY, anchor="rt")
    f_dec = font(FONT, 13)
    scale = 560
    ox = box_left + box_w * 0.40
    oy = box_top + 820

    def project(x, y, z):
        return (ox + (x - y) * 0.8660254 * scale, oy + (x + y) * 0.5 * scale - z * scale)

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
    segment(
        project(0.5 + math.sin(sweep) * 0.5, 0.5 - math.cos(sweep) * 0.5, 0),
        project(0.5 + math.sin(sweep) * 0.5, 0.5 - math.cos(sweep) * 0.5, 1),
        CHROME,
        2,
    )

    def space_z(domain):
        if domain == "sea":
            return 0.16
        if domain == "land":
            return 0.5
        return 0.84

    def space_word(domain):
        if domain == "sea":
            return "SEA"
        if domain == "land":
            return "GROUND"
        return "AIR"

    rail_x = ox + scale * 1.15
    for index, entry in enumerate(entries):
        x = (entry["cellColumn"] + 0.5) / 12
        y = (entry["cellRow"] + 0.5) / 12
        z = space_z(entry["domain"])
        spot = project(x, y, z)
        label_y = oy - scale * 0.95 + index * 28
        segment(project(x, y, 0.02), spot, (*CHROME[:3], 120), 1)
        segment(spot, (rail_x - 12, label_y), (*SILVER[:3], 120), 1)
        r = 7 if entry["pinned"] else 5
        fill = RED if entry["pinned"] else CHROME
        draw.ellipse([sx(spot[0] - r), sx(spot[1] - r), sx(spot[0] + r), sx(spot[1] + r)], fill=fill)
        reading = "1.00" if entry["pinned"] else "0.62"
        text(draw, f"{entry['mark']} {space_word(entry['domain'])}  {reading}", (rail_x, label_y), f_tiny, WHITE, anchor="lm")

    panel_x = 1660
    row_h = 250
    photo = 220
    for index, entry in enumerate(entries):
        y = 210 + index * row_h
        paste_photo(image, entry["image"], panel_x, y, photo)
        tx = panel_x + photo + 28
        military = "   MIL" if entry["military"] else ""
        fix = "PINNED" if entry["pinned"] else "RADIO ONLY"
        text(draw, entry["name"], (tx, y + 8), f_name, WHITE)
        text(draw, f"{entry['kind']}   {entry['domain']}{military}", (tx, y + 52), f_body, RED if entry["military"] else SILVER)
        text(draw, f"{entry['wingspanMeters']:.2f} m    {entry['sizeClass']}    {entry['rotors']} rotors", (tx, y + 86), f_body, WHITE)
        text(draw, f"cell {entry['cellColumn']},{entry['cellRow']}    {meters(entry['rangeMeters'])}    {entry['signal']} dBm    {fix}", (tx, y + 120), f_body, CHROME)
        text(draw, entry["apId"], (tx, y + 154), f_body, GREY)
        text(draw, entry["why"], (tx, y + 188), f_body, GREY)

    OUT.parent.mkdir(parents=True, exist_ok=True)
    final = image.resize((W, H), Image.Resampling.LANCZOS).convert("RGB")
    final.save(OUT, "PNG", optimize=True)
    final.save(COPY, "PNG", optimize=True)
    print(OUT, COPY, final.size, len(entries))


if __name__ == "__main__":
    main()
