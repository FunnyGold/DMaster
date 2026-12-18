#!/usr/bin/env python3
"""DMaster · Swiss Paper 图标方向 Lab C 可复现生成脚本。

仅使用 Pillow + numpy 程序化绘制，不读取任何外部素材。
所有输出写入本脚本所在目录；不会改动 DMaster 生产文件或其进程。

运行：
    python generate-c.py
    python generate-c.py --icons-only
"""
from __future__ import annotations

import argparse
import math
from pathlib import Path

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parent

# ── Swiss Paper 色板 ────────────────────────────────────────────────────────
PAPER = (242, 238, 228)       # 暖纸 #F2EEE4
WHITE = (251, 248, 241)       # 纸白 #FBF8F1
INK = (19, 19, 18)            # 墨黑 #131312
IKB = (30, 62, 255)           # IKB  #1E3EFF

PALETTE = [
    ("暖纸", PAPER, "#F2EEE4", INK),
    ("纸白", WHITE, "#FBF8F1", INK),
    ("墨黑", INK, "#131312", WHITE),
    ("胶印蓝", IKB, "#1E3EFF", WHITE),
]

PROJECTS = [
    {
        "id": "c1",
        "file": "c1-paper-portal.png",
        "file512": "c1-paper-portal-512.png",
        "name": "纸间门廊",
        "latin": "PAPER PORTAL",
        "desc": "D 形纸门里，数据像纸片一样有序落下。",
    },
    {
        "id": "c2",
        "file": "c2-foldmark.png",
        "file512": "c2-foldmark-512.png",
        "name": "折页落签",
        "latin": "FOLDMARK",
        "desc": "一张纸折成向下的落签，明暗折面代替箭头。",
    },
    {
        "id": "c3",
        "file": "c3-paper-queue.png",
        "file512": "c3-paper-queue-512.png",
        "name": "纸页队列",
        "latin": "PAPER QUEUE",
        "desc": "四枚纸卡右移收窄，排成安静下行的队列。",
    },
]

MASTER = 1024
PREVIEW_W, PREVIEW_H = 1600, 1000

FONT_BOLD = Path("C:/Windows/Fonts/SourceHanSansCN-Bold.otf")
FONT_REG = Path("C:/Windows/Fonts/SourceHanSansCN-Regular.otf")
FONT_SEMI = Path("C:/Windows/Fonts/seguisb.ttf")
FONT_MONO = Path("C:/Windows/Fonts/consola.ttf")


# ── 基础几何 / 颜色工具（工作坐标始终是 1024 单位） ─────────────────────────
def _rgba(c, a=255):
    return (*c[:3], a)


def linear_gradient(R, c0, c1, p0=(0, 0), p1=(1024, 1024)):
    yy, xx = np.mgrid[0:R, 0:R].astype(np.float32)
    x0, y0 = p0[0] * R / 1024, p0[1] * R / 1024
    x1, y1 = p1[0] * R / 1024, p1[1] * R / 1024
    dx, dy = x1 - x0, y1 - y0
    t = np.clip(((xx - x0) * dx + (yy - y0) * dy) / (dx * dx + dy * dy + 1e-9), 0, 1)
    a = np.array(c0, dtype=np.float32)
    b = np.array(c1, dtype=np.float32)
    arr = a[None, None, :] + (b - a)[None, None, :] * t[:, :, None]
    return Image.fromarray(np.uint8(np.clip(np.rint(arr), 0, 255)), "RGB").convert("RGBA")


def scale_pts(pts, R):
    f = R / 1024
    return [(x * f, y * f) for x, y in pts]


def poly_mask(R, pts):
    m = Image.new("L", (R, R), 0)
    ImageDraw.Draw(m).polygon(scale_pts(pts, R), fill=255)
    return m


def round_poly_mask(R, pts, radii, steps=14):
    """圆角多边形。radii 可为数字，也可为逐顶点半径。"""
    if isinstance(radii, (int, float)):
        radii = [radii] * len(pts)
    out = []
    n = len(pts)
    for i, p in enumerate(pts):
        pv = pts[(i - 1) % n]
        nx = pts[(i + 1) % n]
        ax, ay = pv[0] - p[0], pv[1] - p[1]
        bx, by = nx[0] - p[0], nx[1] - p[1]
        la, lb = math.hypot(ax, ay), math.hypot(bx, by)
        r = radii[i]
        if r <= 0 or la == 0 or lb == 0:
            out.append(p)
            continue
        d = min(r, la * 0.45, lb * 0.45)
        sa = (p[0] + ax / la * d, p[1] + ay / la * d)
        sb = (p[0] + bx / lb * d, p[1] + by / lb * d)
        for j in range(steps + 1):
            t = j / steps
            u = 1 - t
            out.append((u * u * sa[0] + 2 * u * t * p[0] + t * t * sb[0],
                        u * u * sa[1] + 2 * u * t * p[1] + t * t * sb[1]))
    return poly_mask(R, out)


