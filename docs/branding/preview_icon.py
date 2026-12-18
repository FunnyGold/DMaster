"""DMaster「蓝盘落点 / Blue Landing」品牌规格页（只负责文档排版，不参与图标几何）。

生成：
    docs/branding/icon-preview.png   1440×1000 规格页
    docs/branding/icon-preview.html  离线 HTML 预览
"""
from __future__ import annotations

from functools import lru_cache
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

BG = (245, 240, 230, 255)
INK = (22, 23, 26, 255)
MUTED = (110, 103, 92, 255)
RULE = (204, 194, 177, 255)
IKB = (19, 52, 229, 255)
PANEL_LIGHT = (255, 253, 248, 255)
PANEL_BORDER = (228, 220, 207, 255)
PANEL_DARK = (21, 23, 28, 255)
PANEL_DARK_BORDER = (45, 49, 58, 255)
LABEL_LIGHT = (112, 105, 95, 255)
LABEL_DARK = (174, 169, 158, 255)
W, H, M = 1440, 1000, 52
RIGHT = W - M
FONT_DIRS = [Path(r"C:\Windows\Fonts"), Path(__file__).resolve().parent / "fonts"]
FONT_FILES = {
    "cn_regular": ["SourceHanSansCN-Regular.otf", "NotoSansCJK-Regular.otf", "msyh.ttc", "simsun.ttc"],
    "cn_medium": ["SourceHanSansCN-Medium.otf", "NotoSansCJK-Medium.otf", "msyh.ttc"],
    "cn_bold": ["SourceHanSansCN-Bold.otf", "NotoSansCJK-Bold.otf", "msyhbd.ttc"],
    "latin": ["bahnschrift.ttf", "segoeuib.ttf", "arialbd.ttf"],
    "latin_regular": ["segoeui.ttf", "arial.ttf"],
    "mono": ["consola.ttf", "DejaVuSansMono.ttf"],
}


@lru_cache(maxsize=None)
def _font_path(kind: str) -> str:
    for d in FONT_DIRS:
        for name in FONT_FILES[kind]:
            if (d / name).is_file():
                return str(d / name)
    raise FileNotFoundError(f"规格页需要字体 {FONT_FILES[kind]}；请安装思源黑体/微软雅黑")


@lru_cache(maxsize=None)
def _font(kind: str, size: int) -> ImageFont.FreeTypeFont:
    return ImageFont.truetype(_font_path(kind), size=size)


def _text(d: ImageDraw.ImageDraw, x: float, y: float, s: str, kind: str, size: int,
          fill=INK, anchor: str = "la", max_w: float | None = None, tracking: float = 0.0) -> float:
    f = _font(kind, size)
    if tracking:
        w = sum(d.textlength(ch, font=f) for ch in s) + tracking * max(0, len(s) - 1)
    else:
        w = d.textlength(s, font=f)
    if max_w is not None and w > max_w:
        raise ValueError(f"文字超出排版宽度：{s!r} 宽 {w:.1f} > {max_w}")
    if not tracking or anchor not in ("la", "lt"):
        d.text((x, y), s, font=f, fill=fill, anchor=anchor)
    else:
        cx = x
        for ch in s:
            d.text((cx, y), ch, font=f, fill=fill, anchor="la")
            cx += d.textlength(ch, font=f) + tracking
    return w


