#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2024-2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""Makes the map bars' icons 4 times larger with the same drawing, so they are sharp on big screens.

    pip install ncnn numpy pillow scipy
    python3 Tools/hires-bar-icons.py [icons_dir]

The left, right and bottom bars show their icons at 40 to 64 CSS px, from files of 48 to 90 px: on a screen at 150 %
or 200 % the browser stretched them and they were soft beside the icons Tools/hires-icons.py drew again (seen on a
Windows screen at 150 %, 21 Dec 2026). These are not drawn again: each is made 4 times larger by Real-ESRGAN (its realesr-animevideov3-x4
model, run on the CPU by ncnn), then put back onto its own pixels (back-projection: the larger icon is corrected until
4 x 4 of its pixels averaged give the original pixel again, to a fraction of a colour step), so the drawing, its
colours and its margins are the original's and only the edges are sharper. A file already 4 times its original size
is left as it is, so the script can be run again. IsobusSectionControlIdle.png is left out: its edges have no
anti-aliasing (every pixel fully on or off), and its letters came out beaded.

The model comes from Real-ESRGAN's release (https://github.com/xinntao/Real-ESRGAN, under its own licence), checked against its
SHA-256 and kept in ~/.cache/agopenweb-esrgan; nothing of it goes into the repository.
icons_dir defaults to the web client's icons folder.
"""
import hashlib
import os
import sys
import urllib.request
import zipfile

import numpy as np
from PIL import Image
from scipy import ndimage

import ncnn

RELEASE = ("https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/"
           "realesrgan-ncnn-vulkan-20220424-ubuntu.zip")
RELEASE_SHA256 = "e5aa6eb131234b87c0c51f82b89390f5e3e642b7b70f2b9bbe95b6a285a40c96"
MODEL = "realesr-animevideov3-x4"
SCALE, PAD, ITERATIONS = 4, 8, 12

# The bars' icons and their original sizes (left bar, right bar, bottom bar).
ICONS = {
    "FieldTools.png": (64, 64), "JobActive.png": (64, 64), "ST_NerdAdv.png": (72, 48),
    "SpecialFunctions.png": (64, 64),
    "ABLineCycle.png": (64, 64), "ABLineCycleBk.png": (64, 64),
    "ABDraw.png": (90, 90), "ABSmooth.png": (64, 64),
    "ABSnapNudgeMenuRef.png": (90, 90), "ABTrackAB.png": (80, 80), "ABTrackAPlus.png": (80, 80),
    "ABTrackCurve.png": (80, 80), "ABTracks.png": (90, 90), "APlusMinusA.png": (72, 48),
    "APlusMinusB.png": (72, 48), "APlusPlusA.png": (72, 48), "APlusPlusB.png": (72, 48),
    "AutoSteerGray.png": (64, 64), "AutoSteerOff.png": (64, 64), "AutoSteerOn.png": (64, 64),
    "AutoTrack.png": (64, 64), "AutoTrackOff.png": (64, 64), "ColorLocked.png": (64, 64),
    "ColorUnlocked.png": (64, 64), "ContourOff.png": (64, 64), "ContourOn.png": (64, 64),
    "FlagRed.png": (64, 64), "HeadlandOff.png": (60, 60), "HeadlandOn.png": (60, 60),
    "HeadlandSectionOn.png": (64, 64), "IsobusSectionControlOff.png": (64, 64),
    "IsobusSectionControlOn.png": (64, 64), "ManualOff.png": (64, 64), "ManualOn.png": (64, 64),
    "ResetTool.png": (64, 55), "SectionMapping.png": (64, 55), "SectionMasterOff.png": (64, 64),
    "SectionMasterOn.png": (64, 64), "SnapToPivot.png": (64, 64), "TrackOn.png": (64, 64),
    "TramAll.png": (80, 55), "TramOff.png": (80, 55), "TramOuter.png": (80, 55),
    "TrashContourRef.png": (64, 64), "YouSkipOff.png": (64, 64), "YouSkipOn.png": (64, 64),
    "YouSkipWorkedTracks.png": (64, 64), "YouTurnNo.png": (64, 64), "YouTurnYes.png": (64, 64),
    # the AutoSteer page's gauge tab, shown larger once its tabs are cropped to the square
    "ST_GainTab.png": (72, 48),
}


def model_files():
    """The model's two files, from the release checked against its SHA-256."""
    cache = os.path.join(os.path.expanduser("~"), ".cache", "agopenweb-esrgan")
    param, weights = (os.path.join(cache, MODEL + ext) for ext in (".param", ".bin"))
    if os.path.exists(param) and os.path.exists(weights):
        return param, weights
    os.makedirs(cache, exist_ok=True)
    archive = os.path.join(cache, "release.zip")
    if not os.path.exists(archive):
        print("downloading", RELEASE)
        urllib.request.urlretrieve(RELEASE, archive + ".part")
        os.replace(archive + ".part", archive)
    digest = hashlib.sha256(open(archive, "rb").read()).hexdigest()
    if digest != RELEASE_SHA256:
        os.remove(archive)
        sys.exit(f"the release's SHA-256 is {digest}, not {RELEASE_SHA256}: not used")
    with zipfile.ZipFile(archive) as z:
        for path, name in ((param, f"models/{MODEL}.param"), (weights, f"models/{MODEL}.bin")):
            with open(path, "wb") as f:
                f.write(z.read(name))
    os.remove(archive)
    return param, weights


