#!/usr/bin/env python3
"""Render shared panel layout JSON with Pillow. A layout check, not a Tizen emulator."""
import argparse
import json
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


def wrapped(text, font, width):
    lines = []
    for paragraph in text.split("\n"):
        line = ""
        for word in paragraph.split(" "):
            candidate = (line + " " + word).strip()
            if line and font.getlength(candidate) > width:
                lines.append(line)
                line = ""
            # Native ellipsis also needs bounds for a long unbroken room name.
            for char in (" " if line else "") + word:
                if line and font.getlength(line + char) > width:
                    lines.append(line)
                    line = ""
                line += char
        lines.append(line)
    return lines


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--font", type=Path)
    parser.add_argument("--assets", type=Path, help="Also export rounded native backgrounds to this resource directory")
    args = parser.parse_args()
    candidates = [args.font] if args.font else [
        Path("/System/Library/Fonts/HelveticaNeue.ttc"),
        Path("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"),
    ]
    font_path = next((p for p in candidates if p and p.is_file()), None)
    if not font_path:
        parser.error("Pass --font with a readable TTF or TTC font.")
    if args.assets:
        args.assets.mkdir(parents=True, exist_ok=True)
    shapes = set()
    for path in sorted(args.directory.glob("*.json")):
        scene = json.loads(path.read_text())
        image = Image.new("RGB", (scene["width"], scene["height"]), "#" + scene["background"])
        draw = ImageDraw.Draw(image)
        clipped = []
        for element in scene["elements"]:
            x, y, w, h = (element[k] for k in ("X", "Y", "Width", "Height"))
            colour = "#" + element["Colour"]
            if element["Text"] is None:
                radius = element.get("Radius", 0)
                draw.rounded_rectangle((x, y, x + w - 1, y + h - 1), radius=radius, fill=colour)
                if radius and args.assets and element["ShapeFileName"] not in shapes:
                    # Supersample edges for the higher-resolution native window.
                    shape = Image.new("RGBA", (w * 3, h * 3))
                    ImageDraw.Draw(shape).rounded_rectangle((0, 0, w * 3 - 1, h * 3 - 1), radius=radius * 3, fill=colour)
                    shape.save(args.assets / element["ShapeFileName"], optimize=True)
                    shapes.add(element["ShapeFileName"])
                continue
            font = ImageFont.truetype(str(font_path), round(element["PointSize"] * 4 / 3))
            lines = [element["Text"]] if element.get("SingleLine", False) else wrapped(element["Text"], font, w)
            # Measure the selected font instead of assuming a line-height
            # ratio. Desktop font metrics still do not emulate the TV.
            line_height = sum(font.getmetrics())
            maximum = max(1, h // line_height)
            overflow = len(lines) > maximum or any(font.getlength(line) > w for line in lines)
            if overflow or line_height > h:
                clipped.append(element["Id"])
            if overflow:
                lines = lines[:maximum]
                while lines[-1] and font.getlength(lines[-1] + "…") > w:
                    lines[-1] = lines[-1][:-1]
                lines[-1] += "…"
            top = y + (h - len(lines) * line_height) / 2
            for line in lines:
                left = x + w - font.getlength(line) if element["Right"] else x
                draw.text((left, top), line, font=font, fill=colour, anchor="lt")
                top += line_height
        image.save(path.with_suffix(".png"))
        print(path.stem + (": ellipsis in " + ", ".join(clipped) if clipped else ": fits"))


if __name__ == "__main__":
    main()
