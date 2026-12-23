"""Draws the app icon: the island on a colourful screen, with a spark for the AI and a light that says ready.
Usage: py tools/make-icon.py [preview.png]   (needs Pillow)"""
import math, sys
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw, ImageFilter

def rounded(size, box, r):
    m = Image.new("L", (size, size), 0)
    ImageDraw.Draw(m).rounded_rectangle(box, r, fill=255)
    return m

def draw(px):
    k = 8 if px <= 64 else 4                      # drawn larger, then made smaller
    s = px * k
    small = px <= 32
    pad = s * (0.02 if small else 0.045)
    tile = rounded(s, (pad, pad, s - pad, s - pad), s * 0.225)
    # Wallpaper: blue to violet to warm, like a sky
    stops = [(0.0, (56, 132, 255)), (0.55, (122, 92, 246)), (1.0, (255, 128, 120))]
    grad = Image.new("RGB", (64, 64))
    for y in range(64):
        for x in range(64):
            t = (x * 0.45 + y) / (63 * 1.45)
            for (a, ca), (b, cb) in zip(stops, stops[1:]):
                if t <= b:
                    f = (t - a) / (b - a)
                    grad.putpixel((x, y), tuple(round(p + (q - p) * f) for p, q in zip(ca, cb)))
                    break
    img = grad.resize((s, s), Image.BICUBIC).convert("RGBA")
    w, h = (0.84, 0.42) if small else (0.74, 0.33)
    left, right, y0, y1 = s * (0.5 - w / 2), s * (0.5 + w / 2), s * (0.5 - h / 2), s * (0.5 + h / 2)
    island = rounded(s, (left, y0, right, y1), (y1 - y0) / 2)
    if not small:
        # Rings around it, as if it had just landed on water
        for grow, light in ((0.055, 46), (0.115, 24)):
            g = s * grow
            ring = rounded(s, (left - g, y0 - g, right + g, y1 + g), (y1 - y0) / 2 + g)
            img.paste((255, 255, 255), (0, 0, s, s), ring.point(lambda v, l=light: v * l // 255))
        shade = ImageChops.offset(island, 0, round(s * 0.02)).filter(ImageFilter.GaussianBlur(s * 0.025)).point(lambda v: v * 0.4)
        img.paste((20, 10, 50), (0, 0, s, s), shade)
    img.paste((10, 10, 13), (0, 0, s, s), island)
    # The spark: a star with four curved points
    cy, cx, r = (y0 + y1) / 2, left + (y1 - y0) * 0.56, (y1 - y0) * (0.36 if small else 0.31)
    star = []
    for i in range(240):
        t = 2 * math.pi * i / 240
        star.append((cx + r * math.copysign(abs(math.cos(t)) ** 2.6, math.cos(t)), cy + r * math.copysign(abs(math.sin(t)) ** 2.6, math.sin(t))))
    ImageDraw.Draw(img).polygon(star, fill=(255, 255, 255))
    d, cx = (y1 - y0) * (0.17 if small else 0.125), right - (y1 - y0) * 0.54
    ImageDraw.Draw(img).ellipse((cx - d, cy - d, cx + d, cy + d), fill=(48, 209, 88))
    img.putalpha(tile)
    return img.resize((px, px), Image.LANCZOS)

sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
images = [draw(p) for p in sizes]
out = Path(__file__).parent.parent / "src" / "DynamicIsland" / "app.ico"
images[-1].save(out, format="ICO", sizes=[(p, p) for p in sizes], append_images=images[:-1])
if len(sys.argv) > 1:
    sheet = Image.new("RGB", (900, 620), (243, 243, 243))
    ImageDraw.Draw(sheet).rectangle((0, 310, 900, 620), fill=(28, 28, 32))
    for y in (25, 335):
        x = 20
        for im in reversed(images):
            sheet.paste(im, (x, y), im); x += im.width + 18
    big = images[0].resize((160, 160), Image.NEAREST); sheet.paste(big, (300, 160), big)
    big = images[3].resize((160, 160), Image.NEAREST); sheet.paste(big, (480, 160), big)
    sheet.save(sys.argv[1])
