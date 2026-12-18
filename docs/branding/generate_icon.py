#!/usr/bin/env python3
"""DMaster「蓝盘落点 / Blue Landing」图标生成器（Lab B · B1，下载优先）。

用户确认的大稿：暖纸圆角方牌上，IKB 蓝盘圆心 (512,512)、半径 370；
墨箭水平居中于 x=512（与盘同心），并相对初稿整体上移 5px：
顶 y=119 / 肩 y=561 / 尖 y=857；墨箭外扩 25px 的暖纸色留缝（keyline）。
16–24px 用 xs 简化稿，32–64px 用 sm 简化稿，96px 及以上用完整大稿。
仅用三色：暖纸 #F3EAD8 / 墨黑 #141518 / IKB #1334E5；圆角 72px 为真实透明抗锯齿。

从仓库根目录运行：
    python docs/branding/generate_icon.py
    python docs/branding/generate_icon.py --check
    python docs/branding/generate_icon.py --check --ascii

输出：
    src/DMaster.App/Assets/DMaster.ico
    src/DMaster.App/Assets/DMaster-about.png
    browser-extension/icon16.png icon32.png icon48.png icon128.png
    docs/branding/icon-master.png icon-preview.png icon-preview.html validation.json
依赖：Python 3.13 / Pillow 13.0 / NumPy 2.5（可用较新的 Pillow 13、NumPy 2）。
"""
from __future__ import annotations

import argparse
import io
import json
import math
import struct
import sys
from functools import lru_cache
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

# 1. 色板与几何（1024 逻辑基准）
S = 1024
SS = 4
R = S * SS
TILE_RADIUS = 72
PAPER = (243, 234, 216, 255)   # #F3EAD8 暖纸
INK = (20, 21, 24, 255)        # #141518 墨黑
IKB = (19, 52, 229, 255)       # #1334E5 IKB 蓝
PALETTE = {"暖纸": "#F3EAD8", "墨黑": "#141518", "IKB": "#1334E5"}

ICO_SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
BROWSER_SIZES = (16, 32, 48, 128)
ABOUT_SIZE = 512
MASTER_SIZE = 1024
SIGNATURE = "DMaster · BLUE LANDING / Lab B B1 (download-first Swiss Poster Editorial)"
DETAIL_BY_SIZE = {
    16: "xs", 20: "xs", 24: "xs",
    32: "sm", 40: "sm", 48: "sm", 64: "sm",
    96: "lg", 128: "lg", 256: "lg", 512: "lg", 1024: "lg",
}


def _i(v: float) -> int:
    return int(round(v * SS))


def _box(x0: float, y0: float, x1: float, y1: float) -> tuple[int, int, int, int]:
    return (_i(x0), _i(y0), _i(x1), _i(y1))


def _mask(fill: int = 0) -> Image.Image:
    return Image.new("L", (R, R), fill)


@lru_cache(maxsize=1)
def _tile_mask() -> Image.Image:
    m = _mask(0)
    ImageDraw.Draw(m).rounded_rectangle((0, 0, R - 1, R - 1), radius=_i(TILE_RADIUS), fill=255)
    return m


def _disc_mask(cx: float, cy: float, r: float) -> Image.Image:
    m = _mask(0)
    ImageDraw.Draw(m).ellipse(_box(cx - r, cy - r, cx + r, cy + r), fill=255)
    return m


def _polygon_mask(points: list[tuple[float, float]]) -> Image.Image:
    m = _mask(0)
    ImageDraw.Draw(m).polygon([(_i(x), _i(y)) for x, y in points], fill=255)
    return m


def _expanded_polygon_mask(points: list[tuple[float, float]], pad: float, steps: int = 48) -> Image.Image:
    """多边形与圆的 Minkowski 和，得到均匀圆角外扩的纸色 keyline。"""
    m = _mask(0)
    d = ImageDraw.Draw(m)
    angles = np.linspace(0.0, 2.0 * math.pi, steps, endpoint=False)
    for dx, dy in zip(np.cos(angles) * pad, np.sin(angles) * pad):
        d.polygon([(_i(x + dx), _i(y + dy)) for x, y in points], fill=255)
    return m