def rr_mask(R, box, radius):
    m = Image.new("L", (R, R), 0)
    f = R / 1024
    b = tuple(int(round(v * f)) for v in box)
    ImageDraw.Draw(m).rounded_rectangle(b, radius=int(round(radius * f)), fill=255)
    return m


def rect_mask(R, box):
    m = Image.new("L", (R, R), 0)
    f = R / 1024
    b = tuple(int(round(v * f)) for v in box)
    ImageDraw.Draw(m).rectangle(b, fill=255)
    return m


def ellipse_mask(R, box):
    m = Image.new("L", (R, R), 0)
    f = R / 1024
    b = tuple(int(round(v * f)) for v in box)
    ImageDraw.Draw(m).ellipse(b, fill=255)
    return m


def mask_union(*masks):
    out = masks[0]
    for m in masks[1:]:
        out = ImageChops.lighter(out, m)
    return out


def mask_sub(a, b):
    return ImageChops.subtract(a, b)


def mask_and(a, b):
    return ImageChops.multiply(a, b)


def mask_scale(m, op):
    return m.point(lambda v: int(round(v * op)))


def shifted_mask(m, dx, dy):
    R = m.width
    sx, sy = int(round(dx * R / 1024)), int(round(dy * R / 1024))
    out = Image.new("L", (R, R), 0)
    out.paste(m, (sx, sy))
    return out


def blurred(m, blur):
    if blur <= 0:
        return m
    return m.filter(ImageFilter.GaussianBlur(blur))


def paste_mask(base, grad, mask):
    return Image.composite(grad, base, mask)


def paste_color(base, color, mask):
    return Image.composite(Image.new("RGBA", base.size, (*color, 255)), base, mask)


def add_shadow(base, mask, R, dx=0, dy=16, blur=24, color=INK, op=0.25):
    m = blurred(shifted_mask(mask, dx, dy), blur * R / 1024)
    layer = Image.new("RGBA", (R, R), (*color, 0))
    layer.putalpha(mask_scale(m, op))
    return Image.alpha_composite(base, layer)


def add_grain(img, R, seed, sigma):
    """极轻的纸面颗粒：只影响不透明 tile 区域的亮度，不破坏透明边缘。"""
    if sigma <= 0 or R < 512:
        return img
    arr = np.asarray(img, dtype=np.float32).copy()
    rng = np.random.default_rng(seed)
    noise = rng.normal(0.0, sigma, (R, R, 1)).astype(np.float32)
    alpha = arr[:, :, 3:4] / 255.0
    arr[:, :, :3] = np.clip(arr[:, :, :3] + noise * alpha, 0, 255)
    return Image.fromarray(np.uint8(np.rint(arr)), "RGBA")


def downsample_rgba(img, size):
    """预乘 alpha 后 LANCZOS 缩小，避免旋转/半透明边缘出现黑边。"""
    if img.size == (size, size):
        return img
    arr = np.asarray(img.convert("RGBA"), dtype=np.float32) / 255.0
    pm = arr.copy()
    pm[:, :, :3] *= pm[:, :, 3:4]
    pm_img = Image.fromarray(np.uint8(np.clip(np.rint(pm * 255), 0, 255)), "RGBA")
    sm = pm_img.resize((size, size), Image.Resampling.LANCZOS)
    sm_arr = np.asarray(sm, dtype=np.float32) / 255.0
    sa = sm_arr[:, :, 3:4]
    rgb = np.where(sa > 1e-5, sm_arr[:, :, :3] / np.maximum(sa, 1e-5), 0)
    out = np.concatenate([np.clip(rgb, 0, 1), sa], axis=2)
    out_u8 = np.uint8(np.clip(np.rint(out * 255), 0, 255))
    # 清掉 LANCZOS 负瓣带来的 1/255 级极淡 alpha 振铃，让圆角外保持真正透明。
    out_u8[out_u8[:, :, 3] < 2] = 0
    return Image.fromarray(out_u8, "RGBA")


