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
    text(draw, "Matrix radar", (72, 78), f_title, WHITE)
    text(draw, "One box. Airspace, groundspace, and sea space. 0.40 is the ping. 1.00 is a pin. The axis is 0.0 to 1.1.", (72, 148), f_sub, GREY)

    spaces = picture.get("spaces") or [{"name": "airspace", "domain": "air", "cells": cells}]
    box_left, box_top, box_w, box_h = 72, 210, 1520, 1860
    draw.rectangle([sx(box_left), sx(box_top), sx(box_left + box_w), sx(box_top + box_h)], outline=SILVER, width=sx(2))
    text(draw, "MATRIX", (box_left + 18, box_top + 14), f_label, RED)
    echo = picture["echoRangeMeters"]
    text(draw, f"{meters(echo)} ring    echo {picture['echoLevelDbfs']:.0f} dBFS", (box_left + box_w - 18, box_top + 14), f_small, GREY, anchor="rt")
    f_dec = font(FONT, 11)
    slot = (box_h - 48) / len(spaces)
    for index, space in enumerate(spaces):
        slot_top = box_top + 42 + index * slot
        text(draw, space["name"].upper(), (box_left + 64, slot_top), f_label, RED)
        grid = min(520, slot - 58)
        cell = grid / 12
        origin_x = box_left + 70
        origin_y = slot_top + 28
        space_cells = space["cells"]
        marks = {}
        for entry in entries:
            if entry["domain"] != space["domain"]:
                continue
            key = (entry["cellColumn"], entry["cellRow"])
            marks.setdefault(key, "")
            if entry["mark"] not in marks[key]:
                marks[key] += entry["mark"]
        overlay = Image.new("RGBA", image.size, (0, 0, 0, 0))
        odraw = ImageDraw.Draw(overlay)
        for row in range(12):
            for column in range(12):
                score = space_cells[row * 12 + column]
                x = origin_x + column * cell
                y = origin_y + row * cell
                if score >= 0.9:
                    odraw.rectangle([sx(x + 2), sx(y + 2), sx(x + cell - 2), sx(y + cell - 2)], fill=(*RED[:3], 235))
                elif score > 0.05:
                    odraw.rectangle([sx(x + 2), sx(y + 2), sx(x + cell - 2), sx(y + cell - 2)], fill=(*RED[:3], int(70 + score * 90)))
                odraw.rectangle([sx(x), sx(y), sx(x + cell), sx(y + cell)], outline=GRID_LINE, width=max(1, sx(1)))
        image.alpha_composite(overlay)
        for row in range(12):
            for column in range(12):
                score = space_cells[row * 12 + column]
                if score <= 0.05:
                    continue
                x = origin_x + column * cell
                y = origin_y + row * cell
                mark = marks.get((column, row), "")
                if mark:
                    text(draw, mark, (x + cell / 2, y + cell / 2 - 7), f_tiny, WHITE, anchor="mm")
                    text(draw, f"{score:.2f}", (x + cell / 2, y + cell / 2 + 8), f_dec, WHITE, anchor="mm")
                else:
                    text(draw, f"{score:.2f}", (x + cell / 2, y + cell / 2), f_dec, WHITE, anchor="mm")
        for n in range(12):
            dec = f"{n / 10:.1f}"
            text(draw, dec, (origin_x + n * cell + cell / 2, origin_y + grid + 4), f_dec, GREY, anchor="mt")
            text(draw, dec, (origin_x - 8, origin_y + n * cell + cell / 2), f_dec, GREY, anchor="rm")
        cx, cy = origin_x + grid / 2, origin_y + grid / 2
        sweep = math.radians(38)
        draw.line(
            [(sx(cx), sx(cy)), (sx(cx + grid / 2 * math.sin(sweep)), sx(cy - grid / 2 * math.cos(sweep)))],
            fill=CHROME,
            width=sx(2),
        )
        draw.ellipse([sx(cx - 4), sx(cy - 4), sx(cx + 4), sx(cy + 4)], fill=CHROME)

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