def _arrow_points(cx: float, top: float, shaft_hw: float, shoulder_y: float,
                  head_hw: float, tip_y: float) -> list[tuple[float, float]]:
    return [(cx - shaft_hw, top), (cx + shaft_hw, top), (cx + shaft_hw, shoulder_y),
            (cx + head_hw, shoulder_y), (cx, tip_y), (cx - head_hw, shoulder_y),
            (cx - shaft_hw, shoulder_y)]


@lru_cache(maxsize=None)
def _b1_geometry(detail: str) -> tuple[Image.Image, Image.Image, Image.Image]:
    """(蓝盘 mask, 纸色 keyline mask, 墨箭 mask)。"""
    if detail == "xs":
        disc = _disc_mask(512.0, 512.0, 382.0)
        arrow = _arrow_points(512.0, 103.0, 88.0, 553.0, 224.0, 887.0)
        halo = 38.0
    elif detail == "sm":
        disc = _disc_mask(512.0, 512.0, 372.0)
        arrow = _arrow_points(512.0, 117.0, 70.0, 563.0, 200.0, 859.0)
        halo = 31.0
    else:
        # 已确认大稿：中轴 x=512，整体较初稿上移 5px。
        disc = _disc_mask(512.0, 512.0, 370.0)
        arrow = _arrow_points(512.0, 119.0, 64.0, 561.0, 190.0, 857.0)
        halo = 25.0
    return disc, _expanded_polygon_mask(arrow, halo), _polygon_mask(arrow)


@lru_cache(maxsize=None)
def _render_hi(detail: str) -> Image.Image:
    """4096² 超采样画布 + 圆角 alpha。"""
    canvas = Image.new("RGB", (R, R), PAPER[:3])
    disc, paper_keyline, arrow = _b1_geometry(detail)
    canvas.paste(IKB[:3], (0, 0), disc)
    canvas.paste(PAPER[:3], (0, 0), paper_keyline)
    canvas.paste(INK[:3], (0, 0), arrow)
    rgba = canvas.convert("RGBA")
    rgba.putalpha(_tile_mask())
    return rgba


@lru_cache(maxsize=None)
def render_icon(detail: str, size: int) -> Image.Image:
    """与已批准候选 lab-b 相同的管线：4× 超采样 → Lanczos 直接缩到目标尺寸。"""
    return _render_hi(detail).resize((size, size), Image.Resampling.LANCZOS)


def render_master() -> Image.Image:
    return render_icon("lg", MASTER_SIZE)


# 2. ICO：<256 为 32bpp BGRA DIB + AND 掩码；256 为 PNG 帧
def _encode_dib(im: Image.Image) -> bytes:
    im = im.convert("RGBA")
    w, h = im.size
    px = im.load()
    xor = bytearray()
    for y in range(h - 1, -1, -1):
        row = bytearray(w * 4)
        for x in range(w):
            r, g, b, a = px[x, y]
            row[x * 4:x * 4 + 4] = bytes((b, g, r, a))
        xor += row
    mask_stride = ((w + 31) // 32) * 4
    and_mask = bytearray(mask_stride * h)
    for yi, y in enumerate(range(h - 1, -1, -1)):
        base = yi * mask_stride
        for x in range(w):
            if px[x, y][3] < 128:
                and_mask[base + (x >> 3)] |= 0x80 >> (x & 7)
    bih = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0,
                      len(xor) + len(and_mask), 0, 0, 0, 0)
    return bih + bytes(xor) + bytes(and_mask)


def _encode_png(im: Image.Image) -> bytes:
    buf = io.BytesIO()
    im.save(buf, format="PNG", optimize=True)
    return buf.getvalue()


def write_ico(path: Path, frames: dict[int, Image.Image]) -> None:
    sizes = sorted(frames)
    payloads = []
    for s in sizes:
        im = frames[s].convert("RGBA")
        assert im.size == (s, s)
        payloads.append((s, _encode_png(im) if s >= 256 else _encode_dib(im)))
    header = struct.pack("<HHH", 0, 1, len(payloads))
    offset = 6 + 16 * len(payloads)
    entries, blobs = bytearray(), bytearray()
    for s, data in payloads:
        entries += struct.pack("<BBBBHHII", 0 if s == 256 else s, 0 if s == 256 else s,
                               0, 0, 1, 32, len(data), offset)
        blobs += data
        offset += len(data)
    path.write_bytes(header + bytes(entries) + bytes(blobs))


