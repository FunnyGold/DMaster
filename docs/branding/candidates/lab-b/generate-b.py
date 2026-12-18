#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
DMaster · Brand icon studies · LAB B
Swiss Poster / Editorial direction — reproducible Pillow + NumPy generator.

All artwork is drawn procedurally from flat colour fields and geometric primitives.
No external images, logos, textures, or downloaded assets are used.
Only files inside this script's directory are written.

Usage:
    python generate-b.py            # regenerate icons, preview-b.png and qa-b.png
    python generate-b.py --no-qa    # regenerate icons and preview only
"""
from __future__ import annotations

import argparse
import math
import sys
from functools import lru_cache
from pathlib import Path
from typing import Iterable

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFont

OUT = Path(__file__).resolve().parent
S = 1024                         # logical design grid
SS = 4                           # supersampling factor for vector-like antialiasing
R = S * SS

# ---------------------------------------------------------------------------
# Palette — warm paper, paper white, ink black, IKB blue; paper grey only.
# ---------------------------------------------------------------------------
PAPER = (243, 234, 216)          # warm paper
PAPER_WHITE = (255, 251, 241)    # clean paper white
PAPER_SHADE = (232, 220, 199)    # folded-page shade / paper grey
PAPER_TILE = (246, 240, 228)     # slightly lighter warm stock for B3
INK = (20, 21, 24)               # near-black ink
IKB = (19, 52, 229)              # International Klein Blue, screen-tuned
YELLOW = (242, 202, 116)         # pale warm accent (restraint: small editorial marks only)

TILE_RADIUS = 72


def _i(v: float) -> int:
    return int(round(v * SS))


def _box(x0: float, y0: float, x1: float, y1: float) -> tuple[int, int, int, int]:
    return (_i(x0), _i(y0), _i(x1), _i(y1))


def _mask(fill: int = 0) -> Image.Image:
    return Image.new("L", (R, R), fill)


def _tile_mask(radius: float = TILE_RADIUS) -> Image.Image:
    m = _mask(0)
    ImageDraw.Draw(m).rounded_rectangle((0, 0, R - 1, R - 1), radius=_i(radius), fill=255)
    return m


def _half_disc_mask(cx: float, cy: float, r: float, start: float = -90, end: float = 90) -> Image.Image:
    m = _mask(0)
    ImageDraw.Draw(m).pieslice(_box(cx - r, cy - r, cx + r, cy + r), start=start, end=end, fill=255)
    return m


def _d_outer(cx: float, cy: float, x0: float, top: float, bottom: float, join: float, t: float) -> Image.Image:
    """Silhouette of a geometric D whose bowl is a perfect semicircle."""
    r = (bottom - top) / 2.0
    m = _mask(0)
    d = ImageDraw.Draw(m)
    d.rectangle(_box(x0, top, join, bottom), fill=255)
    d.pieslice(_box(join - r, cy - r, join + r, cy + r), start=-90, end=90, fill=255)
    return m


def _d_stroke(x0: float, top: float, bottom: float, join: float, t: float) -> Image.Image:
    """Ink-only D: outer silhouette minus its open counter."""
    cy = (top + bottom) / 2.0
    r = (bottom - top) / 2.0
    outer = _d_outer(join, cy, x0, top, bottom, join, t)
    inner = _mask(0)
    di = ImageDraw.Draw(inner)
    di.rectangle(_box(x0 + t, top + t, join, bottom - t), fill=255)
    ri = r - t
    di.pieslice(_box(join - ri, cy - ri, join + ri, cy + ri), start=-90, end=90, fill=255)
    return ImageChops.subtract(outer, inner)


@lru_cache(maxsize=None)
def _ink_masks_b1(detail: str) -> tuple[Image.Image, Image.Image]:
    # Small renditions are optically corrected: slightly heavier ink so the
    # paper-coloured reversal through the disc survives a 1–2 physical-pixel gap.
    if detail == "xs":
        cx, cy, rad = 638.0, 512.0, 320.0
        x0, top, bottom, join, t = 112.0, 196.0, 828.0, 472.0, 108.0
    elif detail == "sm":
        cx, cy, rad = 646.0, 512.0, 318.0
        x0, top, bottom, join, t = 120.0, 208.0, 816.0, 482.0, 84.0
    else:
        cx, cy, rad = 650.0, 512.0, 318.0
        x0, top, bottom, join, t = 124.0, 214.0, 810.0, 486.0, 72.0
    circ = _half_disc_mask(cx, cy, rad, -180, 180)
    stroke = _d_stroke(x0, top, bottom, join, t)
    return circ, stroke


def render_b1(detail: str = "lg") -> Image.Image:
    """B1 · Counterpoint — warm paper, IKB disc, ink D; stroke reverses on blue."""
    canvas = Image.new("RGB", (R, R), PAPER)
    circ, stroke = _ink_masks_b1(detail)
    canvas.paste(IKB, (0, 0), circ)
    canvas.paste(INK, (0, 0), stroke)
    # The letter cuts through the blue as bare paper: a three-colour stencil.
    overlap = ImageChops.multiply(stroke, circ)
    canvas.paste(PAPER, (0, 0), overlap)
    return canvas


def _band_polygon(cx: float, cy: float, angle_deg: float, width: float, length: float = 1600.0) -> list[int]:
    a = math.radians(angle_deg)
    dx, dy = math.cos(a), math.sin(a)
    nx, ny = -dy, dx
    pts: list[tuple[int, int]] = []
    # Walk the strip: -normal / upstream → +normal / upstream → +normal / downstream → -normal / downstream.
    for n_sign, d_sign in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
        ux = cx + nx * (width / 2.0) * n_sign + dx * length * d_sign
        uy = cy + ny * (width / 2.0) * n_sign + dy * length * d_sign
        pts.append((_i(ux), _i(uy)))
    return [v for pt in pts for v in pt]


@lru_cache(maxsize=None)
def _ink_masks_b2(detail: str) -> tuple[Image.Image, Image.Image]:
    # D is intentionally kept whole; a paper keyline separates it from the band.
    if detail == "xs":
        x0, top, bottom, join, t = 140.0, 184.0, 840.0, 504.0, 104.0
        halo = 42.0
    elif detail == "sm":
        x0, top, bottom, join, t = 142.0, 186.0, 838.0, 506.0, 95.0
        halo = 33.0
    else:
        x0, top, bottom, join, t = 146.0, 188.0, 836.0, 508.0, 86.0
        halo = 27.0
    ink = _d_stroke(x0, top, bottom, join, t)
    clear = _d_stroke(x0 - halo, top - halo, bottom + halo, join, t + 2 * halo)
    return ink, clear


def render_b2(detail: str = "lg") -> Image.Image:
    """B2 · Diagonal Dispatch — an IKB band runs behind a whole ink D."""
    canvas = Image.new("RGB", (R, R), PAPER)
    d = ImageDraw.Draw(canvas)
    band_w = {"lg": 196.0, "sm": 200.0, "xs": 216.0}[detail]
    band = _band_polygon(456.0, 350.0, 42.0, band_w)
    d.polygon(band, fill=IKB)
    ink, clear = _ink_masks_b2(detail)
    canvas.paste(PAPER, (0, 0), clear)
    canvas.paste(INK, (0, 0), ink)
    return canvas


@lru_cache(maxsize=1)
def _folio_metrics() -> dict:
    x0, top, bottom, join, t = 146.0, 188.0, 836.0, 498.0, 76.0
    cy = (top + bottom) / 2.0
    r_out = (bottom - top) / 2.0
    return dict(x0=x0, top=top, bottom=bottom, join=join, t=t, cy=cy, r_out=r_out, r_in=r_out - t)


def render_b3(detail: str = "lg") -> Image.Image:
    """B3 · Folio in Fold — an ink D outline holds a pleated paper fan and IKB seal."""
    canvas = Image.new("RGB", (R, R), PAPER_TILE)
    m = _folio_metrics()

    if detail == "xs":
        # Simplified for 16–24 px: sturdier outline, one clean paper leaf, no hairlines.
        x0, top, bottom, join, t = 132.0, 180.0, 844.0, 492.0, 108.0
        cy = (top + bottom) / 2.0
        r_out = (bottom - top) / 2.0
        r_in = r_out - t
        outer = _d_outer(join, cy, x0, top, bottom, join, t)
        canvas.paste(INK, (0, 0), outer)
        inner = _mask(0)
        di = ImageDraw.Draw(inner)
        di.rectangle(_box(x0 + t, top + t, join, bottom - t), fill=255)
        di.pieslice(_box(join - r_in, cy - r_in, join + r_in, cy + r_in), start=-90, end=90, fill=255)
        canvas.paste(PAPER_WHITE, (0, 0), inner)
        leaf = _mask(0)
        ImageDraw.Draw(leaf).pieslice(_box(join - r_in, cy - r_in, join + r_in, cy + r_in), start=0, end=90, fill=255)
        canvas.paste(PAPER_SHADE, (0, 0), leaf)
        sq = 140.0
        ImageDraw.Draw(canvas).rectangle(_box(join - sq / 2, cy - sq / 2, join + sq / 2, cy + sq / 2), fill=IKB)
        return canvas

    x0, top, bottom, join, t, cy, r_out, r_in = (m[k] for k in ("x0", "top", "bottom", "join", "t", "cy", "r_out", "r_in"))

    if detail == "sm":
        # 32–64 px: slightly stronger ink, fewer pleats, thicker crease marks.
        x0, top, bottom, join, t = 138.0, 180.0, 844.0, 494.0, 90.0
        cy = (top + bottom) / 2.0
        r_out = (bottom - top) / 2.0
        r_in = r_out - t

    # 1. Full ink silhouette, then knock out its D-shaped counter.
    outer = _d_outer(join, cy, x0, top, bottom, join, t)
    canvas.paste(INK, (0, 0), outer)
    inner = _mask(0)
    di = ImageDraw.Draw(inner)
    di.rectangle(_box(x0 + t, top + t, join, bottom - t), fill=255)
    di.pieslice(_box(join - r_in, cy - r_in, join + r_in, cy + r_in), start=-90, end=90, fill=255)
    canvas.paste(PAPER_WHITE, (0, 0), inner)

    # 2. Folded fan fills the bowl's counter with alternating paper lights.
    fan = _mask(0)
    df = ImageDraw.Draw(fan)
    if detail == "sm":
        sectors = [(-90, -30, PAPER_WHITE), (-30, 30, PAPER_SHADE), (30, 90, PAPER_WHITE)]
        crease_angles = [-30, 30]
        crease_w = 18.0
        crease_span = r_in - 2.0
    else:
        sectors = [(-90, -60, PAPER_WHITE), (-60, -30, PAPER_SHADE), (-30, 0, PAPER_WHITE),
                   (0, 30, PAPER_SHADE), (30, 60, PAPER_WHITE), (60, 90, PAPER_SHADE)]
        crease_angles = [-60, -30, 0, 30, 60]
        crease_w = 8.0
        crease_span = r_in + 2.0
    # Fill all wedges on the paper-white layer using an RGB strip clipped by the fan mask.
    strip = Image.new("RGB", (R, R), PAPER_WHITE)
    ds = ImageDraw.Draw(strip)
    for a0, a1, col in sectors:
        ds.pieslice(_box(join - r_in, cy - r_in, join + r_in, cy + r_in), start=a0, end=a1, fill=col)
    fan = ImageChops.multiply(inner, _half_disc_mask(join, cy, r_in, -90, 90))
    # Clip the strip to the right-hand semicircle of the counter.
    rgb_fan = Image.new("RGB", (R, R), PAPER_WHITE)
    rgb_fan.paste(strip, (0, 0), fan)
    canvas.paste(rgb_fan, (0, 0), fan)

    # 3. Ink creases radiating from the IKB seal, drawn over the paper folds.
    dc = ImageDraw.Draw(canvas)
    for ang in crease_angles:
        a = math.radians(ang)
        ex, ey = join + math.cos(a) * crease_span, cy + math.sin(a) * crease_span
        dc.line([(_i(join), _i(cy)), (_i(ex), _i(ey))], fill=INK, width=max(1, _i(crease_w)))
    # Spine rule separating the flat page margin from the folded fan.
    dc.line([(_i(join), _i(top + t)), (_i(join), _i(bottom - t))], fill=INK, width=max(1, _i(crease_w)))

    # 4. One small IKB square as the pivot / printer's seal.
    if detail == "sm":
        sq = 128.0
    else:
        sq = 104.0
    seal = _mask(0)
    ImageDraw.Draw(seal).rectangle(_box(join - sq / 2, cy - sq / 2, join + sq / 2, cy + sq / 2), fill=255)
    # Tiny paper rim makes the square sit cleanly on both light and shaded folds.
    rim = 0.0 if detail == "xs" else (10.0 if detail == "lg" else 7.0)
    if rim > 0:
        rim_mask = _mask(0)
        ImageDraw.Draw(rim_mask).rectangle(_box(join - sq / 2 - rim, cy - sq / 2 - rim, join + sq / 2 + rim, cy + sq / 2 + rim), fill=255)
        canvas.paste(PAPER_WHITE, (0, 0), ImageChops.multiply(rim_mask, inner))
    canvas.paste(IKB, (0, 0), seal)
    return canvas


RENDERERS = {"b1": render_b1, "b2": render_b2, "b3": render_b3}
DETAIL_BY_SIZE = {256: "lg", 128: "lg", 64: "sm", 48: "sm", 32: "sm", 24: "xs", 16: "xs"}


@lru_cache(maxsize=None)
def render_icon(piece: str, size: int, detail: str | None = None) -> Image.Image:
    """Render a transparent-corner, rounded-square icon at exact pixel dimensions."""
    # 256/128 share the untouched large master so the comparison board is a
    # true reduction of the delivered artwork, not a separate drawing.
    if detail is None and size in (256, 128):
        return render_icon(piece, 1024, "lg").resize((size, size), Image.Resampling.LANCZOS)
    if detail is None:
        detail = "lg" if size >= 128 else DETAIL_BY_SIZE.get(size, "sm")
    canvas = RENDERERS[piece](detail)
    alpha = _tile_mask()
    rgba = canvas.convert("RGBA")
    rgba.putalpha(alpha)
    return rgba.resize((size, size), Image.Resampling.LANCZOS)


# ---------------------------------------------------------------------------
# Specimen board — 1600 × 1000, all preview icons at actual pixels ×1.
# ---------------------------------------------------------------------------
BOARD_W, BOARD_H = 1600, 1000
BOARD_BG = (244, 239, 229)
BOARD_INK = (22, 23, 26)
BOARD_MUTED = (110, 103, 92)
BOARD_RULE = (204, 194, 177)
PANEL_LIGHT = (255, 253, 248)
PANEL_LIGHT_BORDER = (228, 220, 207)
PANEL_DARK = (21, 23, 28)
PANEL_DARK_BORDER = (45, 49, 58)
LABEL_LIGHT = (112, 105, 95)
LABEL_DARK = (174, 169, 158)

FONT_DIRS = [Path(r"C:\Windows\Fonts"), OUT / "fonts", Path("/usr/share/fonts/truetype/dejavu")]
FONT_FILES = {
    "cn_regular": ["SourceHanSansCN-Regular.otf", "NotoSansCJK-Regular.otf", "msyh.ttc", "simsun.ttc"],
    "cn_medium": ["SourceHanSansCN-Medium.otf", "NotoSansCJK-Medium.otf", "msyh.ttc"],
    "cn_bold": ["SourceHanSansCN-Bold.otf", "NotoSansCJK-Bold.otf", "msyhbd.ttc"],
    "cn_heavy": ["SourceHanSansCN-Heavy.otf", "NotoSansCJK-Black.otf", "msyhbd.ttc"],
    "latin": ["bahnschrift.ttf", "segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"],
    "latin_regular": ["segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"],
    "mono": ["consola.ttf", "cour.ttf", "DejaVuSansMono.ttf"],
}


@lru_cache(maxsize=None)
def font_path(key: str) -> str:
    for d in FONT_DIRS:
        for name in FONT_FILES[key]:
            p = d / name
            if p.is_file():
                return str(p)
    raise FileNotFoundError(f"找不到字体组 {key}；请安装思源黑体/Noto Sans CJK 或放入 fonts 目录")


@lru_cache(maxsize=None)
def font(key: str, size: int) -> ImageFont.FreeTypeFont:
    return ImageFont.truetype(font_path(key), size=size)


def _text_w(draw: ImageDraw.ImageDraw, text: str, fnt: ImageFont.FreeTypeFont, tracking: float = 0.0) -> float:
    if not tracking:
        return draw.textlength(text, font=fnt)
    return sum(draw.textlength(ch, font=fnt) for ch in text) + tracking * max(0, len(text) - 1)


def draw_text(draw: ImageDraw.ImageDraw, xy: tuple[float, float], text: str, fnt: ImageFont.FreeTypeFont,
              fill: tuple[int, ...], tracking: float = 0.0) -> float:
    x, y = xy
    if not tracking:
        draw.text((x, y), text, font=fnt, fill=fill)
        return x + draw.textlength(text, font=fnt)
    for ch in text:
        draw.text((x, y), ch, font=fnt, fill=fill)
        x += draw.textlength(ch, font=fnt) + tracking
    return x


SCHEMES = [
    dict(
        key="b1", no="01", cn="对位圆舞", en="COUNTERPOINT",
        lines=["暖纸上落一枚巨大 IKB 蓝圆，", "墨色 D 与圆相遇处转为纸白，", "让字形与色块彼此让位。"],
        short="蓝圆与墨 D 借纸白让位，三色互为图底。",
        file="b1-counterpoint-1024.png",
    ),
    dict(
        key="b2", no="02", cn="蓝带穿行", en="DIAGONAL DISPATCH",
        lines=["一道 IKB 斜带自左上贯向右下，", "墨色 D 完整立于其前，", "以一道纸白留缝拉开层次。"],
        short="IKB 斜带从墨 D 身后穿过，以纸白留缝分层。",
        file="b2-diagonal-dispatch-1024.png",
    ),
    dict(
        key="b3", no="03", cn="折页成章", en="FOLIO IN FOLD",
        lines=["墨线勾出克制的 D 形页框，", "素白折扇在字腔内展开，", "一枚 IKB 小方印压住轴心。"],
        short="纸页折扇收入 D 形墨线轮廓，蓝方印压住轴心。",
        file="b3-folio-in-fold-1024.png",
    ),
]


def _paste_icon(board: Image.Image, icon: Image.Image, xy: tuple[int, int]) -> None:
    board.paste(icon, xy, icon)


def _draw_size_label(draw: ImageDraw.ImageDraw, x: int, baseline_y: int, n: int, color: tuple[int, int, int]) -> None:
    f = font("mono", 12)
    s = f"{n} px"
    draw.text((x, baseline_y), s, font=f, fill=color, anchor="ls")


def _draw_panel(board: Image.Image, draw: ImageDraw.ImageDraw, piece: str, x: int, y: int, w: int, h: int, dark: bool) -> None:
    if dark:
        fill, border, label = PANEL_DARK, PANEL_DARK_BORDER, LABEL_DARK
    else:
        fill, border, label = PANEL_LIGHT, PANEL_LIGHT_BORDER, LABEL_LIGHT
    draw.rounded_rectangle((x, y, x + w - 1, y + h - 1), radius=18, fill=fill, outline=border, width=1)

    # Panel header
    f_head = font("cn_medium", 14)
    f_lat = font("latin", 11)
    dot_color = IKB if not dark else (112, 141, 255)
    draw.ellipse((x + 22, y + 19, x + 28, y + 25), fill=dot_color)
    draw_text(draw, (x + 36, y + 12), "浅色界面" if not dark else "深色界面", f_head, label)
    draw_text(draw, (x + 114, y + 14), "LIGHT" if not dark else "DARK", f_lat, label, tracking=1.6)
    draw_text(draw, (x + w - 150, y + 15), "实际像素 ×1", font("cn_regular", 12), label)

    # 256 — hero
    ix = x + 22
    iy = y + 38
    _paste_icon(board, render_icon(piece, 256), (ix, iy))
    _draw_size_label(draw, ix, iy + 256 + 22, 256, label)

    # Right-hand group
    rx = x + 22 + 256 + 22
    r_top = y + 36
    # 128
    _paste_icon(board, render_icon(piece, 128), (rx, r_top))
    _draw_size_label(draw, rx, r_top + 128 + 15, 128, label)
    # 64 and 48, top-aligned
    row2_y = r_top + 128 + 20
    _paste_icon(board, render_icon(piece, 64), (rx, row2_y))
    _paste_icon(board, render_icon(piece, 48), (rx + 72, row2_y))
    _draw_size_label(draw, rx, row2_y + 64 + 15, 64, label)
    _draw_size_label(draw, rx + 72, row2_y + 64 + 15, 48, label)
    # 32 and 16, bottom-aligned on a shared optical baseline
    base_y = row2_y + 64 + 24 + 32
    _paste_icon(board, render_icon(piece, 32), (rx, base_y - 32))
    _paste_icon(board, render_icon(piece, 16), (rx + 44, base_y - 16))
    _draw_size_label(draw, rx, base_y + 14, 32, label)
    _draw_size_label(draw, rx + 44, base_y + 14, 16, label)


def build_preview() -> Image.Image:
    board = Image.new("RGB", (BOARD_W, BOARD_H), BOARD_BG)
    draw = ImageDraw.Draw(board)
    left, right = 52, 1548
    col_xs = [52, 560, 1068]
    col_w = 480

    # ---- Masthead ---------------------------------------------------------
    draw.rectangle((left, 34, left + 11, 45), fill=IKB)
    draw_text(draw, (left + 22, 30), "DMASTER", font("latin", 15), BOARD_INK, tracking=2.4)
    draw_text(draw, (left + 136, 31), "/", font("latin_regular", 14), BOARD_MUTED)
    draw_text(draw, (left + 154, 30), "BRAND ICON STUDIES", font("latin", 15), BOARD_INK, tracking=2.0)
    draw_text(draw, (left + 386, 31), "/", font("latin_regular", 14), BOARD_MUTED)
    draw_text(draw, (left + 404, 30), "LAB B  ·  SWISS POSTER EDITORIAL", font("latin", 15), IKB, tracking=1.8)

    draw_text(draw, (left - 2, 54), "纸、墨、蓝的三种秩序", font("cn_bold", 46), BOARD_INK)
    # Right-aligned deck
    t1 = "瑞士国际主义海报 × 精致编辑感"
    f_deck = font("cn_medium", 18)
    draw.text((right, 62), t1, font=f_deck, fill=BOARD_INK, anchor="ra")
    t2 = "三套全新图标提案  ·  同一记号在浅色与深色界面中接受检验"
    draw.text((right, 91), t2, font=font("cn_regular", 15), fill=BOARD_MUTED, anchor="ra")
    draw.line((left, 124, right, 124), fill=BOARD_INK, width=2)
    draw.line((left, 129, right, 129), fill=BOARD_RULE, width=1)

    # ---- Three editorial columns -----------------------------------------
    title_y = 145
    panel_y = 282
    panel_h = 324
    for i, sc in enumerate(SCHEMES):
        x = col_xs[i]
        # Index and english kicker
        draw_text(draw, (x, title_y), sc["no"], font("latin", 18), IKB, tracking=1.0)
        draw.line((x + 35, title_y + 12, x + 54, title_y + 12), fill=IKB, width=1)
        draw_text(draw, (x + 63, title_y + 1), sc["en"], font("latin", 13), BOARD_MUTED, tracking=1.8)
        # Chinese name
        draw_text(draw, (x - 2, title_y + 23), sc["cn"], font("cn_bold", 30), BOARD_INK)
        # Description lines
        f_desc = font("cn_regular", 16)
        for j, line in enumerate(sc["lines"]):
            draw.text((x, title_y + 64 + j * 21), line, font=f_desc, fill=BOARD_MUTED)

        # Panels
        _draw_panel(board, draw, sc["key"], x, panel_y, col_w, panel_h, dark=False)
        _draw_panel(board, draw, sc["key"], x, panel_y + panel_h + 14, col_w, panel_h, dark=True)

    # ---- Footer -----------------------------------------------------------
    fy = 959
    draw.line((left, fy, right, fy), fill=BOARD_RULE, width=1)
    draw_text(draw, (left, fy + 11), "比例说明", font("cn_medium", 13), BOARD_INK)
    draw.text((left + 66, fy + 11), "全部图标按标注的实际像素 1:1 展示；小尺寸使用加粗墨线、减少折线、放大蓝方印的专用简化稿。", font=font("cn_regular", 13), fill=BOARD_MUTED)
    draw.text((right, fy + 12), "LAB B  /  01—03", font=font("latin", 12), fill=BOARD_MUTED, anchor="ra")
    return board


# ---------------------------------------------------------------------------
# Quality checks + optional 16 px zoom sheet
# ---------------------------------------------------------------------------
def _alpha_bbox(icon: Image.Image) -> tuple[int, int, int, int]:
    return icon.getchannel("A").getbbox() or (0, 0, 0, 0)


def build_qa(icons: list[Image.Image], preview: Image.Image) -> Image.Image:
    """Inspection sheet: actual 16/24/32 px plus nearest-neighbour magnified views."""
    W, H = 1280, 560
    bg = (244, 239, 229)
    out = Image.new("RGB", (W, H), bg)
    d = ImageDraw.Draw(out)
    d.rectangle((44, 32, 55, 43), fill=IKB)
    draw_text(d, (68, 26), "DMASTER  /  LAB B  /  SMALL-SIZE PROOF", font("latin", 15), BOARD_INK, tracking=1.8)
    d.text((44, 57), "小尺寸自检：实际 16 / 24 / 32 px，以及最近邻像素放大", font=font("cn_bold", 30), fill=BOARD_INK)
    d.text((44, 103), "放大图用最近邻插值，保留真实像素格；未做额外锐化或重采样。", font=font("cn_regular", 15), fill=BOARD_MUTED)
    d.line((44, 132, W - 44, 132), fill=BOARD_INK, width=2)

    for i, sc in enumerate(SCHEMES):
        x = 44 + i * 402
        d.text((x, 150), f"{sc['no']}  {sc['cn']}", font=font("cn_bold", 23), fill=BOARD_INK)
        # Light + dark actual-size strip
        d.rounded_rectangle((x, 192, x + 372, 260), radius=12, fill=PANEL_LIGHT, outline=PANEL_LIGHT_BORDER)
        d.rounded_rectangle((x, 270, x + 372, 338), radius=12, fill=PANEL_DARK, outline=PANEL_DARK_BORDER)
        for row_y, dark in ((192, False), (270, True)):
            label_col = LABEL_DARK if dark else LABEL_LIGHT
            cx = x + 22
            for n in (16, 24, 32):
                icon = render_icon(sc["key"], n)
                _paste_icon(out, icon, (cx, row_y + (54 - n) // 2))
                f = font("mono", 12)
                d.text((cx, row_y + 51), str(n), font=f, fill=label_col, anchor="ms")
                cx += n + 88
            note = "深底实测" if dark else "浅底实测"
            d.text((x + 350, row_y + 52), note, font=font("cn_regular", 12), fill=label_col, anchor="rs")
        # Magnified 16 → 176 (11×) and 32 → 192 (6×), nearest neighbour
        big16 = render_icon(sc["key"], 16).resize((176, 176), Image.Resampling.NEAREST)
        big32 = render_icon(sc["key"], 32).resize((192, 192), Image.Resampling.NEAREST)
        # checker mount for transparency
        mag_top = 342
        for by in range(mag_top, mag_top + 176, 11):
            for bx in range(x, x + 176, 11):
                d.rectangle((bx, by, min(bx + 10, x + 175), min(by + 10, mag_top + 175)),
                            fill=(237, 232, 222) if ((bx - x) // 11 + (by - mag_top) // 11) % 2 == 0 else (251, 248, 242))
        out.paste(big16, (x, mag_top), big16)
        out.paste(big32, (x + 184, mag_top), big32)
        d.text((x, 550), "16 px → 11×", font=font("mono", 12), fill=BOARD_MUTED, anchor="ls")
        d.text((x + 184, 550), "32 px → 6×", font=font("mono", 12), fill=BOARD_MUTED, anchor="ls")
    out.save(OUT / "qa-b.png", optimize=True)
    return out


def main() -> None:
    ap = argparse.ArgumentParser(description="Generate DMaster LAB B icon candidates.")
    ap.add_argument("--no-qa", action="store_true", help="skip qa-b.png")
    args = ap.parse_args()

    # Emit 1024 px masters (RGBA, transparent corners).
    for sc in SCHEMES:
        master = render_icon(sc["key"], 1024, "lg")
        assert master.size == (1024, 1024) and master.mode == "RGBA"
        master.save(OUT / sc["file"], optimize=True)
        print(f"saved {sc['file']} | {master.size} {master.mode} | alpha bbox {_alpha_bbox(master)}")

    preview = build_preview()
    preview.save(OUT / "preview-b.png", optimize=True)
    print("saved preview-b.png |", preview.size)

    if not args.no_qa:
        icons = [render_icon(sc["key"], 16) for sc in SCHEMES]
        build_qa(icons, preview)
        print("saved qa-b.png | 1280x560")


if __name__ == "__main__":
    main()