def tile_geometry(size):
    """小尺寸略微放大 tile 与圆角，给 16/24px 留出更多像素给主体。"""
    if size <= 24:
        return (30.0, 30.0, 994.0, 994.0), 252.0
    if size <= 32:
        return (44.0, 44.0, 980.0, 980.0), 238.0
    return (56.0, 56.0, 968.0, 968.0), 224.0


def base_tile(R, size, c_top, c_bot, direction=((120, 70), (900, 980))):
    box, radius = tile_geometry(size)
    m = rr_mask(R, box, radius)
    grad = linear_gradient(R, c_top, c_bot, direction[0], direction[1])
    tile = Image.new("RGBA", (R, R), (0, 0, 0, 0))
    return paste_mask(tile, grad, m), m


def finish_tile(tile, R, size, rim_alpha=36):
    box, radius = tile_geometry(size)
    f = R / 1024
    inset = 2.0
    b = (
        int(round((box[0] + inset) * f)),
        int(round((box[1] + inset) * f)),
        int(round((box[2] - inset) * f)),
        int(round((box[3] - inset) * f)),
    )
    ov = Image.new("RGBA", (R, R), (0, 0, 0, 0))
    ImageDraw.Draw(ov).rounded_rectangle(
        b,
        radius=max(1, int(round((radius - inset) * f))),
        outline=(255, 255, 255, rim_alpha),
        width=max(1, int(round(2.4 * f))),
    )
    return Image.alpha_composite(tile, ov)


def supersample_for(size):
    if size >= 1024:
        return 2
    if size >= 512:
        return 3
    if size >= 128:
        return 4
    if size >= 64:
        return 6
    return 8


# ── C1 · 纸间门廊 / PAPER PORTAL ────────────────────────────────────────────
def d_mask(R, left=254, join=436, cy=512, arc_r=346, lc=66):
    top, bottom = cy - arc_r, cy + arc_r
    stem = rr_mask(R, (left, top, join, bottom), lc)
    bowl = ellipse_mask(R, (join - arc_r, top, join + arc_r, bottom))
    return mask_union(stem, bowl)


def render_c1(size):
    ss = supersample_for(size)
    R = size * ss
    tiny = size <= 24

    # 暖纸底：与 Swiss Paper 的暖纸同族，右下略收暗，保留可折碰的厚度感。
    tile, tm = base_tile(R, size, (252, 249, 242), (237, 230, 216), ((120, 70), (910, 980)))
    tile = add_grain(tile, R, 101, 1.35)

    # 实心 IKB D 形门：无外框、无箭头，只用一把安静的蓝形成重量。
    dm = d_mask(R)
    if tiny:
        tile = add_shadow(tile, dm, R, dy=16, blur=16, color=(38, 30, 18), op=0.20)
    else:
        tile = add_shadow(tile, dm, R, dy=22, blur=24, color=(38, 30, 18), op=0.22)
    portal_grad = linear_gradient(R, (62, 90, 255), (20, 46, 224), (260, 180), (780, 860))
    tile = paste_mask(tile, portal_grad, dm)

    # 顶部柔光：给平面一点纸面受光，不用粗描边。
    if not tiny:
        top_glow = linear_gradient(R, (170, 190, 255), (62, 90, 255), (0, 170), (0, 430))
        glow_mask = mask_and(dm, linear_gradient(R, (255, 255, 255), (0, 0, 0), (0, 165), (0, 470)).convert("L").point(lambda v: int(v * 0.22)))
        tile = paste_mask(tile, top_glow, glow_mask)

    # 门内纸片：宽条 → 中条 → 小方片，略向右汇聚；宽高递减形成下落的透视。
    if tiny:
        pieces = [
            ((380, 334, 644, 424), 44),
            ((482, 544, 580, 642), 32),
        ]
        for box, rad in pieces:
            m = rr_mask(R, box, rad)
            tile = paste_mask(tile, linear_gradient(R, (255, 252, 246), (243, 233, 214), (0, box[1]), (0, box[3])), m)
    else:
        pieces = [
            ((386, 316, 638, 378), 31),
            ((442, 462, 598, 524), 31),
            ((499, 610, 577, 690), 25),
        ]
        for box, rad in pieces:
            m = rr_mask(R, box, rad)
            tile = add_shadow(tile, m, R, dy=10, blur=12, color=(8, 22, 144), op=0.34)
            tile = paste_mask(tile, linear_gradient(R, (255, 253, 248), (242, 232, 214), (0, box[1]), (0, box[3])), m)

    # 裁回圆角 tile 自身：透明底只保留干净的圆角轮廓，不把投影带到图标外。
    tile.putalpha(tm)
    tile = finish_tile(tile, R, size, rim_alpha=44)
    return downsample_rgba(tile, size)