def read_ico_entries(path: Path) -> list[dict]:
    raw = path.read_bytes()
    reserved, typ, count = struct.unpack_from("<HHH", raw, 0)
    assert reserved == 0 and typ == 1, "不是合法 ICO 头"
    out = []
    for i in range(count):
        w, h, cc, res, planes, bpp, nbytes, off = struct.unpack_from("<BBBBHHII", raw, 6 + 16 * i)
        data = raw[off:off + nbytes]
        if data[:8] == b"\x89PNG\r\n\x1a\n":
            im = Image.open(io.BytesIO(data)); kind = "PNG"
            assert im.size == (w or 256, h or 256)
        else:
            kind = "DIB"
            assert data[:4] == struct.pack("<I", 40)
            bw, bh, planes2, bits, comp = struct.unpack_from("<iiHHI", data, 4)
            assert bw == (w or 256) and bh == (h or 256) * 2 and bits == 32 and comp == 0
        out.append({"size": w or 256, "bytes": nbytes, "bpp": bpp, "encoding": kind, "offset": off})
    assert count == len(ICO_SIZES) and [e["size"] for e in out] == list(ICO_SIZES)
    return out


# 3. 程序化验收
def _srgb_lum(c):
    def lin(v):
        v /= 255.0
        return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4
    return 0.2126 * lin(c[0]) + 0.7152 * lin(c[1]) + 0.0722 * lin(c[2])


def contrast(a, b) -> float:
    la, lb = _srgb_lum(a[:3]), _srgb_lum(b[:3])
    hi, lo = max(la, lb), min(la, lb)
    return (hi + 0.05) / (lo + 0.05)


def analyse(im: Image.Image) -> dict:
    im = im.convert("RGBA")
    w, h = im.size
    px = list(im.get_flattened_data()) if hasattr(im, "get_flattened_data") else list(im.getdata())
    n = len(px)
    alpha = [p[3] for p in px]
    transparent = sum(1 for a in alpha if a == 0)
    opaque = sum(1 for a in alpha if a == 255)
    solid_bbox = im.getbbox()
    base = [INK, PAPER, IKB]
    names = ["墨黑", "暖纸", "IKB"]
    counts, exact = [0, 0, 0], [0, 0, 0]
    dark = blue = light = 0
    for r, g, b, a in px:
        if a == 0:
            continue
        d = [((r - c[0]) ** 2 + (g - c[1]) ** 2 + (b - c[2]) ** 2) for c in base]
        j = min(range(3), key=lambda k: d[k])
        counts[j] += 1
        if d[j] == 0:
            exact[j] += 1
        if r < 80 and g < 80 and b < 80:
            dark += 1
        elif b > 140 and b - r > 80:
            blue += 1
        else:
            light += 1
    # 内部透明孔洞：alpha<128 的透明连通域若不接触画布边界即孔洞。
    is_clear = [a < 128 for a in alpha]
    seen = [False] * n
    holes = 0
    for idx in range(n):
        if not is_clear[idx] or seen[idx]:
            continue
        stack = [idx]; seen[idx] = True; touches_border = False; cells = 0
        while stack:
            p = stack.pop(); cells += 1
            x, y = p % w, p // w
            if x == 0 or y == 0 or x == w - 1 or y == h - 1:
                touches_border = True
            for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                nx, ny = x + dx, y + dy
                if 0 <= nx < w and 0 <= ny < h:
                    q = ny * w + nx
                    if is_clear[q] and not seen[q]:
                        seen[q] = True; stack.append(q)
        if not touches_border:
            holes += cells
    vis = sum(counts)
    return {
        "size": [w, h], "mode": im.mode, "opaque_bbox": solid_bbox,
        "transparent_px": transparent, "opaque_px": opaque,
        "semi_px": n - transparent - opaque, "interior_transparent_holes_px": holes,
        "nearest_palette_pct": {names[i]: round(100 * counts[i] / vis, 2) for i in range(3)},
        "exact_palette_pct": {names[i]: round(100 * exact[i] / vis, 2) for i in range(3)},
        "dark_px": dark, "blue_px": blue, "light_px": light,
        "dark_pct": round(100 * dark / vis, 2), "blue_pct": round(100 * blue / vis, 2),
        "light_pct": round(100 * light / vis, 2), "unique_colors": len(set(px)),
    }


