#!/usr/bin/env python3
"""DMaster「墨 D · 蓝降」图标生成器（Swiss Paper / 瑞士纸张）。

原创几何矢量：全部图形由矩形、右半椭圆与三角形构成，不依赖第三方素材。
仅使用 UI 色板：暖纸 #F2EEE4 / 纸白 #FBF8F1 / 墨黑 #131312 / IKB 克莱因蓝 #1E3EFF。
无渐变、无阴影、无发光、无圆角。

从仓库根目录运行：
    python docs/branding/generate_icon.py
    python docs/branding/generate_icon.py --check      # 仅重新校验现有文件

依赖：Python 3.10+ 与 Pillow（开发时版本 Pillow 13.0.0 / Python 3.13）。
输出（相对仓库根目录）：
    src/DMaster.App/Assets/DMaster.ico
    src/DMaster.App/Assets/DMaster-about.png
    browser-extension/icon16.png icon32.png icon48.png icon128.png
    docs/branding/icon-master.png icon-preview.png icon-preview.html
"""
from __future__ import annotations

import argparse
import io
import json
import math
import struct
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

# --------------------------------------------------------------------------
# 1. 色板与几何常量（画布坐标以 1024 为基准，全部直角 / 实色）
# --------------------------------------------------------------------------
S = 1024
PAPER = (242, 238, 228, 255)   # #F2EEE4 暖纸
WHITE = (251, 248, 241, 255)   # #FBF8F1 纸白
INK = (19, 19, 18, 255)        # #131312 墨黑
IKB = (30, 62, 255, 255)       # #1E3EFF IKB 克莱因蓝
GRID = (231, 224, 210, 255)    # 仅大尺寸可见的极细纸面网格

PALETTE = {"暖纸": "#F2EEE4", "纸白": "#FBF8F1", "墨黑": "#131312", "IKB": "#1E3EFF"}

FRAME = 52            # 外框墨边厚度（1024 基准）；16px 下约 0.81px
GRID_STEP = 64        # 纸面网格间距；16px 下自然消失

# 字母 D：粗竖笔 + 右半椭圆字碗
D_X0 = 152            # 竖笔左边界
D_CX = 340            # 竖笔右边界 = 字碗圆心 x = 字腔平直左边界
D_CY = 512
D_RX, D_RY = 532, 358       # 外字碗半径 → D 外接框 (152,154)-(872,870)，左右留白各 152
H_RX, H_RY = 292, 220      # 字腔（右半椭圆）半径 → 字腔 (340,292)-(632,732)

# 纸白下行箭头（「蓝降」）：宽杆 + 等肩箭头，压在字腔与字碗之上。
# 箭头顶部在 IKB 字腔内，肩部两翼与箭尖越过字腔落在墨黑上：白/蓝 6.21:1、白/墨 17.53:1。
# 用放大的实色几何保证 16px 仍有一根 ≥2px 的白杆和 ~5.5px 宽的白箭头；箭头整体在 D 外轮廓内。
ARROW_X = D_CX + H_RX / 2   # 486：字腔的中轴
ARROW_STEM_HALF = 66        # 白杆宽 132 → 16px 下约 2.06px
ARROW_HEAD_HALF = 184       # 箭头宽 368 → 16px 下约 5.75px
ARROW_TOP = 356
ARROW_SHOULDER = 556
ARROW_TIP = 744

ICO_SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
BROWSER_SIZES = (16, 32, 48, 128)
ABOUT_SIZE = 512
MASTER_SIZE = 1024
SIGNATURE = "DMaster · D-DROP / Swiss Paper brand mark"