# ── C2 · 折页落签 / FOLDMARK ───────────────────────────────────────────────
def c2_geometry(R, size):
    tiny = size <= 24
    if tiny:
        pts = [(282, 170), (512, 242), (742, 170), (802, 660), (512, 862), (222, 660)]
        radii = [22, 16, 22, 26, 26, 26]
    else:
        pts = [(298, 196), (512, 258), (726, 196), (772, 650), (512, 836), (252, 650)]
        radii = [14, 10, 14, 18, 18, 18]
    whole = round_poly_mask(R, pts, radii)
    mid = R // 2
    lclip = Image.new("L", (R, R), 0)
    lclip.paste(255, (0, 0, mid, R))
    rclip = Image.new("L", (R, R), 0)
    rclip.paste(255, (mid, 0, R, R))
    return whole, mask_and(whole, lclip), mask_and(whole, rclip), pts


def render_c2(size):
    ss = supersample_for(size)
    R = size * ss
    tiny = size <= 24

    # 墨黑底：比纯黑略抬一点蓝灰，深色对比板上仍有可见的墨块边缘。
    tile, tm = base_tile(R, size, (45, 47, 51), (20, 21, 24), ((150, 80), (880, 980)))
    tile = add_grain(tile, R, 202, 0.9)

    whole, left_m, right_m, pts = c2_geometry(R, size)
    if tiny:
        tile = add_shadow(tile, whole, R, dy=18, blur=16, color=(0, 0, 0), op=0.42)
    else:
        tile = add_shadow(tile, whole, R, dy=26, blur=30, color=(0, 0, 0), op=0.52)

    blue = linear_gradient(R, (64, 96, 255), (21, 46, 222), (300, 190), (520, 840))
    paper = linear_gradient(R, (255, 253, 247), (228, 217, 197), (710, 200), (540, 800))
    tile = paste_mask(tile, blue, left_m)
    tile = paste_mask(tile, paper, right_m)

    if not tiny:
        # 折脊：蓝面一线亮、纸面一线轻影；正脊让两块面像真的在中线折起。
        ridge_l = mask_and(whole, rect_mask(R, (500, 240, 512, 850)))
        ridge_r = mask_and(whole, rect_mask(R, (512, 240, 529, 850)))
        tile = paste_color(tile, (205, 220, 255), mask_scale(ridge_l, 0.26))
        tile = paste_color(tile, (62, 52, 36), mask_scale(ridge_r, 0.20))

        # 左上小折光，像折痕接住了窗光；克制，不做高光描边。
        sheen = mask_and(left_m, poly_mask(R, [(298, 196), (512, 258), (512, 346)]))
        sheen = mask_and(sheen, poly_mask(R, [(312, 204), (512, 264), (512, 330)]))
        tile = paste_color(tile, (182, 202, 255), mask_scale(sheen, 0.20))

        # 纸面顶缘一点暖白，强化纸张厚度。
        edge = mask_and(right_m, poly_mask(R, [(520, 262), (724, 203), (719, 224), (523, 282)]))
        tile = paste_color(tile, (255, 255, 250), mask_scale(edge, 0.22))

    tile.putalpha(tm)
    tile = finish_tile(tile, R, size, rim_alpha=36)
    return downsample_rgba(tile, size)