def ascii_map(im: Image.Image) -> str:
    """字符色块图：# 墨黑 / B 蓝 / . 暖纸 / + 抗锯齿混合 / 空格透明。"""
    im = im.convert("RGBA")
    w, h = im.size
    rows = []
    for y in range(h):
        row = []
        for x in range(w):
            r, g, b, a = im.getpixel((x, y))
            if a < 64:
                ch = " "
            elif r < 90 and g < 90 and b < 90:
                ch = "#"
            elif b > 120 and b - r > 40:
                ch = "B" if b > r + 140 else "b"
            elif r > 200 and g > 190 and b > 160:
                ch = "."
            else:
                ch = "+"
            row.append(ch)
        rows.append("".join(row))
    return "\n".join(rows)


# 4. 输出与预览
def _load_preview():
    import importlib.util
    p = Path(__file__).with_name("preview_icon.py")
    spec = importlib.util.spec_from_file_location("dmaster_preview", p)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def _detail_map() -> dict:
    return {str(k): v for k, v in DETAIL_BY_SIZE.items() if k in list(ICO_SIZES) + [ABOUT_SIZE, MASTER_SIZE]}


def _collect_stats() -> dict:
    stats = {"signature": SIGNATURE, "design": "蓝盘落点 / Blue Landing（Lab B · B1，墨箭居中并上移 5px）", "detail_map": _detail_map()}
    for s in list(ICO_SIZES) + [ABOUT_SIZE, MASTER_SIZE]:
        stats[str(s)] = analyse(render_icon(DETAIL_BY_SIZE[s], s))
    return stats


def build_outputs(root: Path) -> dict:
    assets = root / "src" / "DMaster.App" / "Assets"
    ext = root / "browser-extension"
    brand = root / "docs" / "branding"
    for d in (assets, ext, brand):
        d.mkdir(parents=True, exist_ok=True)

    master = render_master()
    master.save(brand / "icon-master.png", format="PNG", optimize=True)

    frames = {s: render_icon(DETAIL_BY_SIZE[s], s) for s in ICO_SIZES}
    about = render_icon("lg", ABOUT_SIZE)
    write_ico(assets / "DMaster.ico", frames)
    about.save(assets / "DMaster-about.png", format="PNG", optimize=True)

    ext_frames = {}
    for s in BROWSER_SIZES:
        im_ = render_icon(DETAIL_BY_SIZE[s], s).convert("RGBA")
        ext_frames[s] = im_
        im_.save(ext / f"icon{s}.png", format="PNG", optimize=True)

    _load_preview().build_preview(root, master, frames, ext_frames)

    stats = _collect_stats()
    stats["ico"] = read_ico_entries(assets / "DMaster.ico")
    stats["files"] = {
        "src/DMaster.App/Assets/DMaster.ico": (assets / "DMaster.ico").stat().st_size,
        "src/DMaster.App/Assets/DMaster-about.png": (assets / "DMaster-about.png").stat().st_size,
        "docs/branding/icon-master.png": (brand / "icon-master.png").stat().st_size,
        **{f"browser-extension/icon{s}.png": (ext / f"icon{s}.png").stat().st_size for s in BROWSER_SIZES},
    }
    (brand / "validation.json").write_text(json.dumps(stats, ensure_ascii=False, indent=2), encoding="utf-8")
    return stats


