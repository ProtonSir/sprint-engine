"""Draws the Sprint Engine logo (a blocky player in full sprint) and writes every file the launcher uses.

Needs Pillow: python branding/make_logo.py
"""
import math
import os
from PIL import Image, ImageChops, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.join(HERE, "..", "pc-bootstrapper")
NEAR, FAR = "near", "far"  # the side of the body towards you, and the far side
# Lit from the top left: each side runs from its first to its second color
LIGHT = {NEAR: ((255, 104, 80), (255, 34, 62)), FAR: ((255, 62, 66), (232, 20, 54))}
GAP = 9


def bar(points, widths):
    """A limb: a thick line with mitred joints, as a polygon."""
    left, right = [], []
    for i, (x, y) in enumerate(points):
        normals = []
        for a, b in ((i - 1, i), (i, i + 1)):
            if a >= 0 and b < len(points):
                dx, dy = points[b][0] - points[a][0], points[b][1] - points[a][1]
                size = math.hypot(dx, dy)
                normals.append((-dy / size, dx / size))
        nx, ny = sum(n[0] for n in normals), sum(n[1] for n in normals)
        size = math.hypot(nx, ny)
        nx, ny = nx / size, ny / size
        reach = widths[i] / 2 / max(.62, nx * normals[0][0] + ny * normals[0][1])
        left.append((x + nx * reach, y + ny * reach))
        right.append((x - nx * reach, y - ny * reach))
    return left + right[::-1]


def square(cx, cy, size, degrees):
    c, s, h = math.cos(math.radians(degrees)), math.sin(math.radians(degrees)), size / 2
    return [(cx + x * c - y * s, cy + x * s + y * c) for x, y in ((-h, -h), (h, -h), (h, h), (-h, h))]


def streak(x0, x1, y, height):
    k = height * .35
    return [(x0 + k, y - height / 2), (x1 + k, y - height / 2), (x1 - k, y + height / 2), (x0 - k, y + height / 2)]


def rounded(points, radius):
    """Each corner as start, control point and end of a quadratic curve."""
    out = []
    for i, c in enumerate(points):
        p, q = points[i - 1], points[(i + 1) % len(points)]
        a, b = math.dist(p, c), math.dist(q, c)
        r = min(radius, a * .48, b * .48)
        out.append(((c[0] + (p[0] - c[0]) * r / a, c[1] + (p[1] - c[1]) * r / a), c,
                    (c[0] + (q[0] - c[0]) * r / b, c[1] + (q[1] - c[1]) * r / b)))
    return out


STREAKS = [(rounded(streak(40, 228, 82, 36), 7), NEAR), (rounded(streak(-26, 88, 158, 32), 7), FAR)]


def runner(extra=0):
    """(shape, color) from back to front; no color cuts the shape out, so the gap is really see-through."""
    e, g = extra, 2 * GAP
    return [
        (rounded(bar([(318, 184), (420, 248), (498, 164)], [56 + e, 56 + e, 53 + e]), 10), FAR),
        (rounded(bar([(228, 325), (146, 406), (14, 372)], [78 + e, 72 + e, 58 + e]), 10), FAR),
        (rounded(bar([(346, 124), (229, 315)], [104 + e + g, 96 + e + g]), 10), None),
        (rounded(bar([(186, 319), (372, 334)], [84 + e + g, 76 + e + g]), 10), None),
        (rounded(bar([(334, 142), (235, 305)], [104 + e, 96 + e]), 10), NEAR),
        (rounded(bar([(196, 319), (372, 334), (338, 458), (424, 470)], [80 + e, 76 + e, 62 + e, 48 + e]), 10), NEAR),
        (rounded([(212.5, 250), (195, 279), (195, 330), (240, 330), (240, 250)], 1), NEAR),  # a straight hip
        (rounded(bar([(322, 168), (184, 186), (118, 294)], [70 + e, 62 + e, 56 + e]), 10), NEAR),
        (rounded(square(398, 70, 118 + e, 16), 15), NEAR),
    ]


def curve(corner, steps=12):
    a, c, b = corner
    return [tuple((1 - t) ** 2 * a[k] + 2 * t * (1 - t) * c[k] + t * t * b[k] for k in (0, 1)) for t in (i / steps for i in range(steps + 1))]


