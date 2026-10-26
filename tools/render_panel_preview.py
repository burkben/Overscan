#!/usr/bin/env python3
"""Render shared panel layout JSON with Pillow. A layout check, not a Tizen emulator."""
import argparse
import json
import re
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


RESOURCE_DIR = Path(__file__).resolve().parents[1] / "tv/ui/res/panel"
FONT_FAMILIES = {"Display": "Sora", "Body": "InstrumentSans", "Mono": "JetBrainsMono"}
FONT_WEIGHTS = {400: "Regular", 500: "Medium", 600: "SemiBold"}


def colour(value):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?", value):
        raise ValueError("Panel colors must be RRGGBB or RRGGBBAA.")
    channels = tuple(int(value[i:i + 2], 16) for i in range(0, len(value), 2))
    return channels if len(channels) == 4 else channels + (255,)


def font_file(element, fallback, fonts=None):
    family = element.get("Font", 0)
    if isinstance(family, int):
        family = ("System", "Display", "Body", "Mono")[family]
    if fonts and family in FONT_FAMILIES:
        # Static upstream filenames, with optional spaces/hyphens in the family.
        wanted = FONT_FAMILIES[family] + FONT_WEIGHTS[element.get("Weight", 400)]
        for candidate in sorted(fonts.rglob("*.ttf")):
            if re.sub(r"[ -]", "", candidate.stem).lower() == wanted.lower():
                return candidate
    return fallback


def stretch_image(source, size, border):
    left, right, bottom, top = (border.get(k, 0) for k in ("Left", "Right", "Bottom", "Top"))
    if not any((left, right, bottom, top)):
        return source.resize(size, Image.Resampling.LANCZOS)
    w, h = source.size
    dw, dh = size
    if min(left, right, top, bottom) < 0 or left + right >= w or top + bottom >= h:
        raise ValueError("Image borders must leave a centre region in the source image.")
    # NPatch corners keep their source pixel size; small destinations contract
    # opposing borders proportionally so that they cannot overlap.
    dx = min(1, dw / max(1, left + right))
    dy = min(1, dh / max(1, top + bottom))
    sx, sy = (0, left, w - right, w), (0, top, h - bottom, h)
    tx = (0, round(left * dx), dw - round(right * dx), dw)
    ty = (0, round(top * dy), dh - round(bottom * dy), dh)
    result = Image.new("RGBA", size)
    for row in range(3):
        for column in range(3):
            target_size = (tx[column + 1] - tx[column], ty[row + 1] - ty[row])
            if min(target_size) > 0 and sx[column + 1] > sx[column] and sy[row + 1] > sy[row]:
                patch = source.crop((sx[column], sy[row], sx[column + 1], sy[row + 1]))
                result.paste(patch.resize(target_size, Image.Resampling.LANCZOS), (tx[column], ty[row]))
    return result


def image_element(element, resources):
    asset = element["Asset"]
    if not asset or asset in (".", "..") or any(c in asset for c in "/\\:"):
        raise ValueError("Panel assets must be file names.")
    with Image.open(resources / asset) as source:
        image = stretch_image(source.convert("RGBA"), (element["Width"], element["Height"]), element.get("Border", {}))
    tint = colour(element.get("Tint") or "FFFFFF")
    opacity = element.get("Opacity", 1)
    factors = tuple(c / 255 for c in tint[:3]) + (tint[3] / 255 * opacity,)
    return Image.merge("RGBA", tuple(channel.point(lambda value, f=factor: round(value * f))
                                     for channel, factor in zip(image.split(), factors)))


def render_scene(scene, font_path, fonts=None, resources=RESOURCE_DIR, assets=None, shapes=None):
    image = Image.new("RGB", (scene["width"], scene["height"]), colour(scene["background"])[:3])
    clipped = []
    shapes = shapes if shapes is not None else set()
    for element in scene["elements"]:
        x, y, w, h = (element[k] for k in ("X", "Y", "Width", "Height"))
        kind = element.get("Kind", "Text" if element.get("Text") is not None else "Rect")
        if isinstance(kind, int):
            kind = ("Rect", "Text", "Image")[kind]
        opacity = element.get("Opacity", 1)
        if not 0 <= opacity <= 1:
            raise ValueError("Element opacity must be between zero and one.")
        if kind == "Image":
            layer = Image.new("RGBA", image.size)
            layer.paste(image_element(element, resources), (x, y))
            image = Image.alpha_composite(image.convert("RGBA"), layer).convert("RGB")
            continue
        rgba = colour(element["Colour"])
        fill = rgba[:3] + (round(rgba[3] * opacity),)
        # Keep the original opaque RGB drawing path exactly, including text AA.
        layer = image if fill[3] == 255 else Image.new("RGBA", image.size)
        draw = ImageDraw.Draw(layer)
        if kind == "Rect":
            radius = element.get("Radius", 0)
            draw.rounded_rectangle((x, y, x + w - 1, y + h - 1), radius=radius, fill=fill)
            if radius and assets and element["ShapeFileName"] not in shapes:
                shape = Image.new("RGBA", (w * 3, h * 3))
                ImageDraw.Draw(shape).rounded_rectangle((0, 0, w * 3 - 1, h * 3 - 1), radius=radius * 3, fill=rgba)
                shape.save(assets / element["ShapeFileName"], optimize=True)
                shapes.add(element["ShapeFileName"])
        elif kind == "Text":
            font = ImageFont.truetype(str(font_file(element, font_path, fonts)), round(element["PointSize"] * 4 / 3))
            lines = [element["Text"]] if element.get("SingleLine", False) else wrapped(element["Text"], font, w)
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
                draw.text((left, top), line, font=font, fill=fill, anchor="lt")
                top += line_height
        else:
            raise ValueError("Unknown panel element kind: " + str(kind))
        if layer is not image:
            image = Image.alpha_composite(image.convert("RGBA"), layer).convert("RGB")
    return image, clipped


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--font", type=Path, help="System font / fallback TTF or TTC")
    parser.add_argument("--fonts", type=Path, help="Directory containing static Sora, Instrument Sans and JetBrains Mono TTFs")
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
        image, clipped = render_scene(scene, font_path, args.fonts, assets=args.assets, shapes=shapes)
        image.save(path.with_suffix(".png"))
        print(path.stem + (": ellipsis in " + ", ".join(clipped) if clipped else ": fits"))


if __name__ == "__main__":
    main()
