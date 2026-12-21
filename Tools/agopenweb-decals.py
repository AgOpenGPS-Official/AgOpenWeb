#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2024-2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""Writes AgOpenWeb where AgOpenGPS was on the side pictures of the vehicles.

    python3 Tools/agopenweb-decals.py [out_dir]

The vehicles drawn in the setup pages and the steer wizard came from AgOpenGPS with "AgOpenGPS" in white on a black
decal on the bonnet (seen 21 Dec 2026). For each picture below, its decal (the
largest black piece in the box given, in the picture's own pixels) keeps its own outline: its old letters are painted
out in its black (their parts over its edge filled from the body round them) and AgOpenWeb is written on it in white,
at its slant, 70 % of its height. The model's name under it (T502,
H502) is left. Run once on the pictures from AgOpenGPS: run again it writes AgOpenWeb over AgOpenWeb.
out_dir defaults to the web client's icons folder; the pictures are read from there.
"""
import math
import os
import sys

import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy import ndimage
from scipy.spatial import ConvexHull

FONT = "/usr/share/fonts/truetype/freefont/FreeSansBold.ttf"
WORD = "AgOpenWeb"

# picture: the box round its decal's word (x0, y0, x1, y1), found by eye and by the white-on-black search
DECALS = {
    "AntennaTractorTop.png": (210, 106, 290, 132),
    "AntennaHarvesterTop.png": (88, 80, 172, 99),
    "ToolHitch3ptFront.png": (328, 148, 440, 186),
    "ToolHitch3ptRear.png": (546, 153, 658, 190),
    "VehicleHitch3ptFront.png": (328, 148, 440, 186),
    "VehicleHitch3ptRear.png": (546, 153, 658, 190),
}


def inpaint(region, holes, alpha_ok):
    """Fills the hole pixels from their known neighbours, ring by ring (the body round an old letter over the decal)."""
    known = ~holes & alpha_ok
    rgb = region[..., :3]
    todo = holes.copy()
    for _ in range(12):
        if not todo.any():
            break
        acc = np.zeros(rgb.shape)
        cnt = np.zeros(holes.shape)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                if dx == 0 and dy == 0:
                    continue
                sk = np.roll(np.roll(known, dy, 0), dx, 1)
                sv = np.roll(np.roll(rgb, dy, 0), dx, 1)
                acc += sv * sk[..., None]
                cnt += sk
        ring = todo & (cnt > 0)
        rgb[ring] = acc[ring] / cnt[ring][:, None]
        known |= ring
        todo &= ~ring


def redo(img, box, k=8):
    """The decal in the box kept to its own outline, its old letters painted out, AgOpenWeb in white on it."""
    a = np.array(img).astype(float)
    x0, y0, x1, y1 = box
    region = a[y0:y1, x0:x1]
    lum = region[..., :3].mean(axis=2)
    opaque = region[..., 3] > 200
    black = (lum < 70) & opaque
    # the old letters: white with the decal's black close on both sides, along the row
    white = (lum > 225) & opaque
    left = np.zeros_like(black)
    right = np.zeros_like(black)
    for d in range(1, 5):
        left[:, d:] |= black[:, :-d]
        right[:, :-d] |= black[:, d:]
    core = white & left & right
    if core.sum() < 10:
        raise SystemExit(f"no decal in {box}")
    # the decal: every black piece the letters touch (not the model's name or the bar code beside it)
    lab, n = ndimage.label(black)
    touched = np.unique(lab[ndimage.binary_dilation(core, iterations=2) & black])
    piece = np.isin(lab, touched[touched > 0]) | core
    # its outline: the convex hull of its black (a decal is a straight band; the letters break its black up)
    py, px = np.nonzero(piece)
    hull = ConvexHull(np.column_stack([px, py]))
    h, w = lum.shape
    hull_img = Image.new("L", (w * k, h * k), 0)
    ImageDraw.Draw(hull_img).polygon([((px[i] + 0.5) * k, (py[i] + 0.5) * k) for i in hull.vertices], fill=255)
    shape = (np.array(hull_img.resize((w, h), Image.LANCZOS)) > 127) & opaque
    near = ndimage.binary_dilation(shape, iterations=4)
    letters = ndimage.binary_dilation((lum > 170) & opaque & near, iterations=2) & near & opaque
    decal_colour = np.median(region[piece & black][:, :3], axis=0)
    white = letters & (lum > 235)
    ink_colour = region[white][:, :3].max(axis=0) if white.any() else np.array([255.0, 255.0, 255.0])
    # paint the decal over its letters, in its own outline; the letters' parts over its edge become the body again
    inside = ndimage.binary_erosion(shape, iterations=1)
    region[inside | (shape & letters), :3] = decal_colour
    outside = letters & ~shape
    inpaint(region, outside, opaque)
    # the decal's slant and its length and height along it
    ys, xs = np.nonzero(shape)
    cx, cy = xs.mean(), ys.mean()
    vals, vecs = np.linalg.eigh(np.cov(np.vstack([xs - cx, ys - cy])))
    vx, vy = vecs[:, np.argmax(vals)]
    if vx < 0:
        vx, vy = -vx, -vy
    ang = math.atan2(vy, vx)
    ca, sa = math.cos(ang), math.sin(ang)
    u = (xs - cx) * ca + (ys - cy) * sa
    v = -(xs - cx) * sa + (ys - cy) * ca
    # the band's height where the word goes: the middle 80 % of its length
    um0, um1 = np.percentile(u, 10), np.percentile(u, 90)
    mid = (u > um0) & (u < um1)
    v0, v1 = np.percentile(v[mid], 3), np.percentile(v[mid], 97)
    u0, u1 = u.min(), u.max()
    bw, bh = u1 - u0, v1 - v0
    # the word: 70 % of the band's height, no wider than 88 % of it, its own shape, kept inside the decal
    font = ImageFont.truetype(FONT, 200)
    probe = Image.new("L", (2200, 400), 0)
    ImageDraw.Draw(probe).text((20, 20), WORD, font=font, fill=255)
    ink = probe.crop(probe.getbbox())
    scale = min(bh * 0.70 / ink.height, bw * 0.88 / ink.width)
    word = Image.new("L", (w * k, h * k), 0)
    wi = ink.resize((max(1, round(ink.width * scale * k)), max(1, round(ink.height * scale * k))), Image.LANCZOS)
    wi = wi.rotate(-math.degrees(ang), resample=Image.BICUBIC, expand=True)
    mu, mv = (u0 + u1) / 2, (v0 + v1) / 2
    ccx, ccy = cx + mu * ca - mv * sa, cy + mu * sa + mv * ca
    word.paste(wi, (round((ccx + 0.5) * k - wi.width / 2), round((ccy + 0.5) * k - wi.height / 2)))
    word = np.array(word.resize((w, h), Image.LANCZOS)).astype(float) / 255
    word *= ndimage.binary_erosion(shape, iterations=1)
    for c in range(3):
        region[..., c] = region[..., c] * (1 - word) + ink_colour[c] * word
    a[y0:y1, x0:x1] = region
    return Image.fromarray(np.clip(a, 0, 255).astype(np.uint8), "RGBA"), math.degrees(ang), (bw, bh)


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    icons = os.path.join(here, "..", "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "icons")
    out = sys.argv[1] if len(sys.argv) > 1 else icons
    os.makedirs(out, exist_ok=True)
    for name, box in DECALS.items():
        img = Image.open(os.path.join(icons, name)).convert("RGBA")
        new, ang, size = redo(img, box)
        new.save(os.path.join(out, name), optimize=True)
        print(f"{name}: slant {ang:.1f} deg, word {size[0]:.0f} x {size[1]:.0f} px")


if __name__ == "__main__":
    main()