def frame(shapes):
    """Scale and shift that make the drawing fill the 512 px square."""
    dots = [p for shape, color in shapes if color for corner in shape for p in curve(corner)]
    x0, x1 = min(p[0] for p in dots), max(p[0] for p in dots)
    y0, y1 = min(p[1] for p in dots), max(p[1] for p in dots)
    k = 508 / max(x1 - x0, y1 - y0)
    return k, (512 - (x1 - x0) * k) / 2 - x0 * k, (512 - (y1 - y0) * k) / 2 - y0 * k


def tone(side, x, y):
    """The color of a side at a point of the 512 px square."""
    a, b = LIGHT[side]
    t = max(0, min(1, (x + y - 140) / 640))
    return tuple(m + (n - m) * t for m, n in zip(a, b))


def draw(shapes, size, fit=None):
    k, ox, oy = fit or frame(shapes)
    n = size * (4 if size > 128 else 16)
    alpha, near = Image.new("L", (n, n)), Image.new("L", (n, n))
    for shape, color in shapes:
        mask = Image.new("L", (n, n))
        ImageDraw.Draw(mask).polygon([((x * k + ox) * n / 512, (y * k + oy) * n / 512) for corner in shape for x, y in curve(corner)], fill=255)
        alpha = ImageChops.lighter(alpha, mask) if color else ImageChops.subtract(alpha, mask)
        near = ImageChops.lighter(near, mask) if color == NEAR else ImageChops.subtract(near, mask)
    # The colors have no black in them at the edge: only the alpha fades out.
    small_alpha, small_near = alpha.resize((size, size), Image.BOX), near.resize((size, size), Image.BOX)
    out = Image.new("RGBA", (size, size))
    for y in range(size):
        for x in range(size):
            a = small_alpha.getpixel((x, y))
            if a:
                t = min(1, small_near.getpixel((x, y)) / a)
                at = (x + .5) * 512 / size, (y + .5) * 512 / size
                out.putpixel((x, y), tuple(round(f + (c - f) * t) for c, f in zip(tone(NEAR, *at), tone(FAR, *at))) + (a,))
    return out


def logo(size):
    """Small icons have no streaks and thicker limbs, so they stay readable in the taskbar."""
    if size >= 64:
        return draw(STREAKS + runner(), size)
    return draw(runner(10 if size <= 24 else 4), size)


def svg(shapes):
    k, ox, oy = frame(shapes)
    body = []
    for i, (shape, color) in enumerate(shapes):
        if not color:
            continue
        path = "".join(("M" if j == 0 else "L") + "{:.1f} {:.1f}Q{:.1f} {:.1f} {:.1f} {:.1f}".format(*[v for p in corner for v in (p[0] * k + ox, p[1] * k + oy)])
                       for j, corner in enumerate(shape)) + "Z"
        cut = color == FAR and shape not in [s for s, _ in STREAKS]
        body.append('<path{} fill="url(#{})" d="{}"/>'.format(' mask="url(#gap)"' if cut else "", color, path))
    holes = "".join('<path d="{}"/>'.format("".join(("M" if j == 0 else "L") + "{:.1f} {:.1f}Q{:.1f} {:.1f} {:.1f} {:.1f}".format(
        *[v for p in corner for v in (p[0] * k + ox, p[1] * k + oy)]) for j, corner in enumerate(shape)) + "Z") for shape, color in shapes if not color)
    light = "".join('<linearGradient id="{}" gradientUnits="userSpaceOnUse" x1="70" y1="70" x2="390" y2="390">'
                    '<stop stop-color="#{:02x}{:02x}{:02x}"/><stop offset="1" stop-color="#{:02x}{:02x}{:02x}"/></linearGradient>'.format(side, *a, *b)
                    for side, (a, b) in LIGHT.items())
    return ('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512">' + light + '<mask id="gap"><path fill="#fff" d="M0 0h512v512H0z"/>'
            + holes + "</mask>" + "".join(body) + "</svg>\n")


if __name__ == "__main__":
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    icons = [logo(s) for s in sizes]
    icons[-1].save(os.path.join(ROOT, "Assets", "app.ico"), sizes=[(s, s) for s in sizes], append_images=icons[:-1])
    logo(512).save(os.path.join(ROOT, "wwwroot", "logo.png"), optimize=True)
    fit = frame(STREAKS + runner())
    draw(runner(), 512, fit).save(os.path.join(ROOT, "Assets", "splash-runner.png"), optimize=True)
    draw(STREAKS, 512, fit).save(os.path.join(ROOT, "Assets", "splash-streaks.png"), optimize=True)
    with open(os.path.join(HERE, "logo.svg"), "w", newline="\n") as f:
        f.write(svg(STREAKS + runner()))
