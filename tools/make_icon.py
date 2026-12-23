"""Generate the Patchbay application icon (.ico) deterministically using Pillow.

The motif is a dark rounded patch bay with two unconnected dim ports and one bright
amber patch cable linking the upper-left port to the lower-right port.
"""
from __future__ import annotations

import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parents[1]
SIZE = 1024
ICO_SIZES = [(256, 256), (128, 128), (96, 96), (64, 64), (48, 48), (32, 32), (24, 24), (16, 16)]


def lerp(a: tuple[int, int, int], b: tuple[int, int, int], t: float) -> tuple[int, int, int]:
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))


def cubic(p0, p1, p2, p3, steps=120):
    points = []
    for i in range(steps + 1):
        t = i / steps
        u = 1 - t
        x = u**3 * p0[0] + 3 * u * u * t * p1[0] + 3 * u * t * t * p2[0] + t**3 * p3[0]
        y = u**3 * p0[1] + 3 * u * u * t * p1[1] + 3 * u * t * t * p2[1] + t**3 * p3[1]
        points.append((x, y))
    return points


def draw_cable(draw: ImageDraw.ImageDraw, points, width: int, color):
    """Draw a smooth constant-width ribbon polygon with round end caps."""
    half = width / 2
    left, right = [], []
    for i, (x, y) in enumerate(points):
        before = points[max(0, i - 1)]
        after = points[min(len(points) - 1, i + 1)]
        dx, dy = after[0] - before[0], after[1] - before[1]
        length = math.hypot(dx, dy) or 1.0
        nx, ny = -dy / length, dx / length
        left.append((x + nx * half, y + ny * half))
        right.append((x - nx * half, y - ny * half))
    draw.polygon(left + right[::-1], fill=color)
    radius = width / 2
    for x, y in (points[0], points[-1]):
        draw.ellipse((x - radius, y - radius, x + radius, y + radius), fill=color)


def build_master() -> Image.Image:
    # Rounded navy-to-deep-teal background with a vertical gradient.
    gradient = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    gd = ImageDraw.Draw(gradient)
    top, bottom = (13, 23, 43), (8, 78, 112)
    for y in range(SIZE):
        gd.line((0, y, SIZE, y), fill=(*lerp(top, bottom, y / (SIZE - 1)), 255))

    mask = Image.new("L", (SIZE, SIZE), 0)
    ImageDraw.Draw(mask).rounded_rectangle((40, 40, SIZE - 40, SIZE - 40), radius=210, fill=255)
    image = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    image.alpha_composite(Image.composite(gradient, Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0)), mask))

    overlay = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    od = ImageDraw.Draw(overlay)
    # Inner rim and subtle top sheen.
    od.rounded_rectangle((50, 50, SIZE - 50, SIZE - 50), radius=200, outline=(142, 225, 255, 38), width=8)
    od.rounded_rectangle((82, 82, SIZE - 82, SIZE - 82), radius=172, outline=(255, 255, 255, 14), width=4)

    # Four patch-bay sockets: three dim ones and the bright patched pair.
    socket_positions = [(292, 292), (732, 292), (292, 732), (732, 732)]
    for index, (x, y) in enumerate(socket_positions):
        active = index in (0, 3)
        outer = (86, 116, 146, 255) if not active else (255, 196, 61, 255)
        if not active:
            od.ellipse((x - 112, y - 112, x + 112, y + 112), fill=(12, 25, 43, 255))
            od.ellipse((x - 100, y - 100, x + 100, y + 100), outline=outer, width=26)
            od.ellipse((x - 56, y - 56, x + 56, y + 56), fill=(6, 15, 29, 255), outline=(36, 59, 82, 255), width=8)
        else:
            od.ellipse((x - 116, y - 116, x + 116, y + 116), fill=(10, 22, 38, 255))
            od.ellipse((x - 104, y - 104, x + 104, y + 104), outline=outer, width=30)
            od.ellipse((x - 62, y - 62, x + 62, y + 62), fill=(31, 41, 59, 255), outline=(255, 222, 128, 255), width=10)

    image.alpha_composite(overlay)

    # Amber patch cable from the upper-left socket to the lower-right socket.
    cable_points = cubic((292, 292), (292, 606), (732, 418), (732, 732))
    shadow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    draw_cable(ImageDraw.Draw(shadow), cable_points, 126, (3, 10, 22, 190))
    shadow = shadow.filter(ImageFilter.GaussianBlur(18))
    image.alpha_composite(shadow)

    cable = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    cd = ImageDraw.Draw(cable)
    draw_cable(cd, cable_points, 112, (8, 20, 36, 255))
    draw_cable(cd, cable_points, 84, (255, 169, 24, 255))
    # Warm highlight riding on the upper inside edge of the cable.
    highlight_points = cubic((292, 276), (292, 590), (732, 402), (732, 716))
    draw_cable(cd, highlight_points, 24, (255, 227, 142, 235))

    # Plug boots on the two gold sockets.
    for x, y in ((292, 292), (732, 732)):
        cd.ellipse((x - 70, y - 70, x + 70, y + 70), fill=(20, 34, 52, 255), outline=(255, 214, 102, 255), width=16)
        cd.ellipse((x - 32, y - 32, x + 32, y + 32), fill=(255, 186, 48, 255))

    image.alpha_composite(cable)
    return image


def main() -> None:
    master = build_master()
    png_paths = [
        ROOT / "tools" / "Patchbay.Launcher" / "Resources" / "Patchbay.png",
        ROOT / "src" / "Patchbay.Host.Desktop" / "Resources" / "Patchbay.png",
        ROOT / "src" / "Patchbay.Host.Cli" / "Resources" / "Patchbay.png",
    ]
    ico_paths = [
        ROOT / "tools" / "Patchbay.Launcher" / "Resources" / "Patchbay.ico",
        ROOT / "src" / "Patchbay.Host.Desktop" / "Resources" / "Patchbay.ico",
        ROOT / "src" / "Patchbay.Host.Cli" / "Resources" / "Patchbay.ico",
    ]
    preview = master.resize((256, 256), Image.Resampling.LANCZOS)
    for path in png_paths:
        path.parent.mkdir(parents=True, exist_ok=True)
        preview.save(path, format="PNG")
    for path in ico_paths:
        path.parent.mkdir(parents=True, exist_ok=True)
        master.save(path, format="ICO", sizes=ICO_SIZES)
        print(f"wrote {path.relative_to(ROOT)} ({path.stat().st_size} bytes)")
    # Also write a 512 px preview for documentation/checks if requested.
    if __import__("sys").argv[1:]:
        master.resize((512, 512), Image.Resampling.LANCZOS).save(__import__("sys").argv[1], format="PNG")


if __name__ == "__main__":
    main()
