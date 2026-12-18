#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
DMaster 图标方向实验 A ——「现代圆角 / Swiss Paper」

仅使用 Python 标准库 + Pillow + numpy，在本地程序化绘制三套图标：
  A1 蓝港   IKB 圆角蓝底 + 纸白几何 D + 下箭头负空间
  A2 纸间风 暖纸卡片 + 墨黑斜体 D + IKB 斜向纸带
  A3 夜航蓝 深墨圆角底 + 暖纸 D + IKB 蓝点

运行：
  python generate-a.py
输出全部位于本文件所在目录（lab-a/），不会改动任何生产文件。
"""

from __future__ import annotations

import argparse
import json
import math
import os
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont


ROOT = Path(__file__).resolve().parent
W = H = 1024
SS = 4  # 形状蒙版超采样倍数

HEX = {
    "warm_paper": "#F2EEE4",
    "paper_white": "#FBF8F1",
    "ink": "#131312",
    "ikb": "#1E3EFF",
}

FONT_CANDIDATES = {
    "cn_bold": ["NotoSansCJK-Bold.otf", "SourceHanSansCN-Bold.otf", "msyhbd.ttc", "simhei.ttf"],
    "cn_med": ["NotoSansCJK-Medium.otf", "SourceHanSansCN-Medium.otf", "msyh.ttc", "simhei.ttf"],
    "cn_reg": ["NotoSansCJK-Regular.otf", "SourceHanSansCN-Regular.otf", "msyh.ttc", "simhei.ttf"],
    "latin": ["bahnschrift.ttf", "seguisb.ttf", "segoeuib.ttf", "arialbd.ttf"],
    "d_italic": ["georgiaz.ttf", "georgiai.ttf", "seguisbi.ttf", "arialbi.ttf"],
    "d_bold": ["georgiab.ttf", "segoeuibl.ttf", "arialbd.ttf"],
    "d_heavy": ["seguibl.ttf", "seguisb.ttf", "arialbd.ttf"],
}


def font_path(key: str) -> str:
    win = Path(os.environ.get("WINDIR", r"C:\Windows"))
    dirs = [win / "Fonts", Path("/usr/share/fonts"), Path("/System/Library/Fonts")]
    for name in FONT_CANDIDATES[key]:
        for d in dirs:
            p = d / name
            if p.exists():
                return str(p)
    raise FileNotFoundError(f"找不到字体 {key}: {FONT_CANDIDATES[key]}")


def load_font(key: str, size: float, variation: str | None = None) -> ImageFont.FreeTypeFont:
    f = ImageFont.truetype(font_path(key), int(round(size)))
    if variation:
        try:
            f.set_variation_by_name(variation)
        except Exception:
            pass
    return f


def rgb(hex_color: str) -> np.ndarray:
    s = hex_color.lstrip("#")
    return np.array([int(s[i : i + 2], 16) for i in (0, 2, 4)], dtype=np.float32)


def hex_of(color: np.ndarray | list[float]) -> str:
    c = np.clip(np.rint(np.asarray(color)), 0, 255).astype(int)
    return "#{:02X}{:02X}{:02X}".format(int(c[0]), int(c[1]), int(c[2]))


def multi_stop(t: np.ndarray, stops: list[tuple[float, str]]) -> np.ndarray:
    """分段线性色带，返回 HxWx3 float32。"""
    pos = np.array([s[0] for s in stops], dtype=np.float32)
    cols = np.stack([rgb(s[1]) for s in stops], axis=0)
    out = np.empty(t.shape + (3,), dtype=np.float32)
    tt = np.clip(t, 0.0, 1.0)
    for k in range(3):
        out[..., k] = np.interp(tt, pos, cols[:, k])
    return out


def planar_t(x0: float, y0: float, x1: float, y1: float) -> np.ndarray:
    dx, dy = x1 - x0, y1 - y0
    den = dx * dx + dy * dy
    return ((XX - x0) * dx + (YY - y0) * dy) / den


def make_grid():
    xs = np.arange(W, dtype=np.float32) + 0.5
    ys = np.arange(H, dtype=np.float32) + 0.5
    return np.meshgrid(xs, ys)


XX, YY = make_grid()


def _edge_fade() -> np.ndarray:
    """让外投影在画布边缘前平滑归零，保证透明画布四边干净。"""
    dist = np.minimum.reduce([XX, YY, W - XX, H - YY])
    t = np.clip((dist - 1.5) / 36.0, 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


EDGE_FADE = _edge_fade()


# ---------------------------------------------------------------------------
# 蒙版与图层工具
# ---------------------------------------------------------------------------


class HighResMask:
    """在 4× 画布上画矢量形状，再按面积平均缩小，得到干净的抗锯齿蒙版。"""

    def __init__(self):
        self.im = Image.new("L", (W * SS, H * SS), 0)
        self.d = ImageDraw.Draw(self.im)

    def polygon(self, pts, fill=255):
        self.d.polygon([(float(x) * SS, float(y) * SS) for x, y in pts], fill=fill)

    def ellipse(self, cx, cy, rx, ry=None, fill=255):
        ry = rx if ry is None else ry
        self.d.ellipse(
            [(cx - rx) * SS, (cy - ry) * SS, (cx + rx) * SS, (cy + ry) * SS],
            fill=fill,
        )

    def rounded_rectangle(self, x0, y0, x1, y1, radius, fill=255):
        self.d.rounded_rectangle(
            [x0 * SS, y0 * SS, x1 * SS, y1 * SS], radius=radius * SS, fill=fill
        )

    def line(self, pts, width=2, fill=255):
        self.d.line(
            [(float(x) * SS, float(y) * SS) for x, y in pts],
            fill=fill,
            width=max(1, int(round(width * SS))),
        )

    def result(self) -> np.ndarray:
        im = self.im.resize((W, H), Image.Resampling.BOX)
        return np.asarray(im, dtype=np.float32) / 255.0


def superellipse_mask(cx, cy, rx, ry=None, n=4.6, angle_deg=0.0, dx=0.0, dy=0.0):
    """圆角方形底板：n≈4.6 的超椭圆，角部过渡比普通圆角更连续。"""
    ry = rx if ry is None else ry
    ca, sa = math.cos(math.radians(angle_deg)), math.sin(math.radians(angle_deg))
    pts = []
    steps = 2400
    for i in range(steps):
        th = 2.0 * math.pi * i / steps
        c, s = math.cos(th), math.sin(th)
        x = rx * math.copysign(abs(c) ** (2.0 / n), c)
        y = ry * math.copysign(abs(s) ** (2.0 / n), s)
        xr = x * ca - y * sa
        yr = x * sa + y * ca
        pts.append((cx + xr + dx, cy + yr + dy))
    m = HighResMask()
    m.polygon(pts)
    return m.result()


def disc_mask(cx, cy, r):
    m = HighResMask()
    m.ellipse(cx, cy, r, r)
    return m.result()


def gblur(mask: np.ndarray, radius: float) -> np.ndarray:
    if radius <= 0:
        return np.clip(mask, 0, 1).astype(np.float32)
    u = np.clip(np.rint(mask * 255.0), 0, 255).astype(np.uint8)
    im = Image.fromarray(u, mode="L").filter(ImageFilter.GaussianBlur(float(radius)))
    return np.asarray(im, dtype=np.float32) / 255.0


def shift_mask(mask: np.ndarray, dx: int, dy: int) -> np.ndarray:
    dx, dy = int(dx), int(dy)
    out = np.zeros_like(mask)
    x0, x1 = max(0, dx), min(W, W + dx)
    y0, y1 = max(0, dy), min(H, H + dy)
    if x1 <= x0 or y1 <= y0:
        return out
    out[y0:y1, x0:x1] = mask[y0 - dy : y1 - dy, x0 - dx : x1 - dx]
    return out


def rim_top(mask, k=4, blur=1.5):
    return gblur(np.clip(mask - shift_mask(mask, 0, k), 0, 1), blur) * mask


def rim_bottom(mask, k=4, blur=1.5):
    return gblur(np.clip(mask - shift_mask(mask, 0, -k), 0, 1), blur) * mask


def rim_left(mask, k=4, blur=1.5):
    return gblur(np.clip(mask - shift_mask(mask, k, 0), 0, 1), blur) * mask


def rim_right(mask, k=4, blur=1.5):
    return gblur(np.clip(mask - shift_mask(mask, -k, 0), 0, 1), blur) * mask


class Layer:
    """在 1024×1024 上做 straight-alpha 合成。"""

    def __init__(self):
        self.rgb = np.zeros((H, W, 3), dtype=np.float32)
        self.a = np.zeros((H, W), dtype=np.float32)

    def over(self, color, alpha, clip: np.ndarray | None = None):
        alpha = np.clip(np.asarray(alpha, dtype=np.float32), 0.0, 1.0)
        if clip is not None:
            alpha = alpha * np.clip(clip, 0.0, 1.0)
        col = rgb(color).reshape(1, 1, 3) if isinstance(color, str) else np.asarray(color, dtype=np.float32)
        if col.ndim == 1:
            col = col.reshape(1, 1, 3)
        out_a = alpha + self.a * (1.0 - alpha)
        inv = (self.a * (1.0 - alpha))[..., None]
        self.rgb = (self.rgb * inv + col * alpha[..., None]) / np.maximum(out_a[..., None], 1e-7)
        self.a = np.clip(out_a, 0.0, 1.0)

    def rgba8(self) -> np.ndarray:
        arr = np.zeros((H, W, 4), dtype=np.uint8)
        arr[..., :3] = np.clip(np.rint(self.rgb), 0, 255).astype(np.uint8)
        arr[..., 3] = np.clip(np.rint(self.a * 255.0), 0, 255).astype(np.uint8)
        arr[arr[..., 3] == 0, :3] = 0
        return arr


def add_soft_noise(arr: np.ndarray, sigma: float, seed: int) -> np.ndarray:
    if sigma <= 0:
        return arr
    rng = np.random.default_rng(seed)
    return arr + rng.normal(0.0, sigma, (H, W, 1)).astype(np.float32)


def downsample_rgba(arr: np.ndarray, size: int, resample=Image.Resampling.LANCZOS) -> np.ndarray:
    """预乘 alpha 后缩放，避免透明边缘产生黑边/亮边。"""
    a = arr[..., 3].astype(np.float32) / 255.0
    src = np.concatenate([arr[..., :3].astype(np.float32) / 255.0 * a[..., None], a[..., None]], axis=2)
    chans = []
    for c in range(4):
        im = Image.fromarray(src[..., c].astype(np.float32), mode="F")
        chans.append(np.asarray(im.resize((size, size), resample), dtype=np.float32))
    a2 = np.clip(chans[3], 0.0, 1.0)
    rgb2 = np.stack(chans[:3], axis=-1) / np.maximum(a2[..., None], 1e-6)
    out = np.zeros((size, size, 4), dtype=np.uint8)
    out[..., :3] = np.clip(np.rint(rgb2 * 255.0), 0, 255).astype(np.uint8)
    out[..., 3] = np.clip(np.rint(a2 * 255.0), 0, 255).astype(np.uint8)
    # 极淡的 LANCZOS 振铃在透明区归零，避免出现不该有的“灰边”
    out[out[..., 3] <= 1, 3] = 0
    out[out[..., 3] == 0, :3] = 0
    # 图标设计本身保留透明边距；缩放振铃不应污染最外圈 1px
    out[0, :, :] = 0
    out[-1, :, :] = 0
    out[:, 0, :] = 0
    out[:, -1, :] = 0
    return out


def cubic_points(p0, p1, p2, p3, n=48):
    pts = []
    for i in range(1, n + 1):
        t = i / n
        mt = 1.0 - t
        x = mt**3 * p0[0] + 3 * mt * mt * t * p1[0] + 3 * mt * t * t * p2[0] + t**3 * p3[0]
        y = mt**3 * p0[1] + 3 * mt * mt * t * p1[1] + 3 * mt * t * t * p2[1] + t**3 * p3[1]
        pts.append((x, y))
    return pts


def rounded_left_shape(left, top, bottom, xs, right, r, round_left=True, round_x=0.58):
    """左直右弧的 D 形轮廓（外轮廓/内白同时适用）。"""
    mid = (top + bottom) / 2.0
    rx = right - xs
    ry = (bottom - top) / 2.0
    k = round_x
    pts = [(left + r, top), (xs, top)]
    pts += cubic_points((xs, top), (xs + k * rx, top), (right, mid - k * ry), (right, mid))[1:]
    pts += cubic_points((right, mid), (right, mid + k * ry), (xs + k * rx, bottom), (xs, bottom))[1:]
    pts += [(left + r, bottom)]
    # 左下圆角
    c = 0.5522847498
    pts += cubic_points(
        (left + r, bottom),
        (left + r - c * r, bottom),
        (left, bottom - r + c * r),
        (left, bottom - r),
    )
    pts += [(left, top + r)]
    # 左上圆角
    pts += cubic_points(
        (left, top + r),
        (left, top + r - c * r),
        (left + r - c * r, top),
        (left + r, top),
    )
    return pts


def render_glyph_tight(
    text: str,
    font_key: str,
    variation: str | None,
    ink_height: int,
    stretch_x: float = 1.0,
    bold_px: int = 0,
) -> np.ndarray:
    """以 4× 字号渲染字形，裁出墨迹边界，再缩到 1024 的像素尺度。"""
    fp = font_path(font_key)
    target_h_hi = ink_height * SS
    probe = ImageFont.truetype(fp, 1000)
    if variation:
        try:
            probe.set_variation_by_name(variation)
        except Exception:
            pass
    bb0 = probe.getbbox(text)
    h0 = bb0[3] - bb0[1]
    em = max(12, int(round(1000.0 * target_h_hi / max(1, h0))))
    f = ImageFont.truetype(fp, em)
    if variation:
        try:
            f.set_variation_by_name(variation)
        except Exception:
            pass
    bb = f.getbbox(text)
    pad = max(8, bold_px * SS + 4)
    gw, gh = bb[2] - bb[0], bb[3] - bb[1]
    im = Image.new("L", (gw + 2 * pad, gh + 2 * pad), 0)
    ImageDraw.Draw(im).text((pad - bb[0], pad - bb[1]), text, font=f, fill=255)
    tight = im.getbbox()
    im = im.crop(tight)
    if bold_px > 0:
        im = im.filter(ImageFilter.MaxFilter(int(bold_px * SS) * 2 + 1))
        tight = im.getbbox()
        im = im.crop(tight)
    target_w = max(1, int(round(im.width * ink_height / im.height * stretch_x)))
    im = im.resize((target_w, ink_height), Image.Resampling.LANCZOS)
    return np.asarray(im, dtype=np.float32) / 255.0


def paste_mask(canvas: np.ndarray, sub: np.ndarray, left: int, top: int, mode: str = "replace") -> np.ndarray:
    """把较小蒙版贴进 1024 画布；超出画布部分自动裁掉。"""
    h, w = sub.shape
    x0, y0 = max(0, left), max(0, top)
    x1, y1 = min(W, left + w), min(H, top + h)
    if x1 <= x0 or y1 <= y0:
        return canvas
    s = sub[y0 - top : y1 - top, x0 - left : x1 - left]
    if mode == "replace":
        canvas[y0:y1, x0:x1] = s
    elif mode == "max":
        canvas[y0:y1, x0:x1] = np.maximum(canvas[y0:y1, x0:x1], s)
    elif mode == "sub":
        canvas[y0:y1, x0:x1] = canvas[y0:y1, x0:x1] * (1.0 - np.clip(s, 0, 1))
    return canvas


def mask_bbox(mask: np.ndarray, threshold: float = 0.5):
    ys, xs = np.where(mask >= threshold)
    if len(xs) == 0:
        return None
    return int(xs.min()), int(ys.min()), int(xs.max()) + 1, int(ys.max()) + 1


def band_polygon(p1, p2, thickness):
    vx, vy = p2[0] - p1[0], p2[1] - p1[1]
    ln = math.hypot(vx, vy)
    nx, ny = -vy / ln, vx / ln  # 指向右下
    h = thickness / 2.0
    return [
        (p1[0] - nx * h, p1[1] - ny * h),
        (p2[0] - nx * h, p2[1] - ny * h),
        (p2[0] + nx * h, p2[1] + ny * h),
        (p1[0] + nx * h, p1[1] + ny * h),
    ]


# ---------------------------------------------------------------------------
# A1 蓝港：IKB 圆角蓝底 + 纸白 D + 下箭头负空间
# ---------------------------------------------------------------------------


def draw_a1(simple: bool = False) -> Layer:
    layer = Layer()
    if simple:
        tile = superellipse_mask(512, 512, 448, 448, n=4.7)
    else:
        tile = superellipse_mask(512, 512, 440, 440, n=4.7)

    # 1) 透明留白内的柔和投影：贴近的接触影 + 大范围环境影
    if not simple:
        layer.over("#071352", gblur(shift_mask(tile, 0, 20), 28) * EDGE_FADE * 0.26)
        layer.over("#06114A", gblur(shift_mask(tile, 0, 9), 9) * EDGE_FADE * 0.24)
    else:
        layer.over("#071352", gblur(shift_mask(tile, 0, 10), 10) * EDGE_FADE * 0.22)

    # 2) IKB 蓝底：克制的左上柔光、右下深蓝，避免塑料高光
    u = (XX - 72.0) / 880.0
    v = (YY - 72.0) / 880.0
    t = np.clip(0.18 * u + 0.82 * v, 0.0, 1.0)
    grad = multi_stop(
        t,
        [
            (0.00, "#5065FF"),
            (0.24, "#2C49FF"),
            (0.48, "#1E3EFF"),
            (0.76, "#172FD9"),
            (1.00, "#0E1FB8"),
        ],
    )
    sheen = np.exp(-(((u - 0.21) / 0.46) ** 2 + ((v - 0.09) / 0.36) ** 2))
    grad = grad + sheen[..., None] * (np.array([132, 150, 255], dtype=np.float32) - grad) * 0.25
    if not simple:
        grad = add_soft_noise(grad, 0.62, seed=101)
    layer.over(grad, tile)

    if not simple:
        # 外沿/内沿高光，控制在 2–4px，像一块打磨过的搪瓷
        layer.over("#BEC9FF", rim_top(tile, 5, 1.6) * 0.32)
        layer.over("#A8B7FF", rim_left(tile, 4, 1.8) * 0.08)
        layer.over("#07117A", rim_bottom(tile, 6, 2.0) * 0.34)

    # 3) 纸白 D 外轮廓
    outer_poly = rounded_left_shape(left=244, top=226, bottom=798, xs=512, right=782, r=32, round_x=0.58)
    outer = HighResMask()
    outer.polygon(outer_poly)
    outer_m = outer.result()

    # 下箭头负空间：宽箭杆 + 宽箭头，保证 16px 仍能看到蓝色箭形
    arrow = HighResMask()
    if simple:
        arrow.polygon([(340, 500), (728, 500), (534, 690)])
        arrow.rounded_rectangle(468, 336, 600, 528, 8)
    else:
        arrow.polygon([(396, 519), (672, 519), (534, 679)])
        arrow.rounded_rectangle(478, 349, 590, 542, 10)
    arrow_m = arrow.result()
    d = outer_m * (1.0 - arrow_m)

    # D 的高度感：落在一块蓝底上的浅靛蓝投影
    if not simple:
        layer.over("#08156E", gblur(shift_mask(d, 2, 12), 12) * 0.34, clip=tile)
        layer.over("#07115F", gblur(shift_mask(d, 0, 4), 4) * 0.20, clip=tile)

    # 纸白渐变：上左最亮，下右微暖
    td = np.clip(0.46 * ((XX - 240) / 550.0) + 0.54 * ((YY - 226) / 580.0), 0.0, 1.0)
    d_grad = multi_stop(
        td,
        [
            (0.00, "#FFFEFB"),
            (0.35, "#FCF9F2"),
            (0.70, "#F5F0E5"),
            (1.00, "#E8E0CF"),
        ],
    )
    if not simple:
        d_grad = add_soft_noise(d_grad, 0.45, seed=102)
    layer.over(d_grad, d)

    if not simple:
        # 纸片边缘：上沿细亮边、下沿暖阴影
        layer.over("#FFFFFF", rim_top(d, 4, 1.3) * 0.62, clip=d)
        layer.over("#C4BBA9", rim_bottom(d, 4, 1.6) * 0.30, clip=d)
        layer.over("#FFFFFF", rim_left(d, 3, 1.4) * 0.16, clip=d)

    # 4) 箭形镂空的内壁阴影与下缘反光，让负空间看起来是“刻进去”的
    hole = arrow_m * outer_m
    if not simple:
        hole_dark = gblur(shift_mask(d, 0, 9), 8) * hole
        layer.over("#061264", hole_dark * 0.36)
        top_fall = hole * np.clip(1.0 - (YY - 342.0) / 185.0, 0.0, 1.0)
        layer.over("#071278", top_fall * 0.10)
        layer.over("#9FB0FF", rim_bottom(hole, 3, 1.6) * 0.16, clip=hole)
    else:
        # 小尺寸只保留轻微上沿压暗，保证箭形与 D 的对比
        top_fall = hole * np.clip(1.0 - (YY - 340.0) / 150.0, 0.0, 1.0)
        layer.over("#061264", top_fall * 0.16)
    return layer


# ---------------------------------------------------------------------------
# A2 纸间风：暖纸卡片 + 墨黑斜体 D + IKB 斜向纸带
# ---------------------------------------------------------------------------


def draw_a2(simple: bool = False) -> Layer:
    layer = Layer()
    if simple:
        tile = superellipse_mask(512, 512, 448, 448, n=4.6)
    else:
        # 底层稍微转一点，像两张叠放的手工纸
        back = superellipse_mask(512, 512, 430, 430, n=4.6, angle_deg=3.1, dx=7, dy=7)
        tile = superellipse_mask(512, 512, 436, 436, n=4.6)

    if simple:
        layer.over("#2A231D", gblur(shift_mask(tile, 0, 11), 12) * EDGE_FADE * 0.22)
    else:
        layer.over("#2A2017", gblur(shift_mask(back, 2, 20), 27) * EDGE_FADE * 0.22)
        layer.over("#291F15", gblur(shift_mask(back, 0, 9), 8) * EDGE_FADE * 0.17)

    # 后层纸
    if not simple:
        tb = np.clip(0.65 * ((XX - 72) / 880.0) + 0.35 * ((YY - 72) / 880.0), 0, 1)
        back_grad = multi_stop(tb, [(0.0, "#E9E0D1"), (0.55, "#DED4C3"), (1.0, "#CEC2AF")])
        layer.over(add_soft_noise(back_grad, 0.8, 203), back)
        layer.over("#FFFFFF", rim_top(back, 4, 1.5) * 0.26, clip=back)
        layer.over("#8E7F6A", rim_bottom(back, 5, 2.0) * 0.22, clip=back)

    # 前层暖纸
    tf = np.clip(0.40 * ((XX - 72) / 880.0) + 0.60 * ((YY - 72) / 880.0), 0, 1)
    paper = multi_stop(
        tf,
        [
            (0.00, "#FFFDF8"),
            (0.34, "#FBF8F1"),
            (0.66, "#F6F1E7"),
            (0.86, "#F0EADD"),
            (1.00, "#E8E0D1"),
        ],
    )
    # 让纸面有一点点侧向的柔光，而不是平涂
    light = np.exp(-(((XX - 240) / 430.0) ** 2 + ((YY - 170) / 330.0) ** 2))
    paper = paper + light[..., None] * (255.0 - paper) * 0.14
    if not simple:
        paper = add_soft_noise(paper, 1.15, seed=201)
    layer.over(paper, tile)
    if not simple:
        layer.over("#FFFFFF", rim_top(tile, 4, 1.4) * 0.52, clip=tile)
        layer.over("#FFFFFF", rim_left(tile, 3, 1.5) * 0.20, clip=tile)
        layer.over("#86745B", rim_bottom(tile, 6, 1.8) * 0.18, clip=tile)
        layer.over("#86745B", rim_right(tile, 4, 1.8) * 0.10, clip=tile)

    # IKB 纸带：左低右高，像从纸面扬起的一阵风
    if simple:
        rib_poly = band_polygon((193, 842), (862, 744), 112)
    else:
        rib_poly = band_polygon((205, 866), (860, 766), 90)
    rm = HighResMask()
    rm.polygon(rib_poly)
    ribbon = rm.result()
    # 纸带本身的投影 + 一条更深的下缘叠纸
    if not simple:
        layer.over("#463623", gblur(shift_mask(ribbon, 2, 12), 10) * 0.27, clip=tile)
        under = shift_mask(ribbon, 3, 7)
        layer.over("#0C1DAA", under * 0.92, clip=tile)

    tr = np.clip(planar_t(205, 860, 862, 760), 0.0, 1.0)
    rib_grad = multi_stop(
        tr,
        [
            (0.00, "#405AFF"),
            (0.30, "#2845FF"),
            (0.62, "#1E3EFF"),
            (0.86, "#1733E6"),
            (1.00, "#1028CC"),
        ],
    )
    if not simple:
        rib_grad = add_soft_noise(rib_grad, 0.55, seed=202)
    if simple:
        layer.over(rib_grad, ribbon)
    else:
        layer.over(rib_grad, ribbon)
        layer.over("#BCC6FF", rim_top(ribbon, 3, 1.1) * 0.42, clip=ribbon)
        layer.over("#0918A4", rim_bottom(ribbon, 4, 1.6) * 0.30, clip=ribbon)
        layer.over("#A4B2FF", rim_left(ribbon, 2, 1.0) * 0.16, clip=ribbon)
        # 右端的小小折角完全落在纸带内，给 IKB 纸带一点实物感（仅大尺寸）
        fold_a = (853.21, 721.52)   # 纸带右上角
        fold_b = (804.00, 729.00)   # 沿上边缘回折 50px
        fold_c = (859.55, 763.03)   # 沿端边向下约 42px
        fold = HighResMask()
        fold.polygon([fold_a, fold_b, fold_c])
        fold_m = fold.result()
        layer.over("#2D4AFF", fold_m * 0.96, clip=ribbon)
        layer.over("#C7CFFF", rim_top(fold_m, 2, 1.0) * 0.34, clip=fold_m)
        crease = HighResMask()
        crease.line([fold_b, fold_c], width=3)
        layer.over("#08169E", gblur(crease.result(), 1.2) * 0.34, clip=ribbon)

    # 墨黑斜体 D：Georgia Bold Italic 的系统字形，4× 字号渲染后精确等比缩放
    if simple:
        # ≤24px 换成更敦实的无衬线 D，水平居中避免右上方留空
        d_h, d_top, d_left, bold = 520, 168, 262, 0
        glyph = render_glyph_tight("D", "d_heavy", None, d_h, stretch_x=0.96, bold_px=0)
    else:
        d_h, d_top, d_left, bold = 540, 180, 176, 0
        glyph = render_glyph_tight("D", "d_italic", None, d_h, stretch_x=1.0, bold_px=0)
    dm = np.zeros((H, W), dtype=np.float32)
    paste_mask(dm, glyph, d_left, d_top)

    if not simple:
        layer.over("#382A1B", gblur(shift_mask(dm, 3, 11), 10) * 0.26, clip=tile)
        layer.over("#2B2118", gblur(shift_mask(dm, 0, 4), 4) * 0.15, clip=tile)

    tk = np.clip(0.22 * ((XX - 176) / 672.0) + 0.78 * ((YY - 180) / 540.0), 0.0, 1.0)
    ink_grad = multi_stop(tk, [(0.0, "#20201E"), (0.34, "#181817"), (0.72, "#131312"), (1.0, "#0E0E0D")])
    if not simple:
        ink_grad = add_soft_noise(ink_grad, 0.38, seed=204)
    layer.over(ink_grad, dm)
    if not simple:
        layer.over("#5B5851", rim_top(dm, 3, 1.2) * 0.30, clip=dm)
        layer.over("#000000", rim_bottom(dm, 4, 1.7) * 0.24, clip=dm)
    return layer


# ---------------------------------------------------------------------------
# A3 夜航蓝：深墨圆角底 + 暖纸 D + IKB 蓝点
# ---------------------------------------------------------------------------


def draw_a3(simple: bool = False) -> Layer:
    layer = Layer()
    tile = superellipse_mask(512, 512, 448 if simple else 440, 448 if simple else 440, n=4.7)
    if simple:
        layer.over("#000000", gblur(shift_mask(tile, 0, 11), 11) * EDGE_FADE * 0.30)
    else:
        layer.over("#000000", gblur(shift_mask(tile, 0, 20), 28) * EDGE_FADE * 0.40)
        layer.over("#000000", gblur(shift_mask(tile, 0, 8), 8) * EDGE_FADE * 0.32)

    u = (XX - 72.0) / 880.0
    v = (YY - 72.0) / 880.0
    t = np.clip(0.30 * u + 0.70 * v, 0.0, 1.0)
    ink = multi_stop(
        t,
        [
            (0.00, "#2B2B28"),
            (0.24, "#1F1F1D"),
            (0.52, "#161615"),
            (0.80, "#111110"),
            (1.00, "#0B0B0A"),
        ],
    )
    # 左上非常轻的暖灰光，像深色纸/磨砂玻璃而非纯黑塑料
    glow = np.exp(-(((u - 0.20) / 0.46) ** 2 + ((v - 0.06) / 0.34) ** 2))
    ink = ink + glow[..., None] * (np.array([110, 104, 93], dtype=np.float32) - ink) * 0.17
    if not simple:
        ink = add_soft_noise(ink, 0.60, seed=301)
    layer.over(ink, tile)
    if not simple:
        layer.over("#A69D89", rim_top(tile, 5, 1.8) * 0.24, clip=tile)
        layer.over("#8E8574", rim_left(tile, 4, 2.0) * 0.07, clip=tile)
        layer.over("#000000", rim_bottom(tile, 6, 2.2) * 0.44, clip=tile)

    # 暖纸 D：控制粗细的现代高对比 D，左直右弧，转角微圆
    if simple:
        outer_poly = rounded_left_shape(left=204, top=228, bottom=796, xs=440, right=716, r=30, round_x=0.58)
        inner_poly = rounded_left_shape(left=338, top=328, bottom=696, xs=446, right=568, r=10, round_x=0.58)
        dot_c, dot_r = (788, 738), 68
    else:
        outer_poly = rounded_left_shape(left=204, top=230, bottom=794, xs=444, right=712, r=32, round_x=0.58)
        inner_poly = rounded_left_shape(left=314, top=304, bottom=720, xs=438, right=586, r=11, round_x=0.58)
        dot_c, dot_r = (782, 738), 56
    m = HighResMask()
    m.polygon(outer_poly)
    outer_m = m.result()
    inner = HighResMask()
    inner.polygon(inner_poly)
    inner_m = inner.result()
    d = outer_m * (1.0 - inner_m)

    # D 的暖光投影：在墨底上投下一层柔和的深黑，让纸片浮起
    if not simple:
        layer.over("#000000", gblur(shift_mask(d, 4, 14), 15) * 0.58, clip=tile)
        layer.over("#000000", gblur(shift_mask(d, 0, 4), 4) * 0.34, clip=tile)
        layer.over("#5C4E3F", gblur(shift_mask(d, -2, -3), 26) * 0.055, clip=tile)

    td = np.clip(0.42 * ((XX - 204) / 510.0) + 0.58 * ((YY - 230) / 564.0), 0.0, 1.0)
    d_grad = multi_stop(
        td,
        [
            (0.00, "#FFFEF9"),
            (0.32, "#FAF6ED"),
            (0.64, "#F2EBDE"),
            (0.86, "#E9E0D0"),
            (1.00, "#DED4C3"),
        ],
    )
    # 左上纸光 + 右下极微的温暖压暗
    dg = np.exp(-(((XX - 300) / 240.0) ** 2 + ((YY - 300) / 280.0) ** 2))
    d_grad = d_grad + dg[..., None] * (255.0 - d_grad) * 0.18
    if not simple:
        d_grad = add_soft_noise(d_grad, 0.52, seed=302)
    layer.over(d_grad, d)
    if not simple:
        layer.over("#FFFFFF", rim_top(d, 4, 1.25) * 0.62, clip=d)
        layer.over("#FFFFFF", rim_left(d, 3, 1.4) * 0.22, clip=d)
        layer.over("#897A64", rim_bottom(d, 4, 1.8) * 0.36, clip=d)
        layer.over("#897A64", rim_right(d, 3, 1.5) * 0.20, clip=d)

    # IKB 蓝点：主视觉里唯一的饱和色，带少量蓝晕与接触影
    dot = disc_mask(dot_c[0], dot_c[1], dot_r)
    if not simple:
        layer.over("#000000", gblur(shift_mask(dot, 3, 9), 9) * 0.62, clip=tile)
        halo = gblur(dot, 22) * 0.42 + gblur(dot, 9) * 0.16
        layer.over("#1E3EFF", halo, clip=tile)
    else:
        layer.over("#1E3EFF", gblur(dot, dot_r * 0.45) * 0.20, clip=tile)

    # 球体/珐琅点的渐变：左上稍亮，右下深蓝
    px = XX - dot_c[0]
    py = YY - dot_c[1]
    tt = np.clip(0.5 + (0.50 * px + 0.66 * py) / (2.0 * dot_r * 1.15), 0.0, 1.0)
    dot_grad = multi_stop(
        tt,
        [
            (0.00, "#6880FF"),
            (0.24, "#3E5AFF"),
            (0.52, "#1E3EFF"),
            (0.80, "#142DD8"),
            (1.00, "#0A1CA8"),
        ],
    )
    if not simple:
        dot_grad = add_soft_noise(dot_grad, 0.55, seed=304)
    layer.over(dot_grad, dot)
    if not simple:
        layer.over("#D4DAFF", rim_top(dot, 3, 1.2) * 0.44, clip=dot)
        layer.over("#07127F", rim_bottom(dot, 4, 1.6) * 0.34, clip=dot)
        spec = np.exp(-(((XX - (dot_c[0] - 0.28 * dot_r)) / (0.34 * dot_r)) ** 2 + ((YY - (dot_c[1] - 0.38 * dot_r)) / (0.24 * dot_r)) ** 2))
        layer.over("#E5E9FF", spec * dot * 0.34)
    return layer


# ---------------------------------------------------------------------------
# 输出图标与预览板
# ---------------------------------------------------------------------------


SCHEMES = [
    {
        "id": "a1",
        "code": "A1",
        "name": "蓝港",
        "en": "BLUE HARBOR",
        "palette": "IKB 蓝底 · 纸白浮雕",
        "draw": draw_a1,
        "lines_light": [
            "IKB 蓝如港湾，纸白",
            "D 内以负空间藏一枚",
            "向下箭头；柔和明暗",
            "让下载有了归港质感。",
        ],
        "lines_dark": [
            "蓝底自带微光，纸白 D",
            "与镂空箭形在深色中",
            "仍然一眼可辨。",
        ],
        "motif": "D + 负空间下箭头",
    },
    {
        "id": "a2",
        "code": "A2",
        "name": "纸间风",
        "en": "PAPER BREEZE",
        "palette": "暖纸卡片 · 墨黑字标",
        "draw": draw_a2,
        "lines_light": [
            "暖纸卡片托起墨黑斜",
            "体 D，一道 IKB 纸带",
            "斜掠而起，层叠纸影",
            "轻快，又有编辑气质。",
        ],
        "lines_dark": [
            "纸白与 IKB 不被夜色",
            "吞没，暖纸层次反而",
            "显得更安静、温润。",
        ],
        "motif": "编辑感斜体 D + 上扬纸带",
    },
    {
        "id": "a3",
        "code": "A3",
        "name": "夜航蓝",
        "en": "NIGHT FLIGHT",
        "palette": "深墨底 · 纸白 D · 蓝点",
        "draw": draw_a3,
        "lines_light": [
            "深墨如夜，暖纸 D 留",
            "白克制；右下一点 IKB",
            "蓝作句点，安静笃定，",
            "适合深色桌面与夜间。",
        ],
        "lines_dark": [
            "墨底融入深色界面，",
            "只留暖纸 D 与一点蓝，",
            "安静却仍有识别度。",
        ],
        "motif": "高对比暖纸 D + IKB 句点",
    },
]


SIZES_FULL = [256, 128, 64, 48, 32]
SIZES_SIMPLE = [24, 16]
SIZES_ALL = [256, 128, 64, 48, 32, 24, 16]


def generate_icons() -> dict:
    masters = {}
    for s in SCHEMES:
        full = s["draw"](False).rgba8()
        simple = s["draw"](True).rgba8()
        masters[s["id"]] = {"full": full, "simple": simple}
        Image.fromarray(full, "RGBA").save(ROOT / f"{s['id']}-master-1024.png", optimize=True)
        preview512 = downsample_rgba(full, 512)
        Image.fromarray(preview512, "RGBA").save(ROOT / f"{s['id']}-preview-512.png", optimize=True)
        for size in SIZES_FULL:
            arr = downsample_rgba(full, size)
            Image.fromarray(arr, "RGBA").save(ROOT / f"{s['id']}-{size}.png", optimize=True)
        for size in SIZES_SIMPLE:
            arr = downsample_rgba(simple, size)
            Image.fromarray(arr, "RGBA").save(ROOT / f"{s['id']}-{size}.png", optimize=True)
    return masters


def draw_board(masters: dict) -> Image.Image:
    """1600×1000 对比预览板：上浅下深，三列并置；图标以精确像素尺寸在 1× 层贴入。"""
    BW, BH, K = 1600, 1000, 2

    def sc(v):
        return int(round(v * K))

    bg = "#EAE5DA"
    board = Image.new("RGB", (BW * K, BH * K), bg)
    d = ImageDraw.Draw(board)

    # 字体：中文标题/标签用思源黑体（本机 Noto Sans CJK），数字用 Bahnschrift
    def cn(size, weight="reg"):
        return load_font({"bold": "cn_bold", "med": "cn_med", "reg": "cn_reg"}[weight], size * K)

    def lat(size, variation="SemiBold"):
        return load_font("latin", size * K, variation=variation)

    def text(x, y, s, font, fill, anchor="la"):
        d.text((sc(x), sc(y)), s, font=font, fill=fill, anchor=anchor)

    def measure(s, font):
        return d.textlength(s, font=font) / K

    def rule(x0, y0, x1, y1, fill, width=1):
        d.line([(sc(x0), sc(y0)), (sc(x1), sc(y1))], fill=fill, width=max(1, sc(width)))

    def rrect(x0, y0, x1, y1, rad, fill, outline=None, width=1):
        d.rounded_rectangle(
            [sc(x0), sc(y0), sc(x1), sc(y1)],
            radius=sc(rad),
            fill=fill,
            outline=outline,
            width=max(1, sc(width)) if outline else 1,
        )

    # 顶栏
    text(48, 25, "DMaster  ·  品牌图标提案  /  LAB-A", cn(14, "med"), "#5B554A")
    text(48, 49, "现代圆角，三种性格", cn(38, "bold"), "#131312")
    text(1120, 26, "Swiss Paper 基因  /  品牌色", cn(12.5, "med"), "#5B554A")
    swatches = [("暖纸", "#F2EEE4"), ("纸白", "#FBF8F1"), ("墨黑", "#131312"), ("IKB", "#1E3EFF")]
    sx = 1120
    for label, col in swatches:
        rrect(sx, 50, sx + 26, sx + 76, 7, col, outline="#CFC7B8" if col.upper() in ("#F2EEE4", "#FBF8F1") else None, width=1)
        text(sx + 34, 51, label, cn(11, "med"), "#3F3B34")
        text(sx + 34, 67, col.upper(), lat(11, "Regular"), "#625C51")
        sx += 108
    text(48, 96, "1024 母版  ·  透明圆角  ·  小尺寸按需简化  ·  16–256 px 实寸对照", cn(12.5, "reg"), "#6A6459")
    rule(48, 116, 1552, 116, "#C8C0B1", 1)

    COL_W, GAP, MX = 488, 20, 48
    LIGHT_Y, DARK_Y, PANE_H = 132, 562, 414
    cols = [MX + i * (COL_W + GAP) for i in range(3)]

    # 底稿（所有几何、文字在 2× 绘制，缩小后边角干净）
    for i, (s, cx) in enumerate(zip(SCHEMES, cols)):
        # 浅色区
        rrect(cx, LIGHT_Y, cx + COL_W, LIGHT_Y + PANE_H, 24, "#FBF8F1", outline="#D9D2C5", width=1)
        # 深色区
        rrect(cx, DARK_Y, cx + COL_W, DARK_Y + PANE_H, 24, "#171716", outline="#2C2C29", width=1)

        tx = cx + 308

        # ------- 浅色区文字：小标 / 名称 / 一句设计点 -------
        ly = LIGHT_Y
        text(tx, ly + 32, f"方案 {s['code']}   /   0{i + 1}", cn(12.5, "med"), "#716A5E")
        text(tx, ly + 55, s["name"], cn(35, "bold"), "#131312")
        # 一条短 IKB 标尺，统一三列的节奏
        rrect(tx, ly + 108, tx + 28, ly + 111, 1.5, "#1E3EFF")
        for j, line in enumerate(s["lines_light"]):
            w = measure(line, cn(16, "reg"))
            if w > 162:
                raise RuntimeError(f"预览板浅色文案超宽：{s['code']} {line!r} = {w:.1f}px")
            text(tx, ly + 123 + j * 25, line, cn(16, "reg"), "#3A3731")
        # 关键词：仅作低对比注脚
        text(tx, ly + 238, s["motif"], cn(11.5, "med"), "#7A7265")
        text(tx, ly + 257, "母版 1024 · RGBA", lat(10.5, "Regular"), "#9A9184")

        # ------- 浅色区尺寸标注 -------
        text(cx + 27, ly + 298, "实际尺寸  /  PX", cn(11.5, "med"), "#8B8375")
        rule(cx + 130, ly + 307, cx + 461, ly + 307, "#DDD6CA", 1)
        sizes_x = {64: cx + 27, 48: cx + 111, 32: cx + 180, 16: cx + 233}
        for sz, xx in sizes_x.items():
            text(xx + sz / 2, ly + 390, str(sz), lat(11.5, "Regular"), "#7D7568", anchor="ma")

        # ------- 深色区文字 -------
        dy = DARK_Y
        text(tx, dy + 32, f"方案 {s['code']}   /   深色界面", cn(12.5, "med"), "#959085")
        text(tx, dy + 57, s["name"], cn(29, "bold"), "#F7F3EA")
        rrect(tx, dy + 104, tx + 28, dy + 107, 1.5, "#1E3EFF")
        for j, line in enumerate(s["lines_dark"]):
            w = measure(line, cn(15, "reg"))
            if w > 162:
                raise RuntimeError(f"预览板深色文案超宽：{s['code']} {line!r} = {w:.1f}px")
            text(tx, dy + 119 + j * 25, line, cn(15, "reg"), "#C9C3B7")
        text(tx, dy + 243, "透明圆角 · 柔影收边", cn(11.5, "med"), "#898378")

        # ------- 深色区尺寸标注 -------
        text(cx + 27, dy + 298, "实际尺寸  /  PX", cn(11.5, "med"), "#8C867B")
        rule(cx + 130, dy + 307, cx + 461, dy + 307, "#33322E", 1)
        for sz, xx in sizes_x.items():
            text(xx + sz / 2, dy + 390, str(sz), lat(11.5, "Regular"), "#8E897F", anchor="ma")

    board_1x = board.resize((BW, BH), Image.Resampling.LANCZOS)
    out = board_1x.convert("RGBA")

    # 在 1× 层贴入图标，保证 256/64/48/32/16 为未经二次缩放的精确像素尺寸
    def paste_icon(icon: Image.Image, x: int, y: int):
        out.alpha_composite(icon, (x, y))

    for s, cx in zip(SCHEMES, cols):
        for surface_y in (LIGHT_Y, DARK_Y):
            big = Image.open(ROOT / f"{s['id']}-256.png").convert("RGBA")
            paste_icon(big, cx + 27, surface_y + 26)
            sizes_x = {64: cx + 27, 48: cx + 111, 32: cx + 180, 16: cx + 233}
            bottom = surface_y + 385
            for sz, xx in sizes_x.items():
                im = Image.open(ROOT / f"{s['id']}-{sz}.png").convert("RGBA")
                paste_icon(im, xx, bottom - sz)

    return out.convert("RGB")


def make_pixel_inspect(masters: dict) -> Image.Image:
    """额外的 16/32px 像素自检图：最近邻放大，便于肉眼查色块与边界。"""
    K = 2
    bg = "#EAE5DA"
    cell_w, cell_h = 360, 500
    Wb, Hb = 48 + 3 * cell_w + 2 * 24 + 48, 132 + cell_h + 36
    im = Image.new("RGB", (Wb * K, Hb * K), bg)
    d = ImageDraw.Draw(im)

    def sc(v):
        return int(round(v * K))

    def text(x, y, s, size, weight, fill, anchor="la"):
        f = load_font({"bold": "cn_bold", "med": "cn_med", "reg": "cn_reg"}[weight], size * K)
        d.text((sc(x), sc(y)), s, font=f, fill=fill, anchor=anchor)

    text(48, 28, "DMaster  /  LAB-A  小尺寸色块检查", 28, "bold", "#131312")
    text(48, 73, "16 / 32 px 按实际像素输出后最近邻放大 4× / 5×；同一格内上下分别为浅底与深底。", 14, "reg", "#5B554A")
    d.line([(sc(48), sc(108)), (sc(Wb - 48), sc(108))], fill="#C8C0B1", width=sc(1))

    for i, s in enumerate(SCHEMES):
        cx = 48 + i * (cell_w + 24)
        cy = 132
        d.rounded_rectangle([sc(cx), sc(cy), sc(cx + cell_w), sc(cy + cell_h)], radius=sc(20), fill="#FBF8F1", outline="#D9D2C5", width=sc(1))
        text(cx + 22, cy + 20, f"{s['code']}  {s['name']}", 23, "bold", "#131312")
        text(cx + 22, cy + 56, "32 px → 最近邻 5×  /  16 px → 4×", 12.5, "med", "#7D7568")
        for row, (surface_col, label) in enumerate([("#FBF8F1", "浅底"), ("#171716", "深底")]):
            sy = cy + 84 + row * 196
            box_x = cx + 22
            d.rounded_rectangle([sc(box_x), sc(sy), sc(box_x + 272), sc(sy + 176)], radius=sc(10), fill=surface_col, outline="#D9D2C5" if row == 0 else "#2C2C29", width=sc(1))
            size = 32
            im32 = Image.open(ROOT / f"{s['id']}-{size}.png").convert("RGBA")
            # 32px 放大 5× = 160，置于 176 高的色块内
            big160 = im32.resize((160, 160), Image.Resampling.NEAREST)
            im.paste(big160, (sc(box_x + 8), sc(sy + 8)), big160)
            text(box_x + 184, sy + 15, f"{size}px", 13, "med", "#5B554A" if row == 0 else "#C9C3B7")
            text(box_x + 184, sy + 42, label, 17, "bold", "#131312" if row == 0 else "#F7F3EA")
            # 16px 放大 4× = 64
            im16 = Image.open(ROOT / f"{s['id']}-16.png").convert("RGBA")
            big64 = im16.resize((64, 64), Image.Resampling.NEAREST)
            px = box_x + 184
            py = sy + 88
            border = "#DDD6CA" if row == 0 else "#55524B"
            d.rectangle([sc(px), sc(py), sc(px + 72), sc(py + 72)], outline=border, width=sc(1))
            im.paste(big64, (sc(px + 4), sc(py + 4)), big64)
            text(px + 86, py + 14, "16px ×4", 11.5, "med", "#7D7568" if row == 0 else "#9F998E")
            text(px + 86, py + 35, "最近邻", 12, "reg", "#7D7568" if row == 0 else "#9F998E")
    return im.resize((Wb, Hb), Image.Resampling.LANCZOS)


# ---------------------------------------------------------------------------
# 自检
# ---------------------------------------------------------------------------


def classify_nearest(px, palette_dict):
    """按 RGB 距离粗分到品牌色，便于检查 16/32 小图色块布局。"""
    names = list(palette_dict.keys())
    cols = np.stack([rgb(palette_dict[k]) for k in names], 0)
    diff = np.linalg.norm(cols - np.asarray(px, dtype=np.float32)[None, :], axis=1)
    return names[int(np.argmin(diff))]


def ascii_pixel_grid(arr: np.ndarray, id_: str, size: int, surface: str = "light") -> list[str]:
    """把 16/32 PNG 的每个像素转为字符：'.' 透明，B 蓝，W 纸白，K 墨黑，b 深蓝，g 灰/混合。"""
    lines = []
    for y in range(size):
        row = ""
        for x in range(size):
            r, g, b, a = [int(v) for v in arr[y, x]]
            if a < 34:
                row += "."
                continue
            # 无彩色/有色距离
            mx, mn = max(r, g, b), min(r, g, b)
            if a < 200:
                row += "·"
                continue
            chroma = mx - mn
            if b > r + 40 and b > g + 20:
                # 蓝系：亮深分开
                if b > 200 and r < 130:
                    row += "B"
                else:
                    row += "b"
            elif r > 195 and g > 185 and b > 165 and chroma < 90:
                row += "W"
            elif r < 90 and g < 90 and b < 90:
                row += "K"
            elif r > 185 and g > 170 and b > 140:
                row += "W"
            else:
                row += "g"
        lines.append(row)
    return lines


def qa_all() -> dict:
    report = {"generated_by": "generate-a.py", "coordinate_space": "1024 master, premultiplied downsample", "schemes": {}}
    expected_sizes = {"master": 1024, "preview": 512}
    for s in SCHEMES:
        sid = s["id"]
        entry = {"files": {}, "checks": {}}
        for sz in [1024, 512] + SIZES_ALL:
            if sz == 1024:
                name = f"{sid}-master-1024.png"
            elif sz == 512:
                name = f"{sid}-preview-512.png"
            else:
                name = f"{sid}-{sz}.png"
            p = ROOT / name
            im = Image.open(p).convert("RGBA")
            arr = np.asarray(im)
            h, w = arr.shape[:2]
            alpha = arr[..., 3]
            corners = [int(alpha[0, 0]), int(alpha[0, -1]), int(alpha[-1, 0]), int(alpha[-1, -1])]
            border_alpha_max = int(max(alpha[0, :].max(), alpha[-1, :].max(), alpha[:, 0].max(), alpha[:, -1].max()))
            opaque_frac = float((alpha >= 128).mean())
            semi_frac = float(((alpha > 0) & (alpha < 255)).mean())
            entry["files"][str(sz)] = {
                "path": name,
                "dimensions": [w, h],
                "mode": im.mode,
                "corners_alpha": corners,
                "border_alpha_max": border_alpha_max,
                "opaque_fraction": round(opaque_frac, 4),
                "semi_transparent_fraction": round(semi_frac, 4),
            }
        # 尺寸/透明度断言
        for sz in [1024, 512] + SIZES_ALL:
            info = entry["files"][str(sz)]
            assert info["dimensions"] == [sz, sz], (sid, sz, info["dimensions"])
            assert info["corners_alpha"] == [0, 0, 0, 0], (sid, sz, "corners not transparent")
            assert info["border_alpha_max"] == 0, (sid, sz, "border not transparent")
            assert 0.45 < info["opaque_fraction"] < 0.95, (sid, sz, info["opaque_fraction"])
        # 颜色锚点（1024 母版实际像素，非硬编码）
        master = np.asarray(Image.open(ROOT / f"{sid}-master-1024.png").convert("RGBA"))
        if sid == "a1":
            samples = {"ikb_tile": (512, 130), "paper_d": (300, 512), "arrow_void": (534, 440)}
        elif sid == "a2":
            samples = {"paper": (150, 150), "ink_d": (500, 200), "ikb_ribbon": (740, 820)}
        else:
            samples = {"ink_tile": (512, 150), "paper_d": (270, 512), "ikb_dot": (782, 738)}
        entry["anchor_samples"] = {}
        for label, (x, y) in samples.items():
            px = master[y, x]
            entry["anchor_samples"][label] = {"xy": [x, y], "rgba": [int(v) for v in px], "hex": "#{:02X}{:02X}{:02X}".format(*px[:3])}
        # 16/32 自检
        for sz in (16, 32):
            arr = np.asarray(Image.open(ROOT / f"{sid}-{sz}.png").convert("RGBA"))
            rgbp = arr[..., :3].astype(np.float32)
            a = arr[..., 3].astype(np.float32) / 255.0
            mask = a >= 0.5
            # 分类统计（在全不透明区域按颜色聚类到方案角色）
            r, g, b = rgbp[..., 0], rgbp[..., 1], rgbp[..., 2]
            if sid == "a1":
                white = mask & (r > 180) & (g > 175) & (b > 150) & (b - r < 80)
                blue = mask & (b > r + 30) & (b > g + 15)
                roles = {"paper_d_px": int(white.sum()), "blue_px": int(blue.sum()), "total_opaque_px": int(mask.sum())}
            elif sid == "a2":
                blue = mask & (b > r + 30) & (b > g + 20) & (r < 150)
                dark = mask & (r < 100) & (g < 100) & (b < 100)
                paper = mask & ~blue & ~dark
                roles = {"ikb_ribbon_px": int(blue.sum()), "ink_d_px": int(dark.sum()), "paper_px": int(paper.sum()), "total_opaque_px": int(mask.sum())}
            else:
                paper = mask & (r > 165) & (g > 155) & (b > 135)
                blue = mask & (b > r + 45) & (b > g + 20)
                dark = mask & ~paper & ~blue & (r < 110) & (g < 110) & (b < 120)
                roles = {"paper_d_px": int(paper.sum()), "ikb_dot_px": int(blue.sum()), "ink_tile_px": int(dark.sum()), "total_opaque_px": int(mask.sum())}
            # 透明边界检测：四边四个角落外圈像素 alpha=0
            ring_zero = bool(arr[0, :, 3].max() == 0 and arr[-1, :, 3].max() == 0 and arr[:, 0, 3].max() == 0 and arr[:, -1, 3].max() == 0)
            bbox_a = mask.nonzero()
            bbox = [int(bbox_a[1].min()), int(bbox_a[0].min()), int(bbox_a[1].max()) + 1, int(bbox_a[0].max()) + 1] if len(bbox_a[0]) else None
            grid = ascii_pixel_grid(arr, sid, sz)
            entry["checks"][str(sz)] = {
                "roles_px": roles,
                "border_ring_fully_transparent": ring_zero,
                "opaque_half_alpha_bbox": bbox,
                "ascii_pixels": grid,
            }
        report["schemes"][sid] = entry
    # 预览板检查
    pv = Image.open(ROOT / "preview-a.png")
    pva = np.asarray(pv.convert("RGB"))
    report["preview"] = {"dimensions": [pv.width, pv.height], "mode": pv.mode}
    assert pv.size == (1600, 1000), pv.size
    # 检查浅区/深区实际存在
    report["preview"]["light_pane_pixel"] = hex_of(pva[150, 70])
    report["preview"]["dark_pane_pixel"] = hex_of(pva[580, 70])
    return report


def main():
    if hasattr(sys.stdout, "reconfigure"):
        try:
            sys.stdout.reconfigure(encoding="utf-8", errors="replace")
        except Exception:
            pass
    parser = argparse.ArgumentParser(description="生成 DMaster lab-a 三套图标、对比预览与自检报告")
    parser.add_argument("--skip-qa", action="store_true", help="只生成，不做像素自检")
    args = parser.parse_args()
    masters = generate_icons()
    preview = draw_board(masters)
    preview.save(ROOT / "preview-a.png", optimize=True)
    inspect = make_pixel_inspect(masters)
    inspect.save(ROOT / "qa-a-pixel-inspect.png", optimize=True)
    if not args.skip_qa:
        report = qa_all()
        (ROOT / "qa-report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
        print("== 16px 自检（每个字符为一个实际像素；. 透明，B 蓝，b 深蓝，W 纸白，K 墨黑，· 半透明，g 混合）==")
        for s in SCHEMES:
            entry = report["schemes"][s["id"]]
            print(f"\n[{s['code']} {s['name']}] 16px roles={entry['checks']['16']['roles_px']} border={entry['checks']['16']['border_ring_fully_transparent']}")
            print("\n".join(entry["checks"]["16"]["ascii_pixels"]))
            print(f"[{s['code']} {s['name']}] 32px roles={entry['checks']['32']['roles_px']} border={entry['checks']['32']['border_ring_fully_transparent']}")
        print("\n输出文件：")
        for p in sorted(ROOT.glob("a*-*.png")):
            print(" ", p.name)
        print("  preview-a.png")
        print("  qa-a-pixel-inspect.png")
        print("  qa-report.json")
    else:
        print("已生成图标与预览（跳过自检）")


if __name__ == "__main__":
    main()