def _render_hi(scale: int = 4) -> Image.Image:
    """按 1024 基准坐标绘制放大后的矢量画布（返回 1024*scale 方形 RGBA）。"""
    w = S * scale
    img = Image.new("RGBA", (w, w), PAPER)
    d = ImageDraw.Draw(img)

    def R(x0, y0, x1, y1, fill):
        # 以浮点坐标取整，保证相邻同色块无缝
        d.rectangle([round(x0 * scale), round(y0 * scale),
                     round(x1 * scale) - 1, round(y1 * scale) - 1], fill=fill)

    def E(cx, cy, rx, ry, fill, start=None, end=None):
        box = [round((cx - rx) * scale), round((cy - ry) * scale),
               round((cx + rx) * scale) - 1, round((cy + ry) * scale) - 1]
        if start is None:
            d.ellipse(box, fill=fill)
        else:
            d.pieslice(box, start, end, fill=fill)

    def P(pts, fill):
        d.polygon([(round(x * scale), round(y * scale)) for x, y in pts], fill=fill)

    # 1) 粗墨方框 + 暖纸内场
    R(0, 0, S, S, INK)
    R(FRAME, FRAME, S - FRAME, S - FRAME, PAPER)

    # 2) 暖纸内场上的极细网格（必须在纸面之后画，才不会被纸面覆盖）；
    #    大尺寸给出版面秩序感，16–32px 被面积采样平均成几乎不可见的纸色微差。
    half = 1.5
    for i in range(GRID_STEP, S, GRID_STEP):
        R(i - half, FRAME, i + half, S - FRAME, GRID)
        R(FRAME, i - half, S - FRAME, i + half, GRID)

    # 3) 墨黑几何 D：右半椭圆 + 竖笔矩形
    E(D_CX, D_CY, D_RX, D_RY, INK, -90, 90)
    R(D_X0, D_CY - D_RY, D_CX, D_CY + D_RY, INK)

    # 4) IKB 字腔：右半椭圆，平直一侧贴着墨黑竖笔
    E(D_CX, D_CY, H_RX, H_RY, IKB, -90, 90)

    # 5) 纸白粗箭头：居中于字腔，留出安全边距
    ax = ARROW_X
    P([(ax - ARROW_STEM_HALF, ARROW_TOP),
       (ax + ARROW_STEM_HALF, ARROW_TOP),
       (ax + ARROW_STEM_HALF, ARROW_SHOULDER),
       (ax + ARROW_HEAD_HALF, ARROW_SHOULDER),
       (ax, ARROW_TIP),
       (ax - ARROW_HEAD_HALF, ARROW_SHOULDER),
       (ax - ARROW_STEM_HALF, ARROW_SHOULDER)], WHITE)
    return img


def render_master() -> Image.Image:
    """1024×1024 抗锯齿母版。"""
    hi = _render_hi(4)
    return hi.resize((MASTER_SIZE, MASTER_SIZE), Image.Resampling.LANCZOS)


def render_from_hi(hi: Image.Image, size: int, *, resample=Image.Resampling.LANCZOS) -> Image.Image:
    """从高分辨率矢量画布直接缩到目标尺寸，避免级联重采样。"""
    # hi 为 4096；直接缩到目标，得到干净面积采样
    return hi.resize((size, size), resample)


def frame_from_hi(hi: Image.Image, size: int) -> Image.Image:
    """输出帧统一用面积平均（BOX）：4× 超采样下无振铃、无白边。

    LANCZOS 的负瓣会在墨黑/暖纸交界产生过冲亮边，在 16–32px 会变成噪点；
    BOX 给出纯净的部分覆盖抗锯齿。网格线在 ≤32px 时恰被面积平均抹平。
    """
    return hi.resize((size, size), Image.Resampling.BOX)


# --------------------------------------------------------------------------
# 2. ICO 写入：<256 使用 32bpp BGRA DIB + AND 掩码（兼容旧外壳），256 使用 PNG
# --------------------------------------------------------------------------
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
    """不依赖 Pillow 的 ICO 目录解析，验证每一帧。"""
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
        out.append({"size": w or 256, "bytes": nbytes, "bpp": bpp, "encoding": kind,
                    "offset": off})
    assert count == len(ICO_SIZES) and sorted(e["size"] for e in out) == sorted(ICO_SIZES)
    return out


# --------------------------------------------------------------------------
# 3. 程序化验收：色板覆盖率、边界、透明孔洞、对比度
# --------------------------------------------------------------------------
def _srgb_lum(c):
    def lin(v):
        v /= 255.0
        return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4
    return 0.2126 * lin(c[0]) + 0.7152 * lin(c[1]) + 0.0722 * lin(c[2])