def validate_only(root: Path) -> dict:
    assets = root / "src" / "DMaster.App" / "Assets"
    brand = root / "docs" / "branding"
    ext = root / "browser-extension"

    master = Image.open(brand / "icon-master.png")
    assert master.size == (MASTER_SIZE, MASTER_SIZE) and master.mode == "RGBA"
    assert master.tobytes() == render_master().tobytes(), "icon-master.png 与生成器当前几何不一致"

    ico = Image.open(assets / "DMaster.ico")
    stats = {"signature": SIGNATURE, "design": "蓝盘落点 / Blue Landing（Lab B · B1，墨箭居中并上移 5px）", "detail_map": _detail_map(),
             "ico": read_ico_entries(assets / "DMaster.ico")}
    for s in list(ICO_SIZES) + [ABOUT_SIZE, MASTER_SIZE]:
        expected = render_icon(DETAIL_BY_SIZE[s], s).convert("RGBA")
        if s == MASTER_SIZE:
            im = master
        elif s == ABOUT_SIZE:
            im = Image.open(assets / "DMaster-about.png")
            assert im.size == (ABOUT_SIZE, ABOUT_SIZE) and im.mode == "RGBA", im.size
        else:
            im = ico.ico.getimage((s, s))
        assert im.convert("RGBA").tobytes() == expected.tobytes(), f"{s}px 帧与生成器当前几何不一致，请重新运行生成器"
        st = analyse(im)
        assert st["interior_transparent_holes_px"] == 0, f"{s}px 出现内部透明孔洞"
        assert st["nearest_palette_pct"]["IKB"] > 0 and st["nearest_palette_pct"]["墨黑"] > 0, f"{s}px 三色不完整"
        stats[str(s)] = st
    for s in BROWSER_SIZES:
        im = Image.open(ext / f"icon{s}.png")
        assert im.size == (s, s) and im.mode == "RGBA", (s, im.size, im.mode)
        assert im.tobytes() == render_icon(DETAIL_BY_SIZE[s], s).convert("RGBA").tobytes(), f"icon{s}.png 与生成器当前几何不一致"
    stats["files"] = {
        "src/DMaster.App/Assets/DMaster.ico": (assets / "DMaster.ico").stat().st_size,
        "src/DMaster.App/Assets/DMaster-about.png": (assets / "DMaster-about.png").stat().st_size,
        "docs/branding/icon-master.png": (brand / "icon-master.png").stat().st_size,
        **{f"browser-extension/icon{s}.png": (ext / f"icon{s}.png").stat().st_size for s in BROWSER_SIZES},
    }
    return stats


def print_summary(stats: dict) -> None:
    print("=" * 82)
    print(f"DMaster 图标程序化验收 · {SIGNATURE}")
    print("=" * 82)
    for s in ("16", "20", "24", "32", "40", "48", "64", "96", "128", "256", "512", "1024"):
        st = stats[s]
        print(f"{int(s):>4}px bbox={st['opaque_bbox']} 透明={st['transparent_px']}px 半透明={st['semi_px']}px "
              f"内部孔洞={st['interior_transparent_holes_px']}px 唯一色={st['unique_colors']:>4} | "
              f"墨{st['dark_pct']:5.1f}% 蓝{st['blue_pct']:5.1f}% 亮{st['light_pct']:5.1f}% | 最近色板={st['nearest_palette_pct']}")
    print("ICO 帧：", ", ".join(f"{e['size']}px/{e['encoding']}/{e['bytes']}B" for e in stats["ico"]))
    if "files" in stats:
        print("文件字节：", stats["files"])
    print("sRGB WCAG 对比：墨黑/暖纸 = %.2f:1；IKB/暖纸 = %.2f:1；墨黑/IKB = %.2f:1" % (
        contrast(INK, PAPER), contrast(IKB, PAPER), contrast(INK, IKB)))


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2], help="仓库根目录")
    ap.add_argument("--check", action="store_true", help="仅校验现有输出，不重写文件")
    ap.add_argument("--ascii", action="store_true", help="额外打印 16/24/32/48px 字符色块图")
    args = ap.parse_args(argv)
    root = args.root.resolve()
    stats = validate_only(root) if args.check else build_outputs(root)
    print_summary(stats)
    if args.ascii:
        ico = Image.open(root / "src" / "DMaster.App" / "Assets" / "DMaster.ico")
        for s in (16, 24, 32, 48):
            print(f"===== ICO {s}px（# 墨黑 / B 蓝 / . 暖纸 / + 混合 / 空格透明）=====")
            print(ascii_map(ico.ico.getimage((s, s)).convert("RGBA")))
    return 0


if __name__ == "__main__":
    sys.exit(main())