class Upscaler:
    def __init__(self):
        param, weights = model_files()
        self.net = ncnn.Net()
        self.net.opt.use_vulkan_compute = False
        self.net.opt.num_threads = 4
        self.net.load_param(param)
        self.net.load_model(weights)

    def run(self, rgb):
        """An H x W x 3 uint8 picture, 4 times larger by the model (edges padded so they are not dark)."""
        h, w, _ = rgb.shape
        x = np.pad(rgb, ((PAD, PAD), (PAD, PAD), (0, 0)), mode="edge").astype(np.float32) / 255.0
        data = np.ascontiguousarray(x.transpose(2, 0, 1))
        mat = ncnn.Mat(data).clone()  # a copy: the Mat must not point at a buffer that goes away
        ex = self.net.create_extractor()
        ex.input("data", mat)
        _, out = ex.extract("output")
        o = np.array(out, copy=True).transpose(1, 2, 0)
        o = o[PAD * SCALE:(PAD + h) * SCALE, PAD * SCALE:(PAD + w) * SCALE]
        return np.clip(o * 255 + 0.5, 0, 255).astype(np.uint8)


def bleed(a):
    """The colours of the transparent pixels taken from the nearest drawn pixel, so the model sees no black edge."""
    known = a[..., 3] > 8
    if known.all() or not known.any():
        return a[..., :3]
    idx = ndimage.distance_transform_edt(~known, return_distances=False, return_indices=True)
    return a[..., :3][idx[0], idx[1]]


def box_down(x):
    h, w = x.shape[:2]
    return x.reshape(h // SCALE, SCALE, w // SCALE, SCALE, -1).mean((1, 3))


def bicubic_up(x):
    h, w = x.shape[:2]
    return np.stack([np.array(Image.fromarray(x[..., c].astype(np.float32), "F")
                              .resize((w * SCALE, h * SCALE), Image.BICUBIC)) for c in range(x.shape[2])], -1)


def premultiplied(a):
    p = a.astype(np.float32).copy()
    p[..., :3] *= p[..., 3:4] / 255.0
    return p


def sharpen(up, original):
    """The original 4 times larger: the model's edges, put back onto the original's own pixels."""
    rgb = up.run(bleed(original))
    alpha = up.run(np.repeat(original[..., 3:4], 3, 2)).astype(np.float32).mean(2)
    o, u = premultiplied(original), premultiplied(np.dstack([rgb, alpha]))
    for _ in range(ITERATIONS):
        u = np.clip(u + bicubic_up(o - box_down(u)), 0, 255)
        u[..., :3] = np.minimum(u[..., :3], u[..., 3:4])
    a = u[..., 3:4]
    colour = np.where(a > 0.5, u[..., :3] * 255.0 / np.maximum(a, 1e-3), 0)
    result = np.dstack([np.clip(colour, 0, 255), a]).round().astype(np.uint8)
    error = np.abs(box_down(premultiplied(result)) - o).mean()
    return result, error


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    icons = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
        here, "..", "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "icons")
    up = None
    for name, (w, h) in ICONS.items():
        path = os.path.join(icons, name)
        image = Image.open(path)
        if image.size == (w * SCALE, h * SCALE):
            continue
        if image.size != (w, h):
            sys.exit(f"{name} is {image.size[0]} x {image.size[1]}, not {w} x {h}: left alone")
        up = up or Upscaler()
        result, error = sharpen(up, np.array(image.convert("RGBA")))
        if error > 0.5:
            sys.exit(f"{name}: 4 x 4 averaged is {error:.2f} of a colour step off the original: not written")
        Image.fromarray(result, "RGBA").save(path, optimize=True)
        print(f"wrote {name} {w * SCALE} x {h * SCALE} (off the original by {error:.2f})")


if __name__ == "__main__":
    main()