def build_preview(root: Path, master: Image.Image, frames: dict, ext_frames: dict) -> None:
    brand = root / "docs" / "branding"
    im = Image.new("RGBA", (W, H), BG)
    d = ImageDraw.Draw(im)

    # Masthead
    d.rectangle((M, 31, M + 12, 43), fill=IKB)
    _text(d, M + 24, 25, "DMASTER", "latin", 17, INK, tracking=2.4)
    _text(d, M + 143, 28, "/", "latin_regular", 15, MUTED)
    _text(d, M + 162, 25, "BRAND MARK 01", "latin", 17, INK, tracking=2.0)
    _text(d, M + 340, 28, "/", "latin_regular", 15, MUTED)
    _text(d, M + 358, 25, "SWISS POSTER EDITORIAL", "latin", 17, IKB, tracking=1.8)
    _text(d, RIGHT, 26, "蓝盘落点  ·  下载优先", "cn_medium", 17, INK, "ra", max_w=360)
    d.line((M, 64, RIGHT, 64), fill=INK, width=2)
    d.line((M, 69, RIGHT, 69), fill=RULE, width=1)

    # Hero: master specimen
    d.rounded_rectangle((M, 94, M + 388, 494), radius=22, fill=PANEL_LIGHT, outline=PANEL_BORDER, width=1)
    big = master.resize((352, 352), Image.Resampling.LANCZOS)
    im.alpha_composite(big, (M + 18, 112))
    _text(d, M + 20, 472, "MASTER 1024  /  母版展示 352px", "latin", 12, MUTED, tracking=1.2)

    # Concept copy
    tx = 470
    _text(d, tx, 102, "LAB B · B1  /  SELECTED", "latin", 14, IKB, tracking=1.8)
    _text(d, tx - 2, 124, "蓝盘落点", "cn_bold", 58, INK, max_w=366)
    _text(d, tx, 204, "BLUE LANDING", "latin", 24, INK, tracking=3.0, max_w=360)
    lines = [
        "暖纸上，一枚 IKB 大圆如接收盘。",
        "墨色下箭穿过蓝面，以暖纸色留缝分层。",
        "箭头与圆盘中轴 x=512 同心，整体上移 5px，",
        "让下载动作成为第一眼识别。",
    ]
    for i, line in enumerate(lines):
        _text(d, tx, 254 + i * 29, line, "cn_regular", 18, MUTED, max_w=370)
    d.rectangle((tx, 391, tx + 11, 402), fill=IKB)
    _text(d, tx + 21, 382, "下载优先 · 三色构成 · 无渐变 · 无阴影", "cn_medium", 15, INK, max_w=350)

    # Actual 256px on light / dark
    for px, bg, border, label, caption in (
        (850, PANEL_LIGHT, PANEL_BORDER, LABEL_LIGHT, "256 px  ·  浅色界面"),
        (1124, PANEL_DARK, PANEL_DARK_BORDER, LABEL_DARK, "256 px  ·  深色界面"),
    ):
        d.rounded_rectangle((px, 94, px + 263, 434), radius=20, fill=bg, outline=border, width=1)
        d.ellipse((px + 16, 113, px + 23, 120), fill=IKB if bg == PANEL_LIGHT else (112, 141, 255, 255))
        _text(d, px + 30, 107, caption, "cn_medium", 14, label, max_w=215)
        im.alpha_composite(frames[256], (px + 4, 134))
        _text(d, px + 132, 404, "实际像素 ×1", "cn_regular", 12, label, "ma")

    # Palette
    d.line((M, 510, RIGHT, 510), fill=INK, width=2)
    _text(d, M, 526, "PALETTE", "latin", 18, INK, tracking=1.6)
    _text(d, M + 112, 528, "/  三色平涂", "cn_medium", 16, MUTED)
    for sx, name, code, col in (
        (M + 270, "暖纸  WARM PAPER", "#F3EAD8", (243, 234, 216, 255)),
        (M + 500, "墨黑  INK", "#141518", (20, 21, 24, 255)),
        (M + 696, "IKB 蓝", "#1334E5", (19, 52, 229, 255)),
    ):
        d.rectangle((sx, 530, sx + 36, 566), fill=col, outline=INK, width=1)
        _text(d, sx + 46, 530, name, "cn_medium", 14, INK, max_w=130)
        _text(d, sx + 46, 549, code, "mono", 12, MUTED)
    _text(d, RIGHT, 540, "真实透明圆角  ·  ICO 10 帧  ·  分级小尺寸", "cn_regular", 14, MUTED, "ra", max_w=360)
    d.line((M, 590, RIGHT, 590), fill=RULE, width=1)

    # Size ladder: actual ICO frames, 1:1
    _text(d, M, 606, "SIZE LADDER", "latin", 19, INK, tracking=1.6)
    _text(d, M + 145, 607, "/  尺寸阶梯", "cn_medium", 17, INK)
    _text(d, 986, 610, "实际像素 1:1 不缩放", "cn_regular", 14, MUTED, "ra")
    size_list = [64, 48, 32, 24, 16]
    x_start = {64: 224, 48: 334, 32: 438, 24: 524, 16: 610}
    for ry, bg, border, fg, sub, label, note in (
        (654, PANEL_LIGHT, PANEL_BORDER, INK, LABEL_LIGHT, "浅色界面  LIGHT", "16px 专用稿：加粗墨箭 · 加宽留缝 · 放大蓝盘"),
        (754, PANEL_DARK, PANEL_DARK_BORDER, (255, 251, 241, 255), LABEL_DARK, "深色界面  DARK", "16px 专用稿：加粗墨箭 · 加宽留缝 · 保留三色"),
    ):
        d.rounded_rectangle((M, ry, 986, ry + 88), radius=14, fill=bg, outline=border, width=1)
        _text(d, M + 20, ry + 16, label, "cn_medium", 15, sub, max_w=134)
        d.line((M + 160, ry + 17, M + 160, ry + 72), fill=RULE if bg == PANEL_LIGHT else (61, 64, 74, 255), width=1)
        for s in size_list:
            ix = x_start[s]
            im.alpha_composite(frames[s], (ix, ry + 4 + (64 - s) // 2))
            _text(d, ix + s / 2, ry + 69, f"{s} px", "mono", 12, sub, "ma")
        _text(d, 968, ry + 29, note, "cn_regular", 14, sub, "ra", max_w=300)

    # Nearest-neighbour inspection
    d.rounded_rectangle((1010, 654, RIGHT, 842), radius=14, fill=PANEL_LIGHT, outline=PANEL_BORDER, width=1)
    _text(d, 1030, 666, "PIXEL CHECK  /  最近邻放大", "cn_medium", 15, INK, max_w=320)
    base_y = 810
    for s, factor, x in ((16, 6, 1044), (24, 3, 1180), (32, 2, 1286)):
        z = frames[s].resize((s * factor, s * factor), Image.Resampling.NEAREST)
        im.alpha_composite(z, (x, base_y - s * factor))
        _text(d, x + s * factor / 2, 821, f"{s}px ×{factor}", "mono", 12, MUTED, "ma")

    # Footer
    d.line((M, 898, RIGHT, 898), fill=INK, width=2)
    _text(d, M, 914, "蓝盘落点 / Blue Landing", "cn_bold", 20, INK)
    _text(d, M + 265, 919, "DMaster 图标规范  ·  Lab B · B1  ·  Python + Pillow + NumPy 程序化生成", "cn_regular", 14, MUTED, max_w=780)
    _text(d, RIGHT, 918, "MASTER 1024  ·  ICO 16–256 / 10 FRAMES", "latin", 12, MUTED, "ra")
    im.convert("RGB").save(brand / "icon-preview.png", format="PNG", optimize=True)

    # Lightweight offline HTML companion; exact pixel proof lives in icon-preview.png.
    html = """<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>DMaster · 蓝盘落点 Blue Landing 图标预览</title>
<style>
:root{--paper:#F3EAD8;--ink:#141518;--ikb:#1334E5;--board:#F5F0E6;--muted:#6E675C;--rule:#CCC2B1}
*{box-sizing:border-box}body{margin:0;background:var(--board);color:var(--ink);font-family:"Microsoft YaHei","PingFang SC",sans-serif;line-height:1.65}
main{max-width:1160px;margin:0 auto;padding:38px 24px 64px}header{display:flex;align-items:center;gap:12px;border-bottom:3px solid var(--ink);padding-bottom:16px}
.mark{width:12px;height:12px;background:var(--ikb);flex:none}.brand{font-family:Bahnschrift,"Arial Narrow",sans-serif;font-weight:700;letter-spacing:.12em;font-size:18px}header nav{margin-left:auto;font-weight:600;font-size:15px}
.hero{display:grid;grid-template-columns:minmax(0,1fr) minmax(0,1.08fr);gap:42px;align-items:center;margin:34px 0 36px}.stage{background:#fffdf8;border:1px solid #e4dccf;border-radius:22px;padding:22px}.art{width:100%;height:auto;display:block;border-radius:20px}
.kicker{font-family:Bahnschrift,sans-serif;font-weight:700;color:var(--ikb);font-size:14px;letter-spacing:.14em;margin:0 0 8px}h1{font-size:clamp(48px,7vw,70px);line-height:1.06;margin:0 0 8px;letter-spacing:.02em}.en{font-family:Bahnschrift,sans-serif;font-weight:700;font-size:23px;letter-spacing:.16em;margin:0 0 22px}
.hero p{font-size:17px;color:var(--muted);margin:0 0 16px;max-width:34em}.hero p strong{color:var(--ink)}.chips{display:flex;flex-wrap:wrap;gap:8px;margin-top:20px}.chip{font-family:Consolas,"Microsoft YaHei",monospace;font-size:13px;font-weight:700;border:1px solid var(--rule);background:#fffdf8;padding:5px 10px;border-radius:5px}.chip i{display:inline-block;width:10px;height:10px;margin-right:6px;border:1px solid var(--ink);vertical-align:-1px}
h2{font-family:Bahnschrift,"Microsoft YaHei",sans-serif;font-size:20px;border-top:2px solid var(--ink);padding-top:14px;margin:34px 0 14px}h2 small{font-weight:400;color:var(--muted);margin-left:10px;font-family:"Microsoft YaHei",sans-serif}
.surfaces{display:grid;grid-template-columns:1fr 1fr;gap:16px}.surface{padding:18px;display:flex;flex-direction:column;align-items:center;gap:12px;border-radius:16px}.surface.light{background:#fffdf8;border:1px solid #e4dccf}.surface.dark{background:#15171c;color:#aea99e}.surface img{width:256px;height:256px;display:block}.surface .label{font-size:13px;font-weight:600}
.ladder{display:grid;gap:10px}.row{display:flex;align-items:flex-end;flex-wrap:wrap;gap:28px;padding:16px 22px;border-radius:14px}.row.light{background:#fffdf8;border:1px solid #e4dccf}.row.dark{background:#15171c;color:#f3ead8}.row .tag{font-weight:600;font-size:14px;min-width:104px}.unit{display:flex;flex-direction:column;align-items:center;gap:5px;font-family:Consolas,monospace;font-size:12px;font-weight:700}.unit img{display:block}.note{font-size:13px;color:var(--muted)}
table{width:100%;border-collapse:collapse;background:#fffdf8;margin-top:8px;font-size:14px;border-radius:8px;overflow:hidden}th,td{text-align:left;padding:9px 12px;border-bottom:1px solid #e4dccf}th{font-size:13px;background:var(--paper)}code{font-family:Consolas,monospace;font-size:.94em}a{color:var(--ikb)}
footer{border-top:1px solid var(--rule);margin-top:34px;padding-top:14px;font-size:13px;display:flex;gap:18px;flex-wrap:wrap;justify-content:space-between;color:var(--muted)}
@media(max-width:800px){.hero{grid-template-columns:1fr}.surfaces{grid-template-columns:1fr}header nav{display:none}}
</style></head><body><main>
<header><span class="mark"></span><span class="brand">DMASTER&nbsp;&nbsp;/&nbsp;&nbsp;BRAND MARK 01</span><nav>SWISS POSTER EDITORIAL · 蓝盘落点</nav></header>
<section class="hero"><div class="stage"><img class="art" src="icon-master.png" width="1024" height="1024" alt="蓝盘落点 1024px 母版：暖纸上 IKB 蓝盘与居中墨色下载箭头"></div>
<div><p class="kicker">LAB B · B1 / SELECTED</p><h1>蓝盘落点</h1><p class="en">BLUE LANDING</p>
<p><strong>暖纸上，一枚 IKB 大圆如接收盘。</strong>墨色下箭穿过蓝面，以暖纸色留缝分层；箭头与圆盘中轴 x=512 同心，整体上移 5px，让下载动作成为第一眼识别。</p>
<div class="chips"><span class="chip"><i style="background:#F3EAD8"></i>#F3EAD8 暖纸</span><span class="chip"><i style="background:#141518"></i>#141518 墨黑</span><span class="chip"><i style="background:#1334E5"></i>#1334E5 IKB</span></div>
<p style="margin-top:18px;font-size:14px">完整规格页见 <a href="icon-preview.png">icon-preview.png</a> · 1024px 母版见 <a href="icon-master.png">icon-master.png</a></p></div></section>
<h2>实际尺寸 · 256px<small>浅色 / 深色界面（同一张图标，不缩放）</small></h2><section class="surfaces">
<div class="surface light"><img src="../../src/DMaster.App/Assets/DMaster-about.png" width="256" height="256" alt="蓝盘落点 256px 浅底"><span class="label">浅色界面</span></div>
<div class="surface dark"><img src="../../src/DMaster.App/Assets/DMaster-about.png" width="256" height="256" alt="蓝盘落点 256px 深底"><span class="label">深色界面</span></div></section>
<h2>尺寸阶梯<small>64 / 48 / 32 / 24 / 16 实际像素；逐帧精确像素以 ICO 与 PNG 规格页为准</small></h2><section class="ladder">
<div class="row light"><span class="tag">浅色界面 LIGHT</span><span class="unit"><img src="icon-master.png" width="64" height="64" alt="64">64</span><span class="unit"><img src="../../browser-extension/icon48.png" width="48" height="48" alt="48">48</span><span class="unit"><img src="../../browser-extension/icon32.png" width="32" height="32" alt="32">32</span><span class="unit"><img src="icon-master.png" width="24" height="24" alt="24">24</span><span class="unit"><img src="../../browser-extension/icon16.png" width="16" height="16" alt="16">16</span><span class="note">16px：加粗墨箭 · 加宽留缝 · 放大蓝盘</span></div>
<div class="row dark"><span class="tag">深色界面 DARK</span><span class="unit"><img src="icon-master.png" width="64" height="64" alt="64">64</span><span class="unit"><img src="../../browser-extension/icon48.png" width="48" height="48" alt="48">48</span><span class="unit"><img src="../../browser-extension/icon32.png" width="32" height="32" alt="32">32</span><span class="unit"><img src="icon-master.png" width="24" height="24" alt="24">24</span><span class="unit"><img src="../../browser-extension/icon16.png" width="16" height="16" alt="16">16</span><span class="note">16px：加粗墨箭 · 加宽留缝 · 保留三色结构</span></div></section>
<h2>文件与再生成<small>全部图标仅由仓库内脚本生成，无第三方素材</small></h2><table><thead><tr><th>文件</th><th>说明</th></tr></thead><tbody>
<tr><td><code>docs/branding/generate_icon.py</code></td><td>蓝盘落点几何、分级小尺寸、ICO 写入与程序化验收</td></tr>
<tr><td><code>docs/branding/preview_icon.py</code></td><td>1440×1000 规格页与离线预览排版</td></tr>
<tr><td><code>docs/branding/icon-master.png</code></td><td>1024×1024 RGBA 母版，透明圆角，与已批准候选 B1 逐像素一致</td></tr>
<tr><td><code>src/DMaster.App/Assets/DMaster.ico</code></td><td>16/20/24/32/40/48/64/96/128/256 共 10 帧；小帧 32bpp DIB，256 为 PNG</td></tr>
<tr><td><code>src/DMaster.App/Assets/DMaster-about.png</code></td><td>512×512 RGBA，关于页展示图标</td></tr>
<tr><td><code>browser-extension/icon*.png</code></td><td>16 / 32 / 48 / 128 RGBA，与 ICO 对应小尺寸同帧</td></tr>
</tbody></table>
<footer><span>DMaster · 蓝盘落点 / Blue Landing · Swiss Poster Editorial</span><span>MASTER 1024 · ICO 16–256 / 10 FRAMES · 0 渐变 / 0 阴影</span></footer>
</main></body></html>
"""
    (brand / "icon-preview.html").write_text(html, encoding="utf-8")