# ── C3 · 纸页队列 / PAPER QUEUE ─────────────────────────────────────────────
def render_c3(size):
    ss = supersample_for(size)
    R = size * ss
    tiny = size <= 24

    tile, tm = base_tile(R, size, (252, 249, 242), (237, 230, 216), ((120, 70), (910, 980)))
    tile = add_grain(tile, R, 303, 1.35)

    if tiny:
        cards = [
            (284, 129, 384, 148, 64, (41, 42, 41), (16, 17, 16)),
            (384, 335, 308, 148, 58, (66, 96, 255), (22, 49, 234)),
            (484, 541, 232, 148, 52, (41, 42, 41), (16, 17, 16)),
            (584, 747, 156, 148, 46, (66, 96, 255), (22, 49, 234)),
        ]
    else:
        cards = [
            (278, 174, 358, 136, 58, (40, 41, 40), (15, 16, 15)),
            (362, 354, 310, 136, 54, (64, 94, 255), (21, 48, 231)),
            (446, 534, 262, 136, 50, (40, 41, 40), (15, 16, 15)),
            (530, 714, 214, 136, 46, (64, 94, 255), (21, 48, 231)),
        ]

    for x, y, w, h, rad, c_top, c_bot in cards:
        m = rr_mask(R, (x, y, x + w, y + h), rad)
        if not tiny:
            tile = add_shadow(tile, m, R, dy=16, blur=18, color=(46, 38, 24), op=0.24)
            # 底部很浅的暗边 + 顶部柔光，给纸卡一点被裁切的厚度。
            tile = paste_mask(tile, linear_gradient(R, c_top, c_bot, (x, y), (x + w * 0.35, y + h * 1.1)), m)
            hi = mask_and(m, rect_mask(R, (x + 8, y + 4, x + w - 8, y + 14)))
            tile = paste_color(tile, (255, 255, 255), mask_scale(hi, 0.065))
        else:
            tile = paste_mask(tile, linear_gradient(R, c_top, c_bot, (x, y), (x + w, y + h)), m)

    tile.putalpha(tm)
    tile = finish_tile(tile, R, size, rim_alpha=44)
    return downsample_rgba(tile, size)


RENDERERS = {"c1": render_c1, "c2": render_c2, "c3": render_c3}
_CACHE: dict[tuple[str, int], Image.Image] = {}


def get_icon(cid, size):
    key = (cid, int(size))
    if key not in _CACHE:
        _CACHE[key] = RENDERERS[cid](int(size))
    return _CACHE[key]


# ── 预览板 / QA 板辅助 ──────────────────────────────────────────────────────
def font(path, px):
    return ImageFont.truetype(str(path), int(round(px)))


def tracked_text(draw, xy, text, fnt, fill, tracking=0.0, anchor="la"):
    widths = [fnt.getlength(ch) for ch in text]
    total = sum(widths) + tracking * max(0, len(text) - 1)
    x, y = xy
    if anchor.startswith("r"):
        x -= total
    elif anchor.startswith("m"):
        x -= total / 2
    for ch, w in zip(text, widths):
        draw.text((x, y), ch, font=fnt, fill=fill, anchor="la")
        x += w + tracking
    return total


def composite_with_shadow(dest: Image.Image, icon: Image.Image, x: int, y: int, *, blur: float, offset_y: float, opacity: float, color=(0, 0, 0)):
    """把带透明底的图标放到预览板上，并在其后加克制的投影（只影响预览板）。"""
    pad = int(math.ceil(blur * 3 + abs(offset_y) + 6))
    w, h = icon.size
    alpha = icon.getchannel("A")
    sm = Image.new("L", (w + 2 * pad, h + 2 * pad), 0)
    sm.paste(alpha, (pad, pad))
    sm = sm.filter(ImageFilter.GaussianBlur(blur))
    # offset
    sm2 = Image.new("L", sm.size, 0)
    sm2.paste(sm, (0, int(round(offset_y))))
    sm = sm2.point(lambda v: int(round(v * opacity)))
    shadow = Image.new("RGBA", sm.size, (*color, 0))
    shadow.putalpha(sm)
    dest.alpha_composite(shadow, (x - pad, y - pad))
    dest.alpha_composite(icon, (x, y))


