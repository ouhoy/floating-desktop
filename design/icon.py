"""Draws the app icon: icon.ico for the app and design/logo.svg and logo.png for everything else.

A desktop with the dock lifted off its lower edge, and one app coming out of it.
Every size has its own drawing on whole pixels, because a big picture made small gets blurred edges.
Needs rsvg-convert (brew install librsvg) and Pillow. Run: python3 design/icon.py
"""
import io, math, subprocess
from pathlib import Path
from PIL import Image

HERE = Path(__file__).parent

# size: desktop, dock, the two apps in the dock, the app coming out (x, y, width, height, corner radius)
SIZES = {
    16: ((0, 1, 16, 11, 1.8), (1, 9, 14, 6, 1.5), (3, 11, 2, 2, .3), (7, 11, 2, 2, .3), (10, 7, 4, 4, .8)),
    20: ((0, 2, 20, 13, 2), (2, 12, 16, 7, 1.8), (4, 14, 3, 3, .5), (8, 14, 3, 3, .5), (12, 9, 5, 5, 1)),
    24: ((0, 2, 24, 16, 2.4), (2, 14, 20, 8, 2), (4, 16, 4, 4, .8), (10, 16, 4, 4, .8), (16, 12, 5, 5, 1)),
    30: ((0, 2, 30, 20, 3), (3, 17, 24, 11, 2.6), (6, 20, 5, 5, 1), (13, 20, 5, 5, 1), (20, 14, 6, 6, 1.2)),
    32: ((0, 3, 32, 21, 3), (3, 19, 26, 11, 2.7), (6, 22, 5, 5, 1), (13, 22, 5, 5, 1), (20, 16, 7, 7, 1.4)),
    36: ((0, 3, 36, 24, 3.4), (3, 21, 30, 12, 3), (6, 24, 6, 6, 1.2), (15, 24, 6, 6, 1.2), (23, 18, 8, 8, 1.6)),
    40: ((0, 3, 40, 27, 3.7), (3, 23, 34, 14, 3.3), (7, 27, 6, 6, 1.3), (17, 27, 6, 6, 1.3), (26, 20, 8, 8, 1.6)),
    48: ((0, 4, 48, 32, 4.5), (4, 28, 40, 16, 4), (8, 32, 8, 8, 1.6), (20, 32, 8, 8, 1.6), (31, 24, 10, 10, 2)),
    60: ((0, 5, 60, 40, 5.6), (5, 35, 50, 20, 5), (10, 40, 10, 10, 2), (25, 40, 10, 10, 2), (39, 30, 12, 12, 2.4)),
    64: ((0, 5, 64, 43, 6), (5, 37, 54, 22, 5.3), (11, 43, 10, 10, 2.1), (27, 43, 10, 10, 2.1), (41, 32, 14, 14, 2.7)),
    72: ((0, 6, 72, 48, 6.8), (6, 42, 60, 24, 6), (12, 48, 12, 12, 2.4), (30, 48, 12, 12, 2.4), (46, 36, 16, 16, 3)),
    80: ((0, 7, 80, 53, 7.5), (7, 47, 66, 26, 6.7), (14, 54, 12, 12, 2.7), (34, 54, 12, 12, 2.7), (52, 40, 16, 16, 3.3)),
    96: ((0, 8, 96, 64, 9), (8, 56, 80, 32, 8), (16, 64, 16, 16, 3.2), (40, 64, 16, 16, 3.2), (62, 48, 20, 20, 4)),
    128: ((0, 11, 128, 85, 12), (11, 75, 106, 42, 10.7), (22, 86, 20, 20, 4.3), (54, 86, 20, 20, 4.3), (83, 64, 26, 26, 5.3)),
    256: ((0, 21, 256, 171, 24), (21, 149, 214, 86, 21.3), (43, 171, 42, 42, 8.5), (107, 171, 42, 42, 8.5), (165, 128, 54, 54, 10.7)),
}
DESKTOP, FOLD, DOCK = ("#2590E4", "#0F57AC", "#123A72"), ("#5AD0FB", "#1C8FE4", "#0A5CB6"), ("#6BE8FF", "#22A5E8")
APP, OPENING, SHADOW = ("#FFFFFF", "#D5E1EC"), ("#FFDC72", "#F8A312"), "#04142E"


