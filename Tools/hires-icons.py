#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2024-2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""Draws again, four times larger, the icons the web client shows larger than their pixels.

    python3 Tools/hires-icons.py [out_dir]

The icons came from AgOpenGPS at 50 to 112 px, made for its own buttons. The page shows some of them much larger (the
steer wizard's cards at 96 CSS px, the tool and vehicle pages' diagrams at 140 to 187, the edit bars' buttons at 68),
and on a screen at 150 % or 200 % the browser stretched them 2 to 3.5 times: blurred (Renato, 21 Dec 2026). Each is
drawn here in its own colours and layout, measured on the original, at 4 times its size (the same width and height
ratio, so every place that sizes it is unchanged; the AutoSteer page's four teal tabs, Hardware, Algorithm, Speed
Limits and Display, in colours like the tabs beside them, as they were dark teal on the night theme), drawn 4 times larger again and scaled down for smooth edges.
out_dir defaults to the web client's icons folder.
"""
import math
import os
import sys

from PIL import Image, ImageDraw, ImageFont

OUT_SCALE, SS = 4, 4  # the file is 4x the original; drawn 4x larger again, then scaled down
FONT = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"


class Icon:
    """A canvas in the original icon's pixels: every coordinate is the original's, drawn at OUT_SCALE * SS."""

    def __init__(self, w, h):
        self.w, self.h, self.k = w, h, OUT_SCALE * SS
        self.img = Image.new("RGBA", (w * self.k, h * self.k), (0, 0, 0, 0))
        self.d = ImageDraw.Draw(self.img)

    def p(self, pts):
        return [(x * self.k, y * self.k) for x, y in pts]

    def poly(self, pts, fill):
        self.d.polygon(self.p(pts), fill=fill)

    def line(self, pts, width, fill, round_ends=True):
        k = self.k
        self.d.line(self.p(pts), fill=fill, width=max(1, round(width * k)), joint="curve")
        if round_ends:
            for x, y in (pts[0], pts[-1]):
                r = width / 2
                self.d.ellipse([(x - r) * k, (y - r) * k, (x + r) * k, (y + r) * k], fill=fill)

    def circle(self, cx, cy, r, fill):
        k = self.k
        self.d.ellipse([(cx - r) * k, (cy - r) * k, (cx + r) * k, (cy + r) * k], fill=fill)

    def rect(self, x0, y0, x1, y1, fill, radius=0):
        k = self.k
        self.d.rounded_rectangle([x0 * k, y0 * k, x1 * k, y1 * k], radius=radius * k, fill=fill)

    def mask(self):
        m = Image.new("L", self.img.size, 0)
        return m, ImageDraw.Draw(m)

    def gradient(self, mask, top, bottom, y0, y1):
        """Fills the mask with a vertical gradient from `top` at y0 to `bottom` at y1 (original pixels)."""
        g = Image.new("RGBA", self.img.size)
        gd = ImageDraw.Draw(g)
        for yy in range(self.img.size[1]):
            t = min(1.0, max(0.0, (yy / self.k - y0) / max(1e-6, y1 - y0)))
            gd.line([(0, yy), (self.img.size[0], yy)], fill=tuple(round(a + (b - a) * t) for a, b in zip(top, bottom)))
        self.img.paste(g, (0, 0), mask)

    def text(self, x, y, s, size, fill):
        f = ImageFont.truetype(FONT, round(size * self.k))
        self.d.text((x * self.k, y * self.k), s, font=f, fill=fill)

    def save(self, path):
        self.img.resize((self.w * OUT_SCALE, self.h * OUT_SCALE), Image.LANCZOS).save(path, optimize=True)


def gear_points(cx, cy, r_out, r_in, teeth, phase=0.0):
    pts = []
    for i in range(teeth):
        a = phase + 2 * math.pi * i / teeth
        step = 2 * math.pi / teeth
        for da, r in ((-0.30, r_in), (-0.17, r_out), (0.17, r_out), (0.30, r_in)):
            ang = a + da * step
            pts.append((cx + r * math.cos(ang), cy + r * math.sin(ang)))
    return pts


def gear(ic, cx, cy, r_out, teeth, hole, colour, phase=0.0):
    ic.poly(gear_points(cx, cy, r_out, r_out * 0.76, teeth, phase), colour)
    ic.circle(cx, cy, hole, (0, 0, 0, 0))


def steering_wheel(ic, cx, cy, r):
    """AgOpenGPS's steering wheel: a dark rim, orange grips left, right and below, grey spokes, an orange hub."""
    k = ic.k
    rim = (48, 50, 54, 255)
    orange, orange_d = (247, 147, 30, 255), (214, 115, 10, 255)
    grey, grey_d = (110, 112, 116, 255), (78, 80, 84, 255)
    w = r * 0.12
    box = [(cx - r) * k, (cy - r) * k, (cx + r) * k, (cy + r) * k]
    ic.d.ellipse(box, outline=rim, width=round(w * k))
    gw = r * 0.22  # the grips sit on the rim, a little wider than it
    g = r - w / 2 + gw / 2
    gbox = [(cx - g) * k, (cy - g) * k, (cx + g) * k, (cy + g) * k]
    for a0, a1 in ((145, 215), (-35, 35), (65, 115)):
        ic.d.arc(gbox, a0, a1, fill=orange_d, width=round(gw * k))
        ic.d.arc([b + (gw * 0.18 * k if i < 2 else -gw * 0.18 * k) for i, b in enumerate(gbox)], a0 + 2, a1 - 2,
                 fill=orange, width=round(gw * 0.64 * k))
    # spokes: across the middle, and down from the hub to the bottom grip
    sh = r * 0.34
    ic.rect(cx - r * 0.9, cy - sh / 2, cx + r * 0.9, cy + sh / 2, grey, radius=sh * 0.25)
    ic.rect(cx - r * 0.86, cy + sh * 0.18, cx + r * 0.86, cy + sh / 2, grey_d, radius=sh * 0.2)
    vw = r * 0.32
    ic.rect(cx - vw / 2, cy, cx + vw / 2, cy + r * 0.80, grey_d)
    ic.rect(cx - vw / 2 + vw * 0.15, cy, cx + vw / 2 - vw * 0.15, cy + r * 0.78, grey)
    hw, hh = r * 0.50, r * 0.44
    ic.rect(cx - hw / 2, cy - hh / 2 - r * 0.04, cx + hw / 2, cy + hh / 2 - r * 0.04, orange_d, radius=hw * 0.18)
    ic.rect(cx - hw / 2 + r * 0.05, cy - hh / 2, cx + hw / 2 - r * 0.05, cy + hh / 2 - r * 0.09, orange,
            radius=hw * 0.14)


def navigation_settings():
    ic = Icon(64, 64)
    ic.rect(6, 11.5, 58, 52, (86, 91, 98, 255), radius=3)
    ic.rect(7.3, 12.8, 56.7, 48.5, (49, 112, 182, 255), radius=1.5)
    m, md = ic.mask()
    md.rectangle([9.5 * ic.k, 15 * ic.k, 54.5 * ic.k, 46 * ic.k], fill=255)
    ic.gradient(m, (234, 246, 250, 255), (196, 226, 236, 255), 15, 46)
    glare = Image.new("RGBA", ic.img.size, (0, 0, 0, 0))
    gd = ImageDraw.Draw(glare)
    for x0, wdt in ((24, 7), (34, 3)):  # the glass's glare, inside the screen only
        gd.polygon(ic.p([(x0, 46), (x0 + wdt, 46), (x0 + wdt + 16, 15), (x0 + 16, 15)]), fill=(250, 254, 255, 255))
    ic.img.paste(glare, (0, 0), Image.composite(glare.getchannel("A").point(lambda v: v * 3 // 5), Image.new("L", m.size, 0), m))
    ic.rect(27, 49.3, 37, 51, (40, 42, 46, 255), radius=0.8)
    return ic


def settings48():
    ic = Icon(64, 64)
    grey_c, orange_c, blue_c = (43, 21), (19.5, 41.5), (42.5, 49)
    # meshed: a tooth of the grey gear in a gap of the orange one, and of the blue one in a gap of the orange
    to_orange = math.atan2(orange_c[1] - grey_c[1], orange_c[0] - grey_c[0])
    blue_to_orange = math.atan2(orange_c[1] - blue_c[1], orange_c[0] - blue_c[0])
    o_phase = to_orange + math.pi - math.pi / 9            # a gap of the orange gear faces the grey one
    gear(ic, *grey_c, 17, 9, 8.6, (108, 112, 118, 255), phase=to_orange)
    gear(ic, *orange_c, 14.6, 9, 7.6, (247, 147, 30, 255), phase=o_phase)
    gear(ic, *blue_c, 9.8, 8, 5.1, (52, 140, 205, 255), phase=blue_to_orange)
    return ic


def auto_steer_conf():
    """The AutoSteer Configuration button: the Steer tab's wheel with the Settings button's blue gear.
    AgOpenGPS wrote the live steer angles over a blank tile there; AgOpenWeb shows them in the status line."""
    ic = Icon(64, 64)
    steering_wheel(ic, 28, 28, 26.5)
    ic.circle(50, 50, 13.6, (0, 0, 0, 0))  # a clear gap round the gear
    gear(ic, 50, 50, 11.5, 8, 6, (52, 140, 205, 255))
    return ic


def st_steer_tab():
    ic = Icon(72, 48)
    steering_wheel(ic, 36, 24, 22.5)
    return ic


def round_button(face_top, face_bottom, rim_light, rim_dark):
    ic = Icon(64, 64)
    ic.circle(32.5, 32.5, 23.8, rim_light)
    ic.circle(32.5, 32.5, 22.3, rim_dark)
    m, md = ic.mask()
    k = ic.k
    md.ellipse([(32.5 - 20.6) * k, (32.5 - 20.6) * k, (32.5 + 20.6) * k, (32.5 + 20.6) * k], fill=255)
    ic.gradient(m, face_top, face_bottom, 12, 53)
    return ic


def ok64():
    ic = round_button((52, 160, 64, 255), (22, 100, 34, 255), (64, 170, 74, 255), (20, 84, 30, 255))
    ic.line([(19.5, 34.5), (27.5, 42), (45.5, 23.5)], 6.6, (40, 60, 40, 120))  # shadow
    ic.line([(19, 33.5), (27, 41), (45, 22.5)], 6.6, (255, 255, 255, 255))
    return ic


def cancel64():
    ic = round_button((232, 62, 46, 255), (160, 22, 14, 255), (206, 50, 40, 255), (120, 18, 12, 255))
    white = (255, 255, 255, 255)
    for (a, b) in (((22, 22), (43, 43)), ((43, 22), (22, 43))):
        ic.line([(a[0] + 0.5, a[1] + 0.8), (b[0] + 0.5, b[1] + 0.8)], 7.2, (60, 20, 20, 110), round_ends=False)
    for (a, b) in (((22, 22), (43, 43)), ((43, 22), (22, 43))):
        ic.line([a, b], 7.2, white, round_ends=False)
    return ic


def file_save():
    """A solid state drive (the save button's): a dark 2.5 inch case with its label and pins, a green arrow into it."""
    ic = Icon(64, 64)
    k = ic.k
    m, md = ic.mask()
    md.rounded_rectangle([9 * k, 20 * k, 55 * k, 56 * k], radius=3.2 * k, fill=255)
    ic.gradient(m, (78, 84, 92, 255), (38, 41, 46, 255), 20, 56)
    ic.d.rounded_rectangle([9 * k, 20 * k, 55 * k, 56 * k], radius=3.2 * k, outline=(24, 26, 30, 255), width=round(0.9 * k))
    ic.rect(10.5, 21.2, 53.5, 22.4, (130, 138, 148, 255), radius=0.6)  # the case's lit top edge
    for x, y in ((12, 23.5), (52, 23.5), (12, 52.5), (52, 52.5)):  # its screws
        ic.circle(x, y, 1.0, (24, 26, 30, 255))
    m, md = ic.mask()
    md.rounded_rectangle([14 * k, 25 * k, 50 * k, 46 * k], radius=1.6 * k, fill=255)
    ic.gradient(m, (236, 238, 241, 255), (196, 200, 206, 255), 25, 46)
    ic.rect(14, 41.5, 50, 46, (52, 140, 205, 255), radius=1.2)  # a blue band along the label
    ic.text(28.2, 41.6, "SSD", 3.6, (255, 255, 255, 255))
    for i in range(9):  # the connector's gold pins
        x = 18 + i * 2.2
        ic.rect(x, 51.5, x + 1.3, 55.2, (214, 168, 52, 255))
    green, green_d = (52, 150, 52, 255), (30, 110, 30, 255)
    for y0, y1 in ((8.8, 10.6), (12.2, 14.4), (16, 18.6)):
        ic.rect(29.2, y0, 34.8, y1, green)
    ic.rect(29.2, 20, 34.8, 32.5, green)
    ic.poly([(24.8, 31.6), (39.2, 31.6), (32, 39.5)], green_d)
    ic.poly([(26, 31.6), (38, 31.6), (32, 38.2)], green)
    return ic


def blue_arrow(ic, tip_x, cy, direction, colour_top, colour_bottom, head=14, shaft=14, h_head=12, h_shaft=5.2,
               dashes=3, dash_w=1.9, dash_gap=1.8):
    """An arrow pointing left (direction -1) or right (+1) from tip_x, its shaft ending in dashes."""
    s = -direction
    hx = tip_x + s * head
    sx = hx + s * shaft
    m, md = ic.mask()
    k = ic.k
    pts = [(tip_x, cy), (hx, cy - h_head), (hx, cy - h_shaft), (sx, cy - h_shaft), (sx, cy + h_shaft),
           (hx, cy + h_shaft), (hx, cy + h_head)]
    md.polygon([(x * k, y * k) for x, y in pts], fill=255)
    x = sx + s * dash_gap
    for _ in range(dashes):
        x0, x1 = sorted((x, x + s * dash_w))
        md.rectangle([x0 * k, (cy - h_shaft) * k, x1 * k, (cy + h_shaft) * k], fill=255)  # as tall as the shaft
        x += s * (dash_w + dash_gap)
    ic.gradient(m, colour_top, colour_bottom, cy - h_head, cy + h_head)


def snap(direction):
    ic = Icon(64, 64)
    red = (232, 20, 24, 255)
    line_x = 10.5 if direction < 0 else 53.5
    ic.rect(line_x - 1.2, 7, line_x + 1.2, 57.5, red)
    tip = 12.5 if direction < 0 else 51.5
    blue_arrow(ic, tip, 32, direction, (58, 182, 228, 255), (26, 110, 176, 255))
    return ic


def snap_half(direction):
    ic = Icon(64, 64)
    left, right = (9, 54)
    light, dark = (62, 158, 216, 255), (35, 92, 124, 255)
    if direction < 0:
        ic.rect(left, 4, 32, 60, light)
        ic.rect(32, 4, right, 60, dark)
    else:
        ic.rect(left, 4, 32, 60, dark)
        ic.rect(32, 4, right, 60, light)
    orange = (247, 147, 30, 255)
    ic.rect(left, 4, left + 2.2, 60, orange)
    ic.rect(right - 2.2, 4, right, 60, orange)
    tip = 13 if direction < 0 else 50
    blue_arrow(ic, tip, 32, direction, (72, 76, 82, 255), (44, 46, 50, 255), head=14, shaft=13, h_head=12.5,
               h_shaft=5.4, dash_w=1.8, dash_gap=1.4)
    return ic


def headland_section_off():
    ic = Icon(64, 64)
    # the work: bars rising under the headland line
    x0, y0, x1, y1 = 8.6, 59, 60, 14  # the yellow line
    def line_y(x):
        return y0 + (x - x0) * (y1 - y0) / (x1 - x0)
    bar_l, bar_r, bars = 12, 51, 5
    bw = (bar_r - bar_l) / bars
    for i in range(bars):
        bx0 = bar_l + i * bw + 0.5
        bx1 = bar_l + (i + 1) * bw - 0.5
        top = line_y(bx1) + 1.5
        m, md = ic.mask()
        k = ic.k
        md.polygon([(bx0 * k, max(top, line_y(bx0) + 1.5) * k), (bx1 * k, top * k), (bx1 * k, 58.5 * k),
                    (bx0 * k, 58.5 * k)], fill=255)
        ic.gradient(m, (88, 136, 178, 255), (52, 92, 130, 255), 14, 59)
    ic.line([(x0, y0), (x1, y1)], 1.9, (246, 196, 26, 255))
    # the boundary: parallel to the headland line and as long, up and to the left of it
    length = math.hypot(x1 - x0, y1 - y0)
    nx, ny = -(y0 - y1) / length, -(x1 - x0) / length  # the normal towards up-left
    off = 12.5
    ic.line([(x0 + nx * off, y0 + ny * off), (x1 + nx * off, y1 + ny * off)], 2.1, (236, 20, 24, 255))
    return ic


def tram_lines():
    ic = Icon(80, 55)
    green = (139, 197, 63, 255)
    for x in (18.2, 28.2, 51.6, 61.4):
        ic.rect(x - 1.25, 2.6, x + 1.25, 52.8, green)
    return ic


def con_da_invert_roll():
    ic = Icon(112, 72)
    orange, blue, black = (247, 147, 30, 255), (30, 160, 214, 255), (20, 20, 20, 255)
    def ticked(a, b, colour, first_side):
        """A line with a short bar square to it across each end, as the original."""
        ic.line([a, b], 3.3, colour)
        length = math.hypot(b[0] - a[0], b[1] - a[1])
        nx, ny = -(b[1] - a[1]) / length, (b[0] - a[0]) / length
        t = 3.4
        for px, py in (a, b):  # across the line, as far each side
            ic.line([(px - nx * t, py - ny * t), (px + nx * t, py + ny * t)], 2.6, colour)
    # the line tilted one way: its ends ticked, a pivot ring in the middle, and -5
    ticked((28.5, 29.5), (84, 3.5), orange, 1)
    ic.circle(57, 16.8, 4.6, orange)
    ic.circle(57, 16.8, 2.9, (0, 0, 0, 0))
    ic.circle(57, 16.8, 1.4, orange)
    ic.text(27.5, 14.5, "-5", 8.6, black)
    # the arrow: inverted
    for y0, y1 in ((19.3, 20.6), (22.2, 23.5), (25.1, 26.4)):
        ic.rect(74.2, y0, 78.8, y1, orange)
    ic.rect(74.2, 28.2, 78.8, 37, orange)
    ic.poly([(68, 36.5), (85, 36.5), (76.5, 44)], orange)
    # the line tilted the other way, and +5
    ticked((28, 41), (84.5, 67.5), blue, -1)
    ic.circle(56.5, 54.8, 4.6, blue)
    ic.circle(56.5, 54.8, 2.9, (0, 0, 0, 0))
    ic.circle(56.5, 54.8, 1.4, blue)
    ic.text(71, 48.5, "+5", 8.6, black)
    return ic


def file_menu():
    ic = Icon(47, 36)
    for y in (5.5, 15.5, 25.5):
        m, md = ic.mask()
        k = ic.k
        md.rounded_rectangle([3 * k, y * k, 44 * k, (y + 6) * k], radius=2.6 * k, fill=255)
        g = Image.new("RGBA", ic.img.size)
        gd = ImageDraw.Draw(g)
        a, b = (232, 120, 90, 255), (150, 200, 30, 255)
        for xx in range(ic.img.size[0]):
            t = min(1.0, max(0.0, (xx / k - 3) / 41))
            gd.line([(xx, 0), (xx, ic.img.size[1])], fill=tuple(round(p + (q - p) * t) for p, q in zip(a, b)))
        ic.img.paste(g, (0, 0), m)
        ic.rect(3.5, y + 4.6, 43.5, y + 6, (40, 40, 40, 140), radius=0.7)
        ic.rect(5, y + 0.6, 42, y + 1.8, (255, 255, 255, 80), radius=0.6)
    return ic


def cons_pins():
    """Hardware Config: a module's board, its chip with gold pins and a green light, in a window with a blue title bar."""
    ic = Icon(50, 50)
    ic.rect(3, 4, 47, 46, (232, 236, 241, 255), radius=3)
    ic.rect(3, 4, 47, 12, (42, 127, 196, 255), radius=3)
    ic.rect(3, 9, 47, 12, (42, 127, 196, 255))
    for x in (39, 43):  # the window's buttons
        ic.circle(x, 8, 1.4, (232, 236, 241, 255))
    ic.rect(8, 16, 42, 42, (46, 140, 78, 255), radius=1.6)       # the green board
    for i in range(5):                                            # the chip's gold pins, each side
        y = 21.5 + i * 3.6
        ic.rect(13, y, 17, y + 1.6, (214, 168, 52, 255))
        ic.rect(31, y, 35, y + 1.6, (214, 168, 52, 255))
    ic.rect(16.5, 19.5, 31.5, 39.5, (34, 36, 40, 255), radius=1.2)  # the chip
    ic.circle(19.5, 22.5, 1.1, (90, 94, 100, 255))
    ic.circle(38.5, 20.5, 1.8, (120, 230, 90, 255))               # a light on
    ic.rect(36.5, 35, 40, 40, (230, 230, 230, 255), radius=0.6)   # a connector
    return ic


def cons_modules_steer():
    """Algorithm: the steering wheel, in its colours."""
    ic = Icon(50, 50)
    steering_wheel(ic, 25, 25, 22)
    return ic


def cons_alarm():
    """Speed Limits: a gold bell ringing, orange waves each side."""
    ic = Icon(54, 46)
    k = ic.k
    m, md = ic.mask()
    bell = [(27, 6), (33, 8.5), (36, 14), (37, 26), (41.5, 35), (12.5, 35), (17, 26), (18, 14), (21, 8.5)]
    md.polygon([(x * k, y * k) for x, y in bell], fill=255)
    md.ellipse([12.5 * k, 32 * k, 41.5 * k, 38 * k], fill=255)
    ic.gradient(m, (255, 214, 92, 255), (214, 150, 10, 255), 6, 38)
    ic.d.line(ic.p(bell + [bell[0]]), fill=(150, 98, 0, 255), width=round(1.0 * k), joint="curve")
    ic.circle(27, 5, 2.2, (214, 150, 10, 255))
    ic.circle(27, 40.5, 3.4, (110, 70, 0, 255))   # the clapper
    ic.rect(22, 14, 24, 28, (255, 236, 170, 255), radius=1)  # the shine
    orange = (247, 120, 30, 255)
    for r in (17.5, 23.5):  # the waves, out to the sides of the bell
        for a0, a1 in ((155, 205), (-25, 25)):
            box = [(27 - r) * k, (20 - r) * k, (27 + r) * k, (20 + r) * k]
            ic.d.arc(box, a0, a1, fill=orange, width=round(2.2 * k))
    return ic


def cons_implement_config():
    """Display: a blue gear with a grey hub."""
    ic = Icon(50, 50)
    gear(ic, 25, 25, 22.5, 8, 10.5, (52, 140, 205, 255), phase=0.2)
    ic.circle(25, 25, 8.2, (150, 156, 164, 255))
    ic.circle(25, 25, 4.6, (0, 0, 0, 0))
    return ic


ICONS = {
    "NavigationSettings.png": navigation_settings,
    "Settings48.png": settings48,
    "ST_SteerTab.png": st_steer_tab,
    "AutoSteerConf.png": auto_steer_conf,
    "OK64.png": ok64,
    "Cancel64.png": cancel64,
    "FileSave.png": file_save,
    "SnapLeft.png": lambda: snap(-1),
    "SnapRight.png": lambda: snap(1),
    "SnapLeftHalf.png": lambda: snap_half(-1),
    "SnapRightHalf.png": lambda: snap_half(1),
    "HeadlandSectionOff.png": headland_section_off,
    "TramLines.png": tram_lines,
    "ConDa_InvertRoll.png": con_da_invert_roll,
    "fileMenu.png": file_menu,
    "ConS_Pins.png": cons_pins,
    "ConS_ModulesSteer.png": cons_modules_steer,
    "ConS_Alarm.png": cons_alarm,
    "ConS_ImplementConfig.png": cons_implement_config,
}


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
        here, "..", "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "icons")
    os.makedirs(out, exist_ok=True)
    for name, make in ICONS.items():
        make().save(os.path.join(out, name))
        print(name)


if __name__ == "__main__":
    main()