def make_preview():
    scale = 2
    W, H = PREVIEW_W * scale, PREVIEW_H * scale
    bg = (232, 227, 216)  # 比暖纸略深一档的画板底，衬托三块暖纸 icon。
    board = Image.new("RGBA", (W, H), (*bg, 255))
    draw = ImageDraw.Draw(board)

    def S(v):
        return v * scale

    def rr(box, radius, fill=None, outline=None, width=1):
        draw.rounded_rectangle(tuple(int(round(S(v))) for v in box), radius=int(round(S(radius))),
                               fill=fill, outline=outline, width=max(1, int(round(S(width)))))

    # 画板底纹：极轻的暖纸颗粒，让整张板也有纸感。
    arr = np.asarray(board, dtype=np.float32).copy()
    rng = np.random.default_rng(909)
    noise = rng.normal(0, 1.0, (H, W, 1)).astype(np.float32)
    arr[:, :, :3] = np.clip(arr[:, :, :3] + noise, 0, 255)
    board = Image.fromarray(np.uint8(np.rint(arr)), "RGBA")
    draw = ImageDraw.Draw(board)

    # 顶部品牌行
    rr((48, 34, 62, 48), 3, fill=(*IKB, 255))
    f_over = font(FONT_SEMI, S(14.5))
    tracked_text(draw, (S(73), S(31)), "DMASTER  /  BRAND LAB — C", f_over, (64, 60, 52, 255), S(1.8))
    title_f = font(FONT_BOLD, S(52))
    draw.text((S(46), S(55)), "纸上的三种秩序", font=title_f, fill=(*INK, 255), anchor="la")
    sub_f = font(FONT_REG, S(16.5))
    draw.text((S(48), S(122)), "DMaster 图标提案 · 跳出“D + 箭头”的三种抽象品牌符号", font=sub_f, fill=(91, 86, 76, 255), anchor="la")

    # 右上色板
    f_pal_lbl = font(FONT_SEMI, S(12.5))
    tracked_text(draw, (S(1552), S(40)), "SWISS PAPER  /  04 COLORS", f_pal_lbl, (112, 106, 94, 255), S(1.5), anchor="ra")
    chip_w, chip_h, chip_gap = 110, 31, 10
    pal_x0 = 1552 - (4 * chip_w + 3 * chip_gap)
    f_hex = font(FONT_MONO, S(11.5))
    f_pal_cn = font(FONT_REG, S(11.5))
    for i, (cn, col, hx, txtcol) in enumerate(PALETTE):
        x = pal_x0 + i * (chip_w + chip_gap)
        y = 64
        outline = (19, 19, 18, 38) if i < 3 else None
        rr((x, y, x + chip_w, y + chip_h), 8, fill=(*col, 255), outline=outline, width=1)
        draw.text((S(x + chip_w / 2), S(y + chip_h / 2 - 1)), hx, font=f_hex, fill=(*txtcol, 255), anchor="mm")
        draw.text((S(x + 2), S(y + chip_h + 7)), cn, font=f_pal_cn, fill=(88, 83, 73, 255), anchor="la")

    # 三列
    cols_x = [48, 556, 1064]
    col_w = 488
    pane_h = 322
    light_y, dark_y = 262, 596
    light_fill = (*PAPER, 255)
    dark_fill = (*INK, 255)
    f_col_no = font(FONT_SEMI, S(13.5))
    f_sizes = font(FONT_MONO, S(12))
    f_name = font(FONT_BOLD, S(33))
    f_desc = font(FONT_REG, S(15.5))
    f_pane = font(FONT_MONO, S(10.8))

    for idx, (proj, cx) in enumerate(zip(PROJECTS, cols_x)):
        cid = proj["id"]
        # 列头
        tracked_text(draw, (S(cx + 2), S(161)), f"{idx + 1:02d}  /  {proj['latin']}", f_col_no, (*IKB, 255), S(1.8))
        tracked_text(draw, (S(cx + col_w - 2), S(163)), "256 · 128 · 64 · 48 · 32 · 16 px", f_sizes, (112, 106, 94, 255), S(0.2), anchor="ra")
        draw.text((S(cx + 1), S(178)), proj["name"], font=f_name, fill=(*INK, 255), anchor="la")
        draw.text((S(cx + 2), S(228)), proj["desc"], font=f_desc, fill=(83, 79, 70, 255), anchor="la")

        # 浅 / 深两块底板
        rr((cx, light_y, cx + col_w, light_y + pane_h), 24, fill=light_fill, outline=(216, 207, 190, 255), width=1)
        rr((cx, dark_y, cx + col_w, dark_y + pane_h), 24, fill=dark_fill, outline=(47, 47, 43, 255), width=1)
        draw.text((S(cx + 24), S(light_y + pane_h - 25)), "LIGHT  /  #F2EEE4", font=f_pane, fill=(92, 86, 75, 255), anchor="la")
        draw.text((S(cx + 24), S(dark_y + pane_h - 25)), "DARK  /  #131312", font=f_pane, fill=(170, 163, 148, 255), anchor="la")

        # 图标位置（相对 pane）
        placements = {
            "light": [
                (256, 20, 26, 10, 6, 0.17),
                (128, 319, 22, 6, 4, 0.17),
                (64, 317, 169, 4, 3, 0.16),
                (48, 401, 185, 3.5, 2.5, 0.15),
                (32, 348, 257, 3, 2, 0.14),
                (16, 402, 273, 2, 1.5, 0.13),
            ],
            "dark": [
                (256, 20, 26, 11, 7, 0.55),
                (128, 319, 22, 6, 4, 0.55),
                (64, 317, 169, 4, 3, 0.52),
                (48, 401, 185, 3.5, 2.5, 0.50),
                (32, 348, 257, 3, 2, 0.45),
                (16, 402, 273, 2, 1.5, 0.42),
            ],
        }
        for pane_name, py in (("light", light_y), ("dark", dark_y)):
            for sz, ox, oy, blur, off, op in placements[pane_name]:
                icon = get_icon(cid, sz)
                composite_with_shadow(board, icon, cx + ox, py + oy, blur=blur, offset_y=off, opacity=op, color=(0, 0, 0))

    # 底板标签放在图标之后重绘一次，避免极端情况下被大图标阴影压灰。
    draw = ImageDraw.Draw(board)
    for cx in cols_x:
        draw.text((S(cx + 24), S(light_y + pane_h - 25)), "LIGHT  /  #F2EEE4", font=f_pane, fill=(92, 86, 75, 255), anchor="la")
        draw.text((S(cx + 24), S(dark_y + pane_h - 25)), "DARK  /  #131312", font=f_pane, fill=(170, 163, 148, 255), anchor="la")

    # 页脚
    draw.line((S(48), S(934), S(1552), S(934)), fill=(203, 194, 177, 255), width=scale)
    f_foot = font(FONT_REG, S(12.5))
    draw.text((S(48), S(946)), "DMaster · 图标方向实验室 / C 组", font=f_foot, fill=(111, 105, 93, 255), anchor="la")
    draw.text((S(1552), S(946)), "程序化绘制 · 无外部素材 · 16–24 px 光学校正", font=f_foot, fill=(111, 105, 93, 255), anchor="ra")

    return board.convert("RGB").resize((PREVIEW_W, PREVIEW_H), Image.Resampling.LANCZOS)


