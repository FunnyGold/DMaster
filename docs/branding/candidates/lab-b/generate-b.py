#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
DMaster · Brand icon studies · LAB B
Swiss Poster / Editorial direction, DOWNLOAD-FIRST — reproducible Pillow + NumPy generator.

Three directions:
    b1  Blue Landing    — IKB disc receiving an ink down arrow through a paper keyline.
    b2  Diving Ribbon   — IKB diagonal ribbon bends into a down arrow over an ink landing bar.
    b3  Folded Descent  — two-sided origami arrow, paper white / IKB, ink outline and fold crease.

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
from functools import lru_cache
from pathlib import Path

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFont

OUT = Path(__file__).resolve().parent
S = 1024                         # logical design grid
SS = 4                           # supersampling factor for vector-like antialiasing
R = S * SS

# ---------------------------------------------------------------------------
# Palette — warm paper, paper white, ink black, IKB blue. Download first.
# ---------------------------------------------------------------------------
PAPER = (243, 234, 216)          # warm paper
PAPER_WHITE = (255, 251, 241)    # clean paper white
PAPER_TILE = (246, 240, 228)     # slightly lighter warm stock for B3
INK = (20, 21, 24)               # near-black ink
IKB = (19, 52, 229)              # International Klein Blue, screen-tuned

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


def _polygon_mask(points: list[tuple[float, float]]) -> Image.Image:
    m = _mask(0)
    ImageDraw.Draw(m).polygon([(_i(x), _i(y)) for x, y in points], fill=255)
    return m


def _disc_mask(cx: float, cy: float, r: float) -> Image.Image:
    m = _mask(0)
    ImageDraw.Draw(m).ellipse(_box(cx - r, cy - r, cx + r, cy + r), fill=255)
    return m


def _expanded_polygon_mask(points: list[tuple[float, float]], pad: float, steps: int = 48) -> Image.Image:
    """Rounded expansion of a polygon by `pad` grid units (Minkowski sum with a disc)."""
    m = _mask(0)
    d = ImageDraw.Draw(m)
    angles = np.linspace(0.0, 2.0 * math.pi, steps, endpoint=False)
    for dx, dy in zip(np.cos(angles) * pad, np.sin(angles) * pad):
        d.polygon([(_i(x + dx), _i(y + dy)) for x, y in points], fill=255)
    return m


def _arrow_points(cx: float, top: float, shaft_hw: float, shoulder_y: float,
                  head_hw: float, tip_y: float) -> list[tuple[float, float]]:
    """A crisp downward arrow: rectangular shaft + triangular head."""
    return [(cx - shaft_hw, top), (cx + shaft_hw, top), (cx + shaft_hw, shoulder_y),
            (cx + head_hw, shoulder_y), (cx, tip_y), (cx - head_hw, shoulder_y),
            (cx - shaft_hw, shoulder_y)]


@lru_cache(maxsize=None)
def _b1_geometry(detail: str) -> tuple[Image.Image, Image.Image, Image.Image]:
    """B1 · Blue Landing: the disc is the destination, the down arrow is the hero."""
    if detail == "xs":
        # 16–24 px: wider arrow, stronger keyline, disc almost fills the tile.
        disc = _disc_mask(512.0, 512.0, 382.0)
        # Centred on the disc / tile axis; optical vertical position raised 5px.
        arrow = _arrow_points(512.0, 103.0, 88.0, 553.0, 224.0, 887.0)
        halo = 38.0
    elif detail == "sm":
        disc = _disc_mask(512.0, 512.0, 372.0)
        arrow = _arrow_points(512.0, 117.0, 70.0, 563.0, 200.0, 859.0)
        halo = 31.0
    else:
        disc = _disc_mask(512.0, 512.0, 370.0)
        arrow = _arrow_points(512.0, 119.0, 64.0, 561.0, 190.0, 857.0)
        halo = 25.0
    arrow_mask = _polygon_mask(arrow)
    paper_keyline = _expanded_polygon_mask(arrow, halo)
    return disc, paper_keyline, arrow_mask


def render_b1(detail: str = "lg") -> Image.Image:
    """B1 · Blue Landing — IKB disc receiving an ink arrow, separated by a paper keyline."""
    canvas = Image.new("RGB", (R, R), PAPER)
    disc, paper_keyline, arrow = _b1_geometry(detail)
    canvas.paste(IKB, (0, 0), disc)
    canvas.paste(PAPER, (0, 0), paper_keyline)
    canvas.paste(INK, (0, 0), arrow)
    return canvas


@lru_cache(maxsize=None)
def _b2_geometry(detail: str) -> tuple[list[tuple[float, float]], tuple[float, float, float, float, float]]:
    """B2 · Diving Ribbon: one IKB shape = diagonal ribbon bending into a down arrow + ink tray."""
    if detail == "xs":
        top, base_y, tip_y, hx, head_hw, top_hw = 100.0, 552.0, 838.0, 582.0, 300.0, 106.0
        tray = (368.0, 902.0, 796.0, 972.0, 24.0)
    elif detail == "sm":
        top, base_y, tip_y, hx, head_hw, top_hw = 98.0, 554.0, 848.0, 582.0, 292.0, 100.0
        tray = (358.0, 906.0, 806.0, 968.0, 22.0)
    else:
        top, base_y, tip_y, hx, head_hw, top_hw = 100.0, 556.0, 846.0, 582.0, 286.0, 88.0
        tray = (356.0, 906.0, 808.0, 964.0, 22.0)
    # The shaft centre travels down-right at 3:4; the head then points straight down.
    top_cx = hx - (base_y - top) * 0.75
    arrow = [(top_cx - top_hw, top), (top_cx + top_hw, top),
             (hx + top_hw, base_y), (hx + head_hw, base_y), (hx, tip_y),
             (hx - head_hw, base_y), (hx - top_hw, base_y)]
    return arrow, tray


