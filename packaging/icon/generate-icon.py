#!/usr/bin/env python3
"""Generate the FocusPlus application icon, deterministically, with Pillow.

Mark: emerald (#0F6B5C) rounded square, off-white (#F6F5F1) clockwise clock
ring with an arrowhead, off-white hands and an ochre (#B4761F) centre dot.
No text, flat geometry, rendered at 4x and downsampled for clean edges.

Outputs (relative to the repository root, resolved from this file):
  src/FocusPlus.Desktop/Assets/focusplus.png       512x512
  src/FocusPlus.Desktop/Assets/focusplus.ico       16/24/32/48/64/128/256
  packaging/icon/focusplus-256.png                 256x256
  packaging/icon/focusplus-1024.png                1024x1024 master
"""

from __future__ import annotations

import math
import os
from pathlib import Path

from PIL import Image, ImageDraw

EMERALD = (15, 107, 92, 255)       # #0F6B5C
EMERALD_EDGE = (26, 132, 114, 255)  # subtle inner rim
OFFWHITE = (246, 245, 241, 255)    # #F6F5F1
OCHRE = (180, 118, 31, 255)        # #B4761F

MASTER = 1024
SS = 4  # supersampling factor
ICON_SIZES = (16, 24, 32, 48, 64, 128, 256)


def _pt(cx: float, cy: float, radius: float, angle_deg: float) -> tuple[float, float]:
    """Point on a circle; angles are clockwise from 3 o'clock (Pillow convention)."""
    a = math.radians(angle_deg)
    return (cx + radius * math.cos(a), cy + radius * math.sin(a))


def _rounded_line(draw: ImageDraw.ImageDraw, p1, p2, width: float, fill) -> None:
    draw.line([p1, p2], fill=fill, width=int(round(width)))
    r = width / 2.0
    for (x, y) in (p1, p2):
        draw.ellipse([x - r, y - r, x + r, y + r], fill=fill)


def render(size: int) -> Image.Image:
    """Render the mark at `size` px (square) with 4x supersampling."""
    s = size * SS
    u = s / 1024.0  # one design unit
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # Rounded square body, slightly inset so corners stay transparent.
    inset = 6 * u
    radius = 232 * u
    d.rounded_rectangle(
        [inset, inset, s - inset, s - inset],
        radius=radius,
        fill=EMERALD,
    )
    # Faint inner rim for depth at large sizes.
    rim = 7 * u
    d.rounded_rectangle(
        [inset + rim, inset + rim, s - inset - rim, s - inset - rim],
        radius=radius - rim,
        outline=EMERALD_EDGE,
        width=max(1, int(round(5 * u))),
    )

    cx = cy = s / 2.0
    ring_r = 286 * u
    ring_w = 58 * u

    # Clock ring: 330 degrees of arc, leaving a gap at the top-right for the
    # clockwise arrowhead.
    d.arc(
        [cx - ring_r, cy - ring_r, cx + ring_r, cy + ring_r],
        start=331,
        end=299,
        fill=OFFWHITE,
        width=int(round(ring_w)),
    )

    # Clockwise arrowhead at the leading end of the ring (~2 o'clock).
    tip = _pt(cx, cy, ring_r, 303)
    half = ring_w * 0.98
    base_a = _pt(cx, cy, ring_r - half, 286)
    base_b = _pt(cx, cy, ring_r + half, 286)
    d.polygon([tip, base_a, base_b], fill=OFFWHITE)

    # Hands: minute at 12, hour at 4 o'clock. Drawn under the centre dot.
    hand_w = 34 * u
    _rounded_line(d, (cx, cy), _pt(cx, cy, 196 * u, 270), hand_w, OFFWHITE)
    _rounded_line(d, (cx, cy), _pt(cx, cy, 132 * u, 52), hand_w, OFFWHITE)

    # Ochre centre dot.
    dot_r = 52 * u
    d.ellipse([cx - dot_r, cy - dot_r, cx + dot_r, cy + dot_r], fill=OCHRE)

    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    root = Path(__file__).resolve().parents[2]
    assets = root / "src" / "FocusPlus.Desktop" / "Assets"
    icon_dir = root / "packaging" / "icon"
    assets.mkdir(parents=True, exist_ok=True)
    icon_dir.mkdir(parents=True, exist_ok=True)

    master = render(MASTER)
    master.save(icon_dir / "focusplus-1024.png", format="PNG")

    png512 = render(512)
    png512.save(assets / "focusplus.png", format="PNG", optimize=True)

    png256 = render(256)
    png256.save(icon_dir / "focusplus-256.png", format="PNG", optimize=True)

    # Multi-size .ico. Pillow resamples the 1024 master with LANCZOS per size.
    master.save(
        assets / "focusplus.ico",
        format="ICO",
        sizes=[(sz, sz) for sz in ICON_SIZES],
    )

    for path in (
        assets / "focusplus.png",
        assets / "focusplus.ico",
        icon_dir / "focusplus-256.png",
        icon_dir / "focusplus-1024.png",
    ):
        print(f"{path}  {os.path.getsize(path)} bytes")


if __name__ == "__main__":
    main()