def make_small_qa():
    """小尺寸自检板：1× 原始像素与最近邻整数放大并排，浅底/深底各一组。"""
    W, H = 1440, 804
    scale = 2
    bg = (232, 227, 216)
    board2 = Image.new("RGBA", (W * scale, H * scale), (*bg, 255))
    draw = ImageDraw.Draw(board2)

    def S(v):
        return v * scale

    def rr(box, radius, fill=None, outline=None, width=1):
        draw.rounded_rectangle(tuple(int(round(S(v))) for v in box), radius=int(round(S(radius))),
                               fill=fill, outline=outline, width=max(1, int(round(S(width)))))

    rr((44, 34, 58, 48), 3, fill=(*IKB, 255))
    tracked_text(draw, (S(69), S(31)), "DMASTER  /  LAB C  /  SMALL-SIZE CHECK", font(FONT_SEMI, S(14.5)), (64, 60, 52, 255), S(1.7))
    draw.text((S(42), S(54)), "小尺寸自检：16 · 24 · 32 px", font=font(FONT_BOLD, S(40)), fill=(*INK, 255), anchor="la")
    draw.text((S(44), S(111)), "上排为 1× 原始像素，下排为最近邻整数放大；浅底与深底各看一次，不为缩略图虚加细节。", font=font(FONT_REG, S(15.5)), fill=(91, 86, 76, 255), anchor="la")

    panel_y, split_y, pane_bottom = 146, 462, 746
    col_w, gap = 432, 24
    starts = [44, 44 + col_w + gap, 44 + 2 * (col_w + gap)]
    f_name = font(FONT_BOLD, S(28))
    muted_light = (98, 92, 81)
    muted_dark = (174, 167, 151)
    small = (16, 24, 32)
    zoom_specs = [(16, 6), (24, 4), (32, 3)]
    layout = []

    for proj, x in zip(PROJECTS, starts):
        # 上半浅暖纸、下半墨黑；接缝保持直角，卡片外轮廓依然圆角。
        rr((x, panel_y, x + col_w, pane_bottom), 24, fill=(247, 243, 235, 255), outline=(214, 205, 188, 255), width=1)
        draw.rounded_rectangle((S(x), S(split_y), S(x + col_w), S(pane_bottom)), radius=int(S(24)), fill=(*INK, 255))
        draw.rectangle((S(x), S(split_y), S(x + col_w), S(split_y + 28)), fill=(*INK, 255))
        tracked_text(draw, (S(x + 24), S(158)), f"{proj['id'].upper()}  /  {proj['latin']}", font(FONT_SEMI, S(12.5)), (*IKB, 255), S(1.5))
        draw.text((S(x + 23), S(175)), proj["name"], font=f_name, fill=(*INK, 255), anchor="la")

        for half in (0, 1):
            if half == 0:
                top = panel_y
                label_col = muted_light
                shadow_op = 0.17
                label1_y, base_y, label2_y, zoom_y = top + 81, top + 163, top + 192, top + 209
            else:
                top = split_y
                label_col = muted_dark
                shadow_op = 0.45
                tracked_text(draw, (S(x + 24), S(top + 15)), "ON INK  /  DEEP BACKGROUND", font(FONT_SEMI, S(11.5)), (158, 152, 138, 255), S(1.3))
                label1_y, base_y, label2_y, zoom_y = top + 41, top + 123, top + 149, top + 168

            draw.text((S(x + 27), S(label1_y)), "1×  原始像素", font=font(FONT_REG, S(12)), fill=(*label_col, 255), anchor="la")
            draw.text((S(x + 27), S(label2_y)), "放大观察  ·  16@6×  /  24@4×  /  32@3×", font=font(FONT_REG, S(11.5)), fill=(*label_col, 255), anchor="la")
            layout.append({
                "cid": proj["id"], "x": x, "half": half, "base_y": base_y,
                "zoom_y": zoom_y, "shadow_op": shadow_op, "border": (190, 181, 164) if half == 0 else (83, 80, 72),
                "label_col": label_col,
            })

    # 底板与文字先 2× 排版再缩回 1×；图标随后按 1× 原始像素直接贴图，
    # 保证自检板里的 16/24/32 px 不受画板降采样影响，放大块是严格最近邻。
    board = board2.convert("RGB").resize((W, H), Image.Resampling.LANCZOS).convert("RGBA")
    bdraw = ImageDraw.Draw(board)
    for item in layout:
        cid, x, half, base_y, zoom_y = item["cid"], item["x"], item["half"], item["base_y"], item["zoom_y"]
        xx = x + 30
        for sz in small:
            icon = get_icon(cid, sz)
            composite_with_shadow(board, icon, xx, base_y - sz, blur=1.8, offset_y=2, opacity=item["shadow_op"])
            bdraw = ImageDraw.Draw(board)
            bdraw.text((xx + sz / 2, base_y + 5), f"{sz}", font=font(FONT_MONO, 10.5), fill=(*item["label_col"], 255), anchor="ma")
            xx += 48 if sz == 16 else 54
        xx = x + 32
        for sz, k in zoom_specs:
            icon = get_icon(cid, sz)
            big = icon.resize((sz * k, sz * k), Image.Resampling.NEAREST)
            by = zoom_y + 96 - sz * k
            board.alpha_composite(big, (xx, by))
            bdraw = ImageDraw.Draw(board)
            bdraw.rectangle((xx - 1, by - 1, xx + sz * k, by + sz * k), outline=(*item["border"], 255), width=1)
            xx += 96 + 22
    return board.convert("RGB")

