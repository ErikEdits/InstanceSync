"""Draws the InstanceSync icon (app.ico + logo.png). Run: py -3 tools/make_icon.py"""
import math
import os
import sys

from PIL import Image, ImageDraw

OUT = os.path.join(os.path.dirname(__file__), "..", "src", "InstanceSync.App")
S = 1024  # draw big, scale down


def arrow_arc(draw, cx, cy, r, start, end, width, color):
    draw.arc([cx - r, cy - r, cx + r, cy + r], start=start, end=end, fill=color, width=width)
    # arrow head at the end angle
    a = math.radians(end)
    tip_r = r
    px, py = cx + tip_r * math.cos(a), cy + tip_r * math.sin(a)
    tangent = a + math.pi / 2  # direction of travel (clockwise in screen coords)
    size = width * 1.35
    left = (px + size * math.cos(a), py + size * math.sin(a))
    right = (px - size * math.cos(a), py - size * math.sin(a))
    tip = (px + size * 1.25 * math.cos(tangent), py + size * 1.25 * math.sin(tangent))
    draw.polygon([left, right, tip], fill=color)


def make():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    pad = 40
    # rounded square: grass top, dirt bottom (pixel-ish block)
    d.rounded_rectangle([pad, pad, S - pad, S - pad], radius=190, fill=(124, 86, 56, 255))
    grass = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    gd = ImageDraw.Draw(grass)
    gd.rounded_rectangle([pad, pad, S - pad, S - pad], radius=190, fill=(91, 196, 110, 255))
    mask = Image.new("L", (S, S), 0)
    md = ImageDraw.Draw(mask)
    md.rectangle([0, 0, S, int(S * 0.42)], fill=255)
    # jagged grass edge
    step = 64
    for x in range(0, S, step):
        h = int(S * 0.42) + (48 if (x // step) % 2 == 0 else 0)
        md.rectangle([x, 0, x + step, h], fill=255)
    img.paste(grass, (0, 0), Image.composite(grass, Image.new("RGBA", (S, S)), mask).split()[3])
    # dirt specks
    for (x, y) in [(260, 700), (700, 640), (520, 820), (330, 860), (780, 840), (600, 560)]:
        d.rectangle([x, y, x + 56, y + 56], fill=(98, 67, 43, 255))
    # dark disc behind arrows
    c = S // 2
    d.ellipse([c - 300, c - 300, c + 300, c + 300], fill=(18, 22, 27, 235))
    white = (240, 245, 242, 255)
    arrow_arc(d, c, c, 190, 200, 340, 56, white)
    arrow_arc(d, c, c, 190, 20, 160, 56, white)
    return img


def main():
    img = make()
    os.makedirs(OUT, exist_ok=True)
    img.resize((256, 256), Image.LANCZOS).save(os.path.join(OUT, "logo.png"))
    sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
    img.resize((256, 256), Image.LANCZOS).save(os.path.join(OUT, "app.ico"), sizes=sizes)
    print("icon written to", os.path.abspath(OUT))


if __name__ == "__main__":
    sys.exit(main())