def render_b2(detail: str = "lg") -> Image.Image:
    """B2 · Diving Ribbon — diagonal IKB ribbon folds into a down arrow above an ink landing bar."""
    canvas = Image.new("RGB", (R, R), PAPER)
    d = ImageDraw.Draw(canvas)
    arrow, (x0, y0, x1, y1, r) = _b2_geometry(detail)
    d.polygon([(_i(x), _i(y)) for x, y in arrow], fill=IKB)
    d.rounded_rectangle(_box(x0, y0, x1, y1), radius=_i(r), fill=INK)
    return canvas


@lru_cache(maxsize=None)
def _b3_geometry(detail: str) -> tuple[list[tuple[float, float]], list[tuple[float, float]], float]:
    """B3 · Folded Descent: two-sided paper dart; parameters are (cx, top, shaft_hw, shoulder_y, head_hw, tip_y)."""
    if detail == "xs":
        # 16–24 px: simplify to one bold two-tone dart with a sturdier ink edge; no hairline crease.
        outer = _arrow_points(512.0, 70.0, 182.0, 468.0, 370.0, 958.0)
        inner = _arrow_points(512.0, 152.0, 122.0, 478.0, 290.0, 864.0)
        crease = 0.0
    elif detail == "sm":
        outer = _arrow_points(512.0, 82.0, 172.0, 480.0, 354.0, 938.0)
        inner = _arrow_points(512.0, 146.0, 122.0, 484.0, 300.0, 866.0)
        crease = 24.0
    else:
        outer = _arrow_points(512.0, 104.0, 160.0, 492.0, 334.0, 914.0)
        inner = _arrow_points(512.0, 148.0, 124.0, 488.0, 300.0, 866.0)
        crease = 12.0
    return outer, inner, crease


def render_b3(detail: str = "lg") -> Image.Image:
    """B3 · Folded Descent — an origami paper arrow, one side paper white, one side IKB."""
    canvas = Image.new("RGB", (R, R), PAPER_TILE)
    outer, inner, crease_w = _b3_geometry(detail)
    cx, tip_y = inner[4]
    top = inner[0][1]
    shaft_hw = inner[1][0] - cx
    shoulder_y = inner[2][1]
    head_hw = inner[3][0] - cx

    # Ink outline / backing silhouette.
    canvas.paste(INK, (0, 0), _polygon_mask(outer))

    # Folded paper dart: left face paper white, right face IKB.
    inner_mask = _polygon_mask(inner)
    canvas.paste(PAPER_WHITE, (0, 0), inner_mask)
    right = [(cx, top), (cx + shaft_hw, top), (cx + shaft_hw, shoulder_y),
             (cx + head_hw, shoulder_y), (cx, tip_y)]
    blue = ImageChops.multiply(_polygon_mask(right), inner_mask)
    canvas.paste(IKB, (0, 0), blue)

    # Ink crease along the centre fold. Dropped for 16–24 px to keep the colour split crisp.
    if crease_w > 0:
        ImageDraw.Draw(canvas).line([(_i(cx), _i(top)), (_i(cx), _i(tip_y))],
                                    fill=INK, width=max(1, _i(crease_w)))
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
        key="b1", no="01", cn="蓝盘落点", en="BLUE LANDING",
        lines=["IKB 大圆像一张接住下载的盘，", "墨色向下箭头穿过蓝面，", "以一圈纸白留缝把自己托出。"],
        short="蓝盘承接墨箭，以纸白留缝分层，第一眼就是下载。",
        file="b1-blue-landing-1024.png",
    ),
    dict(
        key="b2", no="02", cn="俯冲蓝带", en="DIVING RIBBON",
        lines=["IKB 蓝带自左上俯冲，", "在底部展开为宽大的下箭形，", "墨色托线如接收槽稳稳接住。"],
        short="斜向蓝带折成俯冲箭头，墨色托线接住落点。",
        file="b2-diving-ribbon-1024.png",
    ),
    dict(
        key="b3", no="03", cn="折纸成箭", en="FOLDED DESCENT",
        lines=["一张双面纸沿中缝折成下箭形，", "素白与 IKB 分居左右两翼，", "墨线勾边与折痕，轻而有方向。"],
        short="双面折纸沿中缝折成下箭形，素白与 IKB 各占一翼。",
        file="b3-folded-descent-1024.png",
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
    t2 = "三套下载优先的图标提案  ·  在浅色与深色界面中接受检验"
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
    draw.text((left + 66, fy + 11), "全部图标按标注的实际像素 1:1 展示；小尺寸使用加粗箭头、加宽留缝、去掉细折线的专用简化稿。", font=font("cn_regular", 13), fill=BOARD_MUTED)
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