def write_masters():
    written = []
    for proj in PROJECTS:
        for sz, key in ((MASTER, "file"), (512, "file512")):
            icon = get_icon(proj["id"], sz)
            path = ROOT / proj[key]
            icon.save(path, "PNG", optimize=True)
            written.append(path)
    return written


def main():
    parser = argparse.ArgumentParser(description="生成 DMaster Lab C 图标候选与预览板")
    parser.add_argument("--icons-only", action="store_true", help="只生成三枚 1024 母版与三枚 512 导出")
    args = parser.parse_args()

    ROOT.mkdir(parents=True, exist_ok=True)
    for p in write_masters():
        im = Image.open(p)
        print(f"[icon] {p.name}: {im.width}x{im.height} {im.mode}, {p.stat().st_size:,} bytes")
    if args.icons_only:
        return

    preview = make_preview()
    p = ROOT / "preview-c.png"
    preview.save(p, "PNG", optimize=True)
    print(f"[board] {p.name}: {preview.width}x{preview.height} {preview.mode}, {p.stat().st_size:,} bytes")

    qa = make_small_qa()
    p = ROOT / "qa-small-sizes.png"
    qa.save(p, "PNG", optimize=True)
    print(f"[qa] {p.name}: {qa.width}x{qa.height} {qa.mode}, {p.stat().st_size:,} bytes")


if __name__ == "__main__":
    main()
