"""Draws the Sprint Engine logo and writes every file the launcher uses. Needs Pillow: python branding/make_logo.py"""
import os
from PIL import Image, ImageChops, ImageDraw

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "pc-bootstrapper")
SWORD = """
................
............xxx.
...........xwwx.
..........xwwsx.
.........xwwsx..
........xwwsx...
.......xwwsx....
..x...xwwsx.....
.xrx.xwwsx......
.xrrxwwsx.......
..xrrwsx........
...xrrx.........
..xgxrrx........
.xgx.xrrx.......
xygx..xx........
xxx.............
""".split()
COLORS = {"x": (20, 6, 11), "w": (255, 255, 255), "s": (180, 192, 214), "r": (255, 194, 77), "g": (122, 59, 29), "y": (255, 194, 77)}
# Flying pixels: x, y in the 512 px drawing, opacity. SplashForm.cs has the same list.
TRAIL = [(376, 256, .55), (400, 280, .35), (352, 304, .4), (376, 328, .22), (328, 352, .25),
         (232, 88, .5), (208, 112, .35), (184, 88, .22), (160, 136, .25), (424, 328, .14)]


def tile(size):
    n = 1024
    stops = [(0, (255, 106, 124)), (.5, (224, 62, 82)), (1, (142, 22, 40))]
    grad = Image.new("RGB", (1, n))
    for y in range(n):
        t = y / (n - 1)
        (a, ca), (b, cb) = (stops[0], stops[1]) if t < .5 else (stops[1], stops[2])
        k = (t - a) / (b - a)
        grad.putpixel((0, y), tuple(round(p + (q - p) * k) for p, q in zip(ca, cb)))
    pad = round(n * .027) if size > 48 else 0
    face_bottom = n - pad - round(n * .043)
    whole, face = Image.new("L", (n, n)), Image.new("L", (n, n))
    r = round(n * .22)
    ImageDraw.Draw(whole).rounded_rectangle((pad, pad, n - 1 - pad, n - 1 - pad), r, fill=255)
    ImageDraw.Draw(face).rounded_rectangle((pad, pad, n - 1 - pad, face_bottom), r, fill=255)
    out = Image.new("RGBA", (n, n))
    out.paste((94, 12, 27, 255), (0, 0), whole)
    out.paste(grad.resize((n, n)).convert("RGBA"), (0, 0), face)
    if size > 48:
        shine = Image.new("L", (n, n))
        ImageDraw.Draw(shine).ellipse((-n * .55, -n * .75, n * 1.25, n * .42), fill=33)
        shine = ImageChops.multiply(shine, face)
        out = Image.composite(Image.alpha_composite(out, Image.merge("RGBA", (*[Image.new("L", (n, n), 255)] * 3, shine))), out, face)
    return out.resize((size, size), Image.LANCZOS)


def sword(size):
    """Whole pixels at every size, so small icons stay sharp."""
    cell = max(1, round(size * .75 / 16 + .01)) if size != 32 else 2
    off = (size - 16 * cell) // 2
    out = Image.new("RGBA", (size, size))
    d = ImageDraw.Draw(out)
    for y, row in enumerate(SWORD):
        for x, ch in enumerate(row):
            if ch in COLORS:
                d.rectangle((off + x * cell, off + y * cell, off + (x + 1) * cell - 1, off + (y + 1) * cell - 1), fill=COLORS[ch])
    return out


def logo(size):
    out = tile(size)
    if size >= 64:
        k = size / 512
        for x, y, o in TRAIL:
            dot = Image.new("RGBA", (size, size))
            ImageDraw.Draw(dot).rectangle((round(x * k), round(y * k), round((x + 24) * k) - 1, round((y + 24) * k) - 1), fill=(255, 255, 255, round(255 * o)))
            out = Image.alpha_composite(out, dot)
    return Image.alpha_composite(out, sword(size))


if __name__ == "__main__":
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    icons = [logo(s) for s in sizes]
    icons[-1].save(os.path.join(ROOT, "Assets", "app.ico"), sizes=[(s, s) for s in sizes], append_images=icons[:-1])
    logo(512).save(os.path.join(ROOT, "wwwroot", "logo.png"), optimize=True)
    tile(512).save(os.path.join(ROOT, "Assets", "splash-tile.png"), optimize=True)
    sword(512).save(os.path.join(ROOT, "Assets", "splash-sword.png"), optimize=True)
