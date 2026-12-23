#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2024-2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""Make the app's icons on Android, macOS, Linux and the web app from the app's picture.

The picture is the iOS app icon (Platforms/AgOpenWeb.iOS/.../appicon-1024.png): the logo on a white
square, which Windows (agopenweb.ico) and iOS show as it is. Android masks its icons to the
launcher's shape and macOS, Linux and a browser show them as they are, so these get the logo cut
out of the white (the white connected to the picture's corners; the white inside the logo is kept):

  Android  Resources/mipmap-<density>/icon.png             48 dp, the logo alone (before Android 8)
           Resources/mipmap-<density>/icon_foreground.png  108 dp, the logo within the 66 dp circle
                                                           every launcher mask keeps (Android 8 on,
                                                           over a white background: icon.xml)
  macOS    Platforms/AgOpenWeb.Desktop/Assets/agopenweb.icns  16 to 1024 px
  Linux    Platforms/AgOpenWeb.Desktop/Assets/agopenweb.png   256 px, the launcher's menu entry
  Web app  wwwroot/icons/appicon-192.png, appicon-512.png       the logo alone ("any")
           wwwroot/icons/appicon-maskable-512.png               on white, within the 40 % circle a
                                                                maskable icon keeps
           wwwroot/icons/apple-touch-icon.png                   180 px, the iOS icon as it is (iOS
                                                                fills a transparent one with black)
  Start    wwwroot/icons/startup-logo.png                       512 px, the whole pin, its point drawn
                                                                on (the square cuts it off): the logo
                                                                every head shows while it starts

Usage: Tools/app-icons.py [--source <1024 px png>]    (needs Pillow and numpy)
"""
import argparse
import os

import numpy as np
from PIL import Image, ImageDraw

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
SOURCE = os.path.join(ROOT, "Platforms", "AgOpenWeb.iOS", "Assets.xcassets", "AppIcon.appiconset", "appicon-1024.png")
ANDROID_RES = os.path.join(ROOT, "Platforms", "AgOpenWeb.Android", "Resources")
ICNS = os.path.join(ROOT, "Platforms", "AgOpenWeb.Desktop", "Assets", "agopenweb.icns")
LINUX_PNG = os.path.join(ROOT, "Platforms", "AgOpenWeb.Desktop", "Assets", "agopenweb.png")
WEB_ICONS = os.path.join(ROOT, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "icons")

DENSITIES = {"mdpi": 1.0, "hdpi": 1.5, "xhdpi": 2.0, "xxhdpi": 3.0, "xxxhdpi": 4.0}
LEGACY_DP, LEGACY_CONTENT_DP = 48, 46     # the logo's larger side within the 48 dp icon
ADAPTIVE_DP, SAFE_RADIUS_DP = 108, 32     # the 66 dp safe circle, a dp to spare
MAC_PX, MAC_CONTENT_PX = 1024, 860        # Apple's grid leaves a margin round the shape
LINUX_PX, PLAIN_SHARE = 256, 0.92         # Linux and the web app's "any": the logo's larger side
MASKABLE_PX, MASKABLE_RADIUS = 512, 0.38  # within the 40 % circle every mask keeps, a little to spare
TOUCH_PX = 180
STARTUP_PX, STARTUP_SHARE = 512, 0.96     # the start-up logo: the whole pin's height within its square
PIN_FIT_ROWS = 240                        # the pin's sides are straight over its last rows: measured there
PIN_RIM_PX = 14                           # the rim along each edge of the pin, kept at its width
PIN_TIP_RADIUS = 14.0                     # the point a little rounded, as a pin's is
PIN_REDRAWN_ROWS = 8                      # the cut's own last rows, drawn again with the point


def cut_out(path):
    """The logo on a transparent background: the white connected to the corners taken away (the
    picture's white is not pure: anything as light as 225 in every channel counts), and its
    anti-aliased edge un-blended from the white (alpha and colour from the pixels inside)."""
    rgb = np.array(Image.open(path).convert("RGB")).astype(np.float64)
    h, w, _ = rgb.shape
    white = Image.fromarray(((rgb.min(axis=2) >= 225) * 255).astype(np.uint8)).copy()  # its own pixels: floodfill writes them
    for seed in ((0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1)):
        if white.getpixel(seed) == 255:
            ImageDraw.floodfill(white, seed, 128)
    bg = np.array(white) == 128

    def grow(mask):
        g = mask.copy()
        g[1:, :] |= mask[:-1, :]; g[:-1, :] |= mask[1:, :]
        g[:, 1:] |= mask[:, :-1]; g[:, :-1] |= mask[:, 1:]
        return g

    near = bg.copy()
    for _ in range(4):
        near = grow(near)
    edge = near & ~bg
    known = ~near
    colour = np.where(known[..., None], rgb, 0.0)
    for _ in range(6):                       # carry the inside colour out over the edge band
        if not (edge & ~known).any():
            break
        total = np.zeros_like(rgb); count = np.zeros((h, w))
        for dy, dx in ((1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)):
            k = np.roll(np.roll(known, dy, 0), dx, 1)
            c = np.roll(np.roll(colour, dy, 0), dx, 1)
            total += np.where(k[..., None], c, 0.0); count += k
        fill = edge & ~known & (count > 0)
        colour[fill] = total[fill] / count[fill][:, None]
        known = known | fill
    alpha = np.ones((h, w))
    alpha[bg] = 0.0
    inside = colour[edge]
    k = np.argmax(255.0 - inside, axis=1)    # the channel furthest from white says most
    f = inside[np.arange(len(k)), k]
    c = rgb[edge][np.arange(len(k)), k]
    alpha[edge] = np.clip((255.0 - c) / np.maximum(255.0 - f, 1.0), 0.0, 1.0)
    out = np.where(edge[..., None], colour, rgb)
    rgba = np.dstack([out, alpha * 255.0]).round().clip(0, 255).astype(np.uint8)
    img = Image.fromarray(rgba, "RGBA")
    return img.crop(img.getbbox())


def whole_pin(logo):
    """The logo with its pin whole. The icon's square cuts the pin's point off (its bottom row is the
    picture's), so the point is drawn on: the pin's two sides, straight over its last PIN_FIT_ROWS rows,
    carried on until they meet (the point rounded to PIN_TIP_RADIUS), and each row below the cut
    coloured as the last rows are across the pin, the rim along each edge at its width and the middle
    squeezed between them, so the pin's light and dark halves and its rim run on to the point. A logo
    whose bottom is not cut (its last row narrow already) is left as it is."""
    a = np.array(logo).astype(np.float64)
    h, w = a.shape[:2]
    alpha = a[..., 3] / 255.0
    if alpha[-1].sum() < 0.1 * w:
        return logo
    cx = w // 2
    rows = np.arange(h - PIN_FIT_ROWS, h)
    # Each side's x against the row (a pixel x covers x to x + 1; the edge to a fraction of a pixel).
    left = np.polyfit(rows, cx - alpha[rows, :cx].sum(axis=1), 1)
    right = np.polyfit(rows, cx + alpha[rows, cx:].sum(axis=1), 1)
    if left[0] <= 0 or right[0] >= 0:
        raise SystemExit("the pin's sides do not close below the picture: no point to draw")
    cos_l, cos_r = 1.0 / np.hypot(1.0, left[0]), 1.0 / np.hypot(1.0, right[0])
    l_in = left + np.array([0.0, PIN_TIP_RADIUS / cos_l])    # the sides moved in by the tip's radius
    r_in = right - np.array([0.0, PIN_TIP_RADIUS / cos_r])
    apex_y = (r_in[1] - l_in[1]) / (l_in[0] - r_in[0])
    apex_x = np.polyval(l_in, apex_y)
    height = int(np.ceil(apex_y + PIN_TIP_RADIUS + 1))
    up_l = np.array([-left[0], -1.0]) * cos_l                 # up each side from the point
    up_r = np.array([-right[0], -1.0]) * cos_r

    xs = np.arange(w) + 0.5
    rim = np.linspace(0.0, PIN_RIM_PX, PIN_RIM_PX * 4 + 1)
    mid = np.linspace(0.0, 1.0, 256)

    def across(y, at):
        return np.stack([np.interp(at, xs, a[y, :, c]) for c in range(3)], axis=1)

    lefts, rights, middles = [], [], []
    for y in range(h - PIN_REDRAWN_ROWS - 32, h - PIN_REDRAWN_ROWS):
        l, r = np.polyval(left, y), np.polyval(right, y)
        lefts.append(across(y, l + rim))
        rights.append(across(y, r - rim))
        middles.append(across(y, l + PIN_RIM_PX + mid * (r - l - 2 * PIN_RIM_PX)))
    rim_l, rim_r, middle = (np.median(p, axis=0) for p in (lefts, rights, middles))
    across_all = np.concatenate([rim_l, middle, rim_r[::-1]])  # a row too narrow for both rims

    out = np.zeros((height, w, 4))
    out[:h] = a
    ys = np.arange(h - PIN_REDRAWN_ROWS, height)[:, None]
    l, r = np.polyval(left, ys), np.polyval(right, ys)
    span = r - l
    d_l, d_r = xs[None, :] - l, r - xs[None, :]
    wide = span >= 2 * PIN_RIM_PX + 1
    for c in range(3):
        in_rim_l = np.interp(np.clip(d_l, 0, PIN_RIM_PX), rim, rim_l[:, c])
        in_rim_r = np.interp(np.clip(d_r, 0, PIN_RIM_PX), rim, rim_r[:, c])
        in_mid = np.interp((d_l - PIN_RIM_PX) / np.maximum(span - 2 * PIN_RIM_PX, 1.0), mid, middle[:, c])
        narrow = np.interp(np.clip(d_l / np.maximum(span, 1e-6), 0, 1),
                           np.linspace(0.0, 1.0, len(across_all)), across_all[:, c])
        out[ys[:, 0], :, c] = np.where(wide, np.where(d_l < PIN_RIM_PX, in_rim_l,
                                                     np.where(d_r < PIN_RIM_PX, in_rim_r, in_mid)), narrow)
    cover = np.zeros(d_l.shape)
    steps = (np.arange(4) + 0.5) / 4 - 0.5
    for oy in steps:
        py = ys + oy
        for ox in steps:
            px = xs[None, :] + ox
            inside = ((px - np.polyval(l_in, py)) * cos_l >= 0) & ((np.polyval(r_in, py) - px) * cos_r >= 0)
            dx, dy = px - apex_x, py - apex_y
            dist = np.full(d_l.shape, np.inf)
            for up in (up_l, up_r):                            # to the nearer side of the moved-in point
                t = np.maximum(dx * up[0] + dy * up[1], 0.0)
                dist = np.minimum(dist, np.hypot(dx - t * up[0], dy - t * up[1]))
            cover += inside | (dist <= PIN_TIP_RADIUS)
    out[ys[:, 0], :, 3] = cover / 16 * 255
    img = Image.fromarray(out.round().clip(0, 255).astype(np.uint8), "RGBA")
    return img.crop(img.getbbox())


def placed(logo, size, scale):
    """The logo scaled by `scale`, centred on a transparent square of `size` px."""
    lw, lh = max(1, round(logo.width * scale)), max(1, round(logo.height * scale))
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    canvas.alpha_composite(logo.resize((lw, lh), Image.LANCZOS), ((size - lw) // 2, (size - lh) // 2))
    return canvas


def farthest_from_centre(logo):
    """The farthest opaque pixel from the logo's centre, in its own pixels."""
    a = np.array(logo)[..., 3] > 8
    ys, xs = np.nonzero(a)
    return float(np.hypot(xs + 0.5 - logo.width / 2, ys + 0.5 - logo.height / 2).max())


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--source", default=SOURCE, help="the app's picture, a square png of 1024 px")
    args = ap.parse_args()
    logo = cut_out(args.source)
    reach = farthest_from_centre(logo)
    for name, d in DENSITIES.items():
        folder = os.path.join(ANDROID_RES, "mipmap-" + name)
        os.makedirs(folder, exist_ok=True)
        px = round(LEGACY_DP * d)
        placed(logo, px, LEGACY_CONTENT_DP * d / max(logo.size)).save(os.path.join(folder, "icon.png"), optimize=True)
        px = round(ADAPTIVE_DP * d)
        placed(logo, px, SAFE_RADIUS_DP * d / reach).save(os.path.join(folder, "icon_foreground.png"), optimize=True)
    mac = placed(logo, MAC_PX, MAC_CONTENT_PX / max(logo.size))
    mac.save(ICNS, sizes=[(16, 16), (32, 32), (64, 64), (128, 128), (256, 256), (512, 512), (1024, 1024)])
    placed(logo, LINUX_PX, LINUX_PX * PLAIN_SHARE / max(logo.size)).save(LINUX_PNG, optimize=True)
    for px in (192, 512):
        placed(logo, px, px * PLAIN_SHARE / max(logo.size)).save(os.path.join(WEB_ICONS, f"appicon-{px}.png"), optimize=True)
    maskable = Image.new("RGBA", (MASKABLE_PX, MASKABLE_PX), (255, 255, 255, 255))
    maskable.alpha_composite(placed(logo, MASKABLE_PX, MASKABLE_PX * MASKABLE_RADIUS / reach))
    maskable.convert("RGB").save(os.path.join(WEB_ICONS, "appicon-maskable-512.png"), optimize=True)
    Image.open(args.source).convert("RGB").resize((TOUCH_PX, TOUCH_PX), Image.LANCZOS).save(
        os.path.join(WEB_ICONS, "apple-touch-icon.png"), optimize=True)
    pin = whole_pin(logo)
    placed(pin, STARTUP_PX, STARTUP_PX * STARTUP_SHARE / max(pin.size)).save(
        os.path.join(WEB_ICONS, "startup-logo.png"), optimize=True)
    print("Icons in", ANDROID_RES, ICNS, LINUX_PNG, "and", WEB_ICONS)


if __name__ == "__main__":
    main()