def draw(size):
    desktop, dock, *apps, opening = SIZES[size]
    unit, defs, body = size / 48, [], []

    def path(x, y, w, h, r):
        turn = f"a{r},{r} 0 0 1 "
        return f"M{x + r},{y}h{w - 2 * r}{turn}{r},{r}v{h - 2 * r}{turn}{-r},{r}h{2 * r - w}{turn}{-r},{-r}v{2 * r - h}{turn}{r},{-r}z"

    def gradient(colors, x, y, w, h, angle=60):  # steeply to the lower right, as in Microsoft's icons
        dx, dy = math.cos(math.radians(angle)), math.sin(math.radians(angle))
        reach, cx, cy = (w * dx + h * dy) / 2, x + w / 2, y + h / 2
        stops = "".join(f'<stop offset="{i / (len(colors) - 1)}" stop-color="{c}"/>' for i, c in enumerate(colors))
        defs.append(f'<linearGradient id="g{len(defs)}" gradientUnits="userSpaceOnUse" x1="{cx - dx * reach:.2f}" y1="{cy - dy * reach:.2f}" '
                    f'x2="{cx + dx * reach:.2f}" y2="{cy + dy * reach:.2f}">{stops}</linearGradient>')
        return f"url(#g{len(defs) - 1})"

    def clip(outline):
        defs.append(f'<clipPath id="c{len(defs)}"><path d="{outline}"/></clipPath>')
        return f"url(#c{len(defs) - 1})"

    def shape(outline, fill, on=None, depth=1.0):
        """The shadow falls on the layer below only: a wide soft one and a narrow one, nothing outside of the icon."""
        if on:
            soft = [(1.5, .94, .40), (.26, .28, .26)] if size >= 30 else [(.6, .9, .45)]  # blur, distance, strength on the 48 grid
            shadows = ""
            for blur, down, strength in soft:
                defs.append(f'<filter id="f{len(defs)}" x="-50%" y="-60%" width="200%" height="220%"><feGaussianBlur stdDeviation="{blur * unit:.2f}"/></filter>')
                shadows += f'<path d="{outline}" transform="translate(0 {down * unit:.2f})" fill="{SHADOW}" opacity="{strength * depth:.2f}" filter="url(#f{len(defs) - 1})"/>'
            body.append(f'<g clip-path="{clip(on)}">{shadows}</g>')
        body.append(f'<path d="{outline}" fill="{fill}"/>')

    screen, bar = path(*desktop), path(*dock)
    shape(screen, gradient(DESKTOP, *desktop[:4]))
    fold = " ".join(p if p.isalpha() else ",".join(f"{float(v) * unit:.2f}" for v in p.split(","))
                    for p in "M 7,42 C 14,34 20.5,24.5 28,17 C 34.5,10.5 43,8 54,8 L 54,48 Z".split())
    start = len(body)
    shape(fold, gradient(FOLD, *(v * unit for v in (16, 10, 34, 26)), angle=50), on=screen)
    body[start:] = [f'<g clip-path="{clip(screen)}">{"".join(body[start:])}</g>']
    shape(bar, gradient(DOCK, *dock[:4]), on=screen, depth=1.2)
    for app in apps:
        shape(path(*app), gradient(APP, *app[:4]) if size >= 24 else APP[0], on=bar if size >= 24 else None, depth=.6)
    shape(path(*opening), gradient(OPENING, *opening[:4]), on=f"{bar} {screen}")
    return f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 {size} {size}"><defs>{"".join(defs)}</defs>{"".join(body)}</svg>\n'


def picture(size, pixels=None):
    done = subprocess.run(["rsvg-convert", "-w", str(pixels or size), "-h", str(pixels or size)], input=draw(size).encode(), capture_output=True, check=True)
    return Image.open(io.BytesIO(done.stdout)).convert("RGBA")


if __name__ == "__main__":
    pictures = [picture(size) for size in SIZES]
    pictures[-1].save(HERE.parent / "icon.ico", sizes=[p.size for p in pictures], append_images=pictures[:-1])
    (HERE / "logo.svg").write_text(draw(256))
    picture(256, 1024).save(HERE / "logo.png", optimize=True)
    written = Image.open(HERE.parent / "icon.ico")
    for size, drawn in zip(SIZES, pictures):  # every size must be in the file as it was drawn, not scaled from another one
        written.size = (size, size)
        assert written.convert("RGBA").tobytes() == drawn.tobytes(), size
    print("icon.ico:", *SIZES)