def contrast(a, b):
    la, lb = _srgb_lum(a), _srgb_lum(b)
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
    # 透明孔洞：全图外接的透明连通域以外的透明像素（4 邻接）
    solid_bbox = im.getbbox()
    # 归类：按与四种主色的欧氏距离取最近者（用于抗锯齿混合后的视觉面积估计）
    base = [INK, PAPER, WHITE, IKB]
    names = ["墨黑", "暖纸", "纸白", "IKB"]
    counts = [0, 0, 0, 0]
    exact = [0, 0, 0, 0]
    dark = blue = light = 0
    blue_colors = []
    for r, g, b, a in px:
        if a == 0:
            continue
        d = [((r - c[0]) ** 2 + (g - c[1]) ** 2 + (b - c[2]) ** 2) for c in base]
        j = min(range(4), key=lambda k: d[k])
        counts[j] += 1
        if d[j] == 0:
            exact[j] += 1
        if r < 80 and g < 80 and b < 80:
            dark += 1
        elif b > 140 and b - r > 80:
            blue += 1
            blue_colors.append((r, g, b))
        elif r > 180 and g > 170 and b > 150:
            light += 1
    # 内部透明孔洞：对 alpha<255 的像素做连通域，若完全被不透明像素包围则算孔洞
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
        "nearest_palette_pct": {names[i]: round(100 * counts[i] / vis, 2) for i in range(4)},
        "exact_palette_pct": {names[i]: round(100 * exact[i] / vis, 2) for i in range(4)},
        "dark_px": dark, "blue_px": blue, "light_px": light,
        "dark_pct": round(100 * dark / vis, 2), "blue_pct": round(100 * blue / vis, 2),
        "light_pct": round(100 * light / vis, 2),
        "unique_colors": len(set(px)),
    }


def ascii_map(im: Image.Image) -> str:
    """把图标降成字符色块图，便于无视觉通道时检查笔画结构。"""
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
            elif r > 180 and g > 170 and b > 140:
                ch = "o" if (r > 244 and g > 242 and b > 234) else "."
            else:
                ch = "+"
            row.append(ch)
        rows.append("".join(row))
    return "\n".join(rows)


# --------------------------------------------------------------------------
# 4. 输出与预览
# --------------------------------------------------------------------------
def build_outputs(root: Path) -> dict[str, dict]:
    assets = root / "src" / "DMaster.App" / "Assets"
    ext = root / "browser-extension"
    brand = root / "docs" / "branding"
    for d in (assets, ext, brand):
        d.mkdir(parents=True, exist_ok=True)

    hi = _render_hi(4)
    master = hi.resize((MASTER_SIZE, MASTER_SIZE), Image.Resampling.LANCZOS)
    master.save(brand / "icon-master.png", format="PNG", optimize=True)

    # 各尺寸一帧：从 4096 矢量画布直接面积采样；无二次重采样、无振铃
    frames = {s: frame_from_hi(hi, s) for s in ICO_SIZES}
    frames[ABOUT_SIZE] = frame_from_hi(hi, ABOUT_SIZE)
    write_ico(assets / "DMaster.ico", {s: frames[s] for s in ICO_SIZES})
    frames[ABOUT_SIZE].save(assets / "DMaster-about.png", format="PNG", optimize=True)

    ext_frames = {}
    for s in BROWSER_SIZES:
        im = frame_from_hi(hi, s).convert("RGBA")
        ext_frames[s] = im
        im.save(ext / f"icon{s}.png", format="PNG", optimize=True)

    # 预览图与 HTML 由独立函数生成，便于迭代排版
    import_preview_module = _load_preview()
    import_preview_module.build_preview(root, master, frames, ext_frames)

    stats = {}
    for s in (16, 20, 24, 32, 40, 48, 64, 96, 128, 256, ABOUT_SIZE):
        stats[str(s)] = analyse(frames[s])
    stats["ico"] = read_ico_entries(assets / "DMaster.ico")
    stats["files"] = {
        "src/DMaster.App/Assets/DMaster.ico": (assets / "DMaster.ico").stat().st_size,
        "src/DMaster.App/Assets/DMaster-about.png": (assets / "DMaster-about.png").stat().st_size,
        "docs/branding/icon-master.png": (brand / "icon-master.png").stat().st_size,
        **{f"browser-extension/icon{s}.png": (ext / f"icon{s}.png").stat().st_size for s in BROWSER_SIZES},
    }
    (brand / "validation.json").write_text(json.dumps(stats, ensure_ascii=False, indent=2), encoding="utf-8")
    return stats


