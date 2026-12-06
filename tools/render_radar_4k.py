#!/usr/bin/env python3
"""4K plate of the 12x12 radar and the identifier pictures with their readings."""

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
GRID_LINE = (184, 184, 184, 150)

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
    cells = picture["cells"]
    image = Image.new("RGBA", (W * SCALE, H * SCALE), BG)
    draw = ImageDraw.Draw(image)
    f_title = font(FONT_SEMI, 48)
    f_label = font(FONT_MED, 16)
    f_sub = font(FONT, 20)
    f_small = font(FONT, 16)
    f_mark = font(FONT_SEMI, 26)
    f_name = font(FONT_SEMI, 32)
    f_body = font(FONT, 22)
    f_tiny = font(FONT, 15)

    text(draw, "SHADOW STRIKER SERVICES INCORPORATED", (72, 48), f_label, RED)
    text(draw, "12×12 radar", (72, 78), f_title, WHITE)
    text(draw, "The board is red, black, grey, silver, chrome, and white. The models keep their own pictures and the detector’s readings.", (72, 148), f_sub, GREY)

    board = 1500
    left, top = 72, 220
    cell = board / 12
    overlay = Image.new("RGBA", image.size, (0, 0, 0, 0))
    odraw = ImageDraw.Draw(overlay)
    for row in range(12):
        for column in range(12):
            score = cells[row * 12 + column]
            x = left + column * cell
            y = top + row * cell
            if score >= 0.9:
                odraw.rectangle([sx(x + 5), sx(y + 5), sx(x + cell - 5), sx(y + cell - 5)], fill=(*RED[:3], 235))
            elif score > 0.05:
                odraw.rectangle([sx(x + 5), sx(y + 5), sx(x + cell - 5), sx(y + cell - 5)], fill=(*RED[:3], int(70 + score * 90)))
            odraw.rectangle([sx(x), sx(y), sx(x + cell), sx(y + cell)], outline=GRID_LINE, width=max(1, sx(1.4)))
    image.alpha_composite(overlay)

    cx, cy = left + board / 2, top + board / 2
    sweep = math.radians(38)
    draw.line(
        [(sx(cx), sx(cy)), (sx(cx + board / 2 * math.sin(sweep)), sx(cy - board / 2 * math.cos(sweep)))],
        fill=CHROME,
        width=sx(3),
    )
    draw.ellipse([sx(cx - 7), sx(cy - 7), sx(cx + 7), sx(cy + 7)], fill=CHROME)

    marks = {}
    for entry in entries:
        key = (entry["cellColumn"], entry["cellRow"])
        marks.setdefault(key, "")
        if entry["mark"] not in marks[key]:
            marks[key] += entry["mark"]
    for (column, row), label in marks.items():
        text(draw, label, (left + column * cell + cell / 2, top + row * cell + cell / 2), f_mark, WHITE, anchor="mm")

    text(draw, "SENSOR", (cx + 16, cy - 28), f_tiny, GREY)
    text(draw, "257 m", (left + board - 8, top - 24), f_small, GREY, anchor="rt")
    echo = picture["echoRangeMeters"]
    text(draw, f"{meters(echo)} ring    echo {picture['echoLevelDbfs']:.0f} dBFS", (left, top + board + 16), f_small, RED)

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