def _load_preview():
    import importlib.util
    p = Path(__file__).with_name("preview_icon.py")
    spec = importlib.util.spec_from_file_location("dmaster_preview", p)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2], help="仓库根目录")
    ap.add_argument("--check", action="store_true", help="仅校验现有输出，不重写文件")
    ap.add_argument("--ascii", action="store_true", help="额外打印 16/24/32/48px 字符色块图（无视觉通道时核对笔画）")
    args = ap.parse_args(argv)
    root = args.root.resolve()
    if args.check:
        stats = validate_only(root)
    else:
        stats = build_outputs(root)
    print_summary(stats)
    if args.ascii:
        ico = Image.open(root / "src" / "DMaster.App" / "Assets" / "DMaster.ico")
        for s in (16, 24, 32, 48):
            print(f"===== ICO {s}px（# 墨黑 / B 蓝 / . 暖纸 / o 纸白 / + 混合）=====")
            print(ascii_map(ico.ico.getimage((s, s)).convert("RGBA")))
    return 0


def validate_only(root: Path) -> dict:
    assets = root / "src" / "DMaster.App" / "Assets"
    brand = root / "docs" / "branding"
    ext = root / "browser-extension"
    hi = _render_hi(4)
    ico = Image.open(assets / "DMaster.ico")
    stats = {"ico": read_ico_entries(assets / "DMaster.ico")}
    for s in ICO_SIZES + (ABOUT_SIZE,):
        if s == ABOUT_SIZE:
            im = Image.open(assets / "DMaster-about.png")
            assert im.size == (ABOUT_SIZE, ABOUT_SIZE), im.size
        else:
            im = ico.ico.getimage((s, s))
        expected = frame_from_hi(hi, s)
        assert im.convert("RGBA").tobytes() == expected.tobytes(), f"{s}px 帧与生成器当前几何不一致，请重新运行不带 --check 的生成"
        stats[str(s)] = analyse(im)
    for s in BROWSER_SIZES:
        im = Image.open(ext / f"icon{s}.png")
        assert im.size == (s, s) and im.mode == "RGBA", (s, im.size, im.mode)
        assert im.tobytes() == frame_from_hi(hi, s).tobytes(), f"icon{s}.png 与生成器当前几何不一致"
    stats["files"] = {
        "src/DMaster.App/Assets/DMaster.ico": (assets / "DMaster.ico").stat().st_size,
        "src/DMaster.App/Assets/DMaster-about.png": (assets / "DMaster-about.png").stat().st_size,
        "docs/branding/icon-master.png": (brand / "icon-master.png").stat().st_size,
        **{f"browser-extension/icon{s}.png": (ext / f"icon{s}.png").stat().st_size for s in BROWSER_SIZES},
    }
    return stats


def print_summary(stats: dict) -> None:
    print("=" * 78)
    print("DMaster 图标程序化验收（最近色板归类 / 主色存在性 / 透明边界）")
    print("=" * 78)
    for s in ("16", "20", "24", "32", "40", "48", "64", "96", "128", "256", "512"):
        st = stats[s]
        print(f"{int(s):>3}px bbox={st['opaque_bbox']} 透明={st['transparent_px']}px 半透明={st['semi_px']}px 内部孔洞={st['interior_transparent_holes_px']}px 唯一色={st['unique_colors']:>4} | "
              f"墨{st['dark_pct']:5.1f}% 蓝{st['blue_pct']:5.1f}% 亮{st['light_pct']:5.1f}% | 最近色板={st['nearest_palette_pct']}")
    print("ICO 帧：", ", ".join(f"{e['size']}px/{e['encoding']}/{e['bytes']}B" for e in stats["ico"]))
    if "files" in stats:
        print("文件字节：", stats["files"])
    print("sRGB WCAG 对比：墨黑/暖纸 = %.2f:1；纸白/IKB = %.2f:1；墨黑/纸白 = %.2f:1；IKB/暖纸 = %.2f:1；纸白/墨黑 = %.2f:1" % (
        contrast(INK, PAPER), contrast(WHITE, IKB), contrast(INK, WHITE), contrast(IKB, PAPER), contrast(WHITE, INK)))


if __name__ == "__main__":
    sys.exit(main())
