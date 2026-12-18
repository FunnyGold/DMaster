"""DMaster 图标规范预览排版（由 generate_icon.py 调用；本模块只负责文档与预览，不参与图标几何）。

生成：
    docs/branding/icon-preview.png   1440×1000 品牌规格页（亮/暗底、实际像素阶梯、最近邻放大）
    docs/branding/icon-preview.html  同内容的离线 HTML 预览（只用相对路径引用同目录 PNG）
"""
from __future__ import annotations

from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

# 与生成器一致的实色（文档排版允许预览背景用白色演示亮底）
INK = (19, 19, 18, 255)
PAPER = (242, 238, 228, 255)
WHITE = (251, 248, 241, 255)
IKB = (30, 62, 255, 255)
PURE_WHITE = (255, 255, 255, 255)
GRID = (234, 228, 214, 255)
MUTED = (88, 84, 76, 255)

W, H = 1440, 1000
M = 56
_FONT_DIR = Path(r"C:\Windows\Fonts")


def _pick(names: list[str]) -> str | None:
    for n in names:
        p = _FONT_DIR / n
        if p.exists():
            return str(p)
        if Path(n).exists():
            return n
    return None


def _latin(size: int, bold: bool = True) -> ImageFont.FreeTypeFont:
    p = _pick(["bahnschrift.ttf", "arialbd.ttf", "segoeuib.ttf", "DejaVuSans-Bold.ttf"])
    if p is None:
        raise FileNotFoundError("预览需要 Bahnschrift / Arial Bold 等无衬线字体")
    f = ImageFont.truetype(p, size)
    if bold and Path(p).name.lower() == "bahnschrift.ttf":
        try:
            f.set_variation_by_name("Bold")
        except Exception:
            pass
    return f


def _zh(size: int, bold: bool = False) -> ImageFont.FreeTypeFont:
    names = ["msyhbd.ttc", "msyh.ttc", "simhei.ttf", "simsun.ttc"] if bold else ["msyh.ttc", "simhei.ttf", "simsun.ttc"]
    p = _pick(names)
    if p is None:
        raise FileNotFoundError("预览需要微软雅黑（Microsoft YaHei）等中文字体")
    return ImageFont.truetype(p, size)


def _txt(d: ImageDraw.ImageDraw, x: float, y: float, s: str, f, fill=INK, anchor="lt", max_w: float | None = None) -> float:
    w = d.textlength(s, font=f)
    if max_w is not None and w > max_w:
        raise ValueError(f"文字超出排版宽度：{s!r} 宽 {w:.1f} > {max_w}")
    d.text((x, y), s, font=f, fill=fill, anchor=anchor)
    return w


def build_preview(root: Path, master: Image.Image, frames: dict, ext_frames: dict) -> None:
    brand = root / "docs" / "branding"
    im = Image.new("RGBA", (W, H), PAPER)
    d = ImageDraw.Draw(im)

    # 纸面网格：仅预览页背景，帮助呈现 Swiss Paper 的秩序感
    for x in range(48, W, 48):
        d.rectangle([x, 0, x + 1, H - 1], fill=GRID)
    for y in range(48, H, 48):
        d.rectangle([0, y, W - 1, y + 1], fill=GRID)

    # 常用字重
    f_brand = _latin(26, True)
    f_right = _zh(20, True)
    f_kicker = _latin(20, True)
    f_title = _latin(104, True)
    f_h2 = _zh(38, True)
    f_body = _zh(22, False)
    f_tag = _zh(18, True)
    f_sec = _latin(24, True)
    f_sec_zh = _zh(22, True)
    f_note = _zh(17, False)
    f_cap = _zh(16, True)
    f_label_dark = _zh(19, True)

    # ── 页眉 ────────────────────────────────────────────────────────────
    d.rectangle([M, 46, M + 34, 80], fill=IKB)
    _txt(d, M + 50, 50, "DMASTER  /  BRAND MARK 01", f_brand, INK, "lt", max_w=600)
    _txt(d, W - M, 55, "SWISS PAPER  ·  软件图标规范", f_right, INK, "rt", max_w=420)
    d.rectangle([M, 106, W - M, 114], fill=INK)

    # ── 主视觉：352px 母版样张 + 字标/概念 + 实际 256px 亮暗底 ────────────
    big = master.resize((352, 352), Image.Resampling.LANCZOS)
    im.alpha_composite(big, (M, 146))

    tx = 440
    _txt(d, tx, 148, "BRAND MARK  /  01", f_kicker, IKB, "lt")
    # D·DROP：把间隔号做成 IKB，作为标题里的蓝色重音
    cx = tx
    for piece, color in (("D", INK), ("·", IKB), ("DROP", INK)):
        d.text((cx, 174), piece, font=f_title, fill=color, anchor="lt")
        cx += d.textlength(piece, font=f_title)
    # 逐个着色后校验总宽，避免压到右侧实际尺寸面板
    title_w = cx - tx
    if title_w > 372:
        raise ValueError(f"标题过宽：{title_w:.1f}")
    tx = 442
    _txt(d, tx, 268, "墨体 D × 蓝降箭头", f_h2, INK, "lt", max_w=378)
    for i, line in enumerate([
        "暖纸方牌，粗墨直边，右半圆字碗。",
        "IKB 蓝作 D 的字腔，纸白下载箭头",
        "自字腔穿过字碗，沉入墨色。",
    ]):
        _txt(d, tx, 332 + i * 35, line, f_body, INK, "lt", max_w=378)
    d.rectangle([tx, 455, tx + 13, 468], fill=IKB)
    _txt(d, tx + 23, 449, "直角 · 实色 · 无渐变 · 无阴影", f_tag, INK, "lt", max_w=365)

    # 右侧：256px 实际尺寸，白底 / 墨黑底并排
    panels = [
        (840, PURE_WHITE, "256 px  ·  亮底  #FFFFFF", INK, 3),
        (1120, INK, "256 px  ·  暗底  #131312", WHITE, 0),
    ]
    for px, bg, caption, cap_fill, border in panels:
        d.rectangle([px, 146, px + 263, 469], fill=bg)
        if border:
            d.rectangle([px, 146, px + 263, 469], outline=INK, width=border)
        im.alpha_composite(frames[256], (px + 4, 150))
        _txt(d, px + 8, 434, caption, f_cap, cap_fill, "lt", max_w=248)

    # ── 色板 ────────────────────────────────────────────────────────────
    d.rectangle([M, 526, W - M, 529], fill=INK)
    _txt(d, M, 542, "PALETTE", f_sec, INK, "lt")
    _txt(d, M, 576, "四色，零渐变", _zh(17, False), INK, "lt")
    swatches = [
        (248, "暖纸 / PAPER", "#F2EEE4", PAPER, True),
        (526, "纸白 / SHEET", "#FBF8F1", WHITE, True),
        (804, "墨黑 / INK", "#131312", INK, True),
        (1082, "克莱因蓝 / IKB", "#1E3EFF", IKB, True),
    ]
    for x, name, hx, col, outline in swatches:
        d.rectangle([x, 548, x + 53, 601], fill=col)
        if outline:
            d.rectangle([x, 548, x + 53, 601], outline=INK, width=2)
        _txt(d, x + 68, 545, name, _zh(19, True), INK, "lt", max_w=210)
        _txt(d, x + 68, 576, hx, _latin(17, True), INK, "lt")
    d.rectangle([M, 632, W - M, 635], fill=INK)

    # ── 尺寸阶梯 + 像素核对 ──────────────────────────────────────────────
    w_sec = _txt(d, M, 654, "SIZE LADDER", f_sec, INK, "lt")
    _txt(d, M + w_sec + 14, 653, "/  尺寸阶梯", f_sec_zh, INK, "lt")
    _txt(d, 1016, 659, "实际像素 · 1:1 不缩放", _zh(17, False), INK, "rt", max_w=360)

    f_pix_title = _zh(19, True)
    _txt(d, W - M, 656, "PIXEL CHECK  /  像素核对", f_pix_title, INK, "rt", max_w=328)

    size_list = [64, 48, 32, 24, 16]
    x_start = {64: 258, 48: 372, 32: 470, 24: 552, 16: 626}
    rows = [
        (696, PURE_WHITE, INK, "亮底  LIGHT", "16px：1px 墨边 · ≈3px 竖笔 · ≈2px 白杆"),
        (794, INK, WHITE, "暗底  DARK", "16px：1px 墨边 · ≈3px 竖笔 · ≈2px 白杆"),
    ]
    for ry, bg, fg, label, note in rows:
        d.rectangle([M, ry, 1032, ry + 90], fill=bg)
        _txt(d, 76, ry + 33, label, f_label_dark, fg, "lt", max_w=155)
        d.rectangle([222, ry + 17, 223, ry + 73], fill=fg)
        for s in size_list:
            ic = frames[s]
            ix = x_start[s]
            iy = ry + 6 + (64 - s) // 2
            im.alpha_composite(ic, (ix, iy))
            _txt(d, ix + s / 2, ry + 73, f"{s} px", _latin(14, True), fg, "mt")
        _txt(d, 1012, ry + 36, note, _zh(16, False), fg, "rt", max_w=360)

    # 最近邻放大面板
    d.rectangle([1056, 696, W - M, 884], fill=WHITE)
    d.rectangle([1056, 696, W - M, 884], outline=INK, width=3)
    mags = [(16, 6, 1078), (24, 3, 1200), (32, 2, 1294)]
    base_y = 804
    for s, factor, x in mags:
        z = frames[s].resize((s * factor, s * factor), Image.Resampling.NEAREST)
        im.alpha_composite(z, (x, base_y - s * factor))
        _txt(d, x + s * factor / 2, 819, f"{s} px ×{factor}", _latin(14, True), INK, "mt")
    _txt(d, 1076, 850, "最近邻放大 · 观察笔画与边缘", _zh(16, False), INK, "lt", max_w=288)

    # ── 页脚 ────────────────────────────────────────────────────────────
    d.rectangle([M, 912, W - M, 916], fill=INK)
    _txt(d, M, 932, "DMaster · Swiss Paper 品牌图标系统   /   原创程序化几何 · Python + Pillow · 不含第三方素材",
         _zh(17, False), INK, "lt", max_w=800)
    _txt(d, W - M, 934, "MASTER 1024  ·  ICO 10 帧  ·  0 渐变  /  0 阴影", _zh(16, True), INK, "rt", max_w=560)

    im.save(brand / "icon-preview.png", format="PNG", optimize=True)

    # ── 离线 HTML 预览（与 PNG 规格页互补）──────────────────────────────
    html = """<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>DMaster · D·DROP 图标预览</title>
<style>
  :root { --paper:#F2EEE4; --sheet:#FBF8F1; --ink:#131312; --ikb:#1E3EFF; }
  * { box-sizing:border-box; }
  body { margin:0; background:var(--paper); color:var(--ink);
         font-family:"Microsoft YaHei","PingFang SC",sans-serif; line-height:1.55; }
  main { max-width:1120px; margin:0 auto; padding:40px 24px 72px; }
  header { display:flex; align-items:center; gap:14px; border-bottom:8px solid var(--ink); padding-bottom:18px; }
  .mark { width:32px; height:32px; background:var(--ikb); flex:none; }
  .brand { font-family:Bahnschrift,"Arial Narrow",sans-serif; font-weight:700; letter-spacing:.04em; }
  header .brand { font-size:22px; }
  header span:last-child { margin-left:auto; font-weight:700; font-size:15px; }
  .hero { display:grid; grid-template-columns:minmax(0,1.2fr) minmax(0,1fr); gap:36px; align-items:center; margin:34px 0 38px; }
  .hero h1 { font-family:Bahnschrift,"Arial Narrow",sans-serif; font-size:clamp(54px,9vw,104px); line-height:.95; margin:0 0 18px; letter-spacing:.01em; }
  .hero h1 i { color:var(--ikb); font-style:normal; }
  .hero p { font-size:17px; max-width:34em; margin:0 0 16px; }
  .art { width:100%; height:auto; display:block; image-rendering:auto; }
  .kicker { font-family:Bahnschrift,sans-serif; font-weight:700; color:var(--ikb); font-size:16px; letter-spacing:.06em; margin:0 0 12px; }
  .chips { display:flex; flex-wrap:wrap; gap:8px; margin-top:22px; }
  .chip { font-family:Bahnschrift,"Microsoft YaHei",sans-serif; font-size:13px; font-weight:700; border:2px solid var(--ink); padding:5px 10px; }
  h2 { font-family:Bahnschrift,"Microsoft YaHei",sans-serif; font-size:20px; letter-spacing:.04em; border-top:3px solid var(--ink); padding-top:14px; margin:34px 0 16px; }
  h2 small { font-weight:400; color:#5b574e; margin-left:10px; font-family:inherit; }
  .surfaces { display:grid; grid-template-columns:1fr 1fr; gap:16px; }
  .surface { padding:18px; display:flex; flex-direction:column; align-items:center; gap:14px; }
  .surface.light { background:#fff; border:3px solid var(--ink); }
  .surface.dark { background:var(--ink); color:var(--sheet); }
  .surface img { width:256px; height:256px; display:block; }
  .surface .label { font-size:14px; font-weight:700; }
  .ladder { display:grid; gap:10px; }
  .row { display:flex; align-items:flex-end; flex-wrap:wrap; gap:26px; padding:16px 22px; }
  .row.light { background:#fff; } .row.dark { background:var(--ink); color:var(--sheet); }
  .row .tag { font-weight:700; font-size:15px; min-width:84px; }
  .unit { display:flex; flex-direction:column; align-items:center; gap:5px; font-family:Bahnschrift,sans-serif; font-size:12px; font-weight:700; }
  .unit img { display:block; }
  .pixel { display:flex; flex-wrap:wrap; align-items:flex-end; gap:26px; padding:22px; background:var(--sheet); border:3px solid var(--ink); }
  .pixel figure { margin:0; text-align:center; font-family:Bahnschrift,sans-serif; font-size:13px; font-weight:700; }
  .pixel figcaption { margin-top:7px; }
  .pixel img { display:block; image-rendering:pixelated; }
  table { width:100%; border-collapse:collapse; background:var(--sheet); margin-top:8px; font-size:14px; }
  th, td { text-align:left; padding:9px 12px; border-bottom:1px solid #d8d1c2; }
  th { font-family:Bahnschrift,"Microsoft YaHei",sans-serif; font-size:13px; letter-spacing:.04em; background:var(--paper); }
  code { font-family:Consolas,"Cascadia Mono",monospace; font-size:.94em; }
  footer { border-top:3px solid var(--ink); margin-top:38px; padding-top:14px; font-size:13px; display:flex; gap:18px; flex-wrap:wrap; justify-content:space-between; }
  a { color:var(--ikb); }
  @media (max-width:760px) { .hero { grid-template-columns:1fr; } .surfaces { grid-template-columns:1fr; } header span:last-child { display:none; } }
</style>
</head>
<body>
<main>
  <header><span class="mark"></span><span class="brand">DMASTER&nbsp;&nbsp;/&nbsp;&nbsp;BRAND MARK 01</span><span>SWISS PAPER · 软件图标规范</span></header>
  <section class="hero">
    <div>
      <p class="kicker">BRAND MARK / 01</p>
      <h1>D<i>·</i>DROP</h1>
      <p><strong>墨体 D × 蓝降箭头。</strong>暖纸方牌上，粗墨直边围出右半圆字碗；IKB 克莱因蓝作 D 的字腔，一枚纸白下载箭头自字腔穿出、沉向墨色。直角、实色、无渐变、无阴影。</p>
      <div class="chips"><span class="chip">#F2EEE4 暖纸</span><span class="chip">#FBF8F1 纸白</span><span class="chip">#131312 墨黑</span><span class="chip">#1E3EFF IKB</span></div>
      <p style="margin-top:18px;font-size:14px;color:#5b574e">完整规范页见 <a href="icon-preview.png">icon-preview.png</a> · 1024px 母版见 <a href="icon-master.png">icon-master.png</a></p>
    </div>
    <img class="art" src="icon-master.png" width="1024" height="1024" alt="DMaster D·DROP 图标 1024px 母版：暖纸方牌、墨黑 D、IKB 字腔与纸白下载箭头">
  </section>

  <h2>实际尺寸 · 256px<small>亮底 / 暗底任务栏对照（同一张 256px 帧，不缩放）</small></h2>
  <section class="surfaces">
    <div class="surface light"><img src="../../src/DMaster.App/Assets/DMaster-about.png" width="256" height="256" alt="亮底 256px"><span class="label">亮底 #FFFFFF</span></div>
    <div class="surface dark"><img src="../../src/DMaster.App/Assets/DMaster-about.png" width="256" height="256" alt="暗底 256px"><span class="label">暗底 #131312</span></div>
  </section>

  <h2>尺寸阶梯<small>64 / 48 / 32 / 24 / 16，实际像素</small></h2>
  <section class="ladder">
    <div class="row light">
      <span class="tag">亮底 LIGHT</span>
      <span class="unit"><img src="icon-master.png" width="64" height="64" alt="64">64</span>
      <span class="unit"><img src="../../browser-extension/icon48.png" width="48" height="48" alt="48">48</span>
      <span class="unit"><img src="../../browser-extension/icon32.png" width="32" height="32" alt="32">32</span>
      <span class="unit"><img src="icon-master.png" width="24" height="24" alt="24">24</span>
      <span class="unit"><img src="../../browser-extension/icon16.png" width="16" height="16" alt="16">16</span>
    </div>
    <div class="row dark">
      <span class="tag">暗底 DARK</span>
      <span class="unit"><img src="icon-master.png" width="64" height="64" alt="64">64</span>
      <span class="unit"><img src="../../browser-extension/icon48.png" width="48" height="48" alt="48">48</span>
      <span class="unit"><img src="../../browser-extension/icon32.png" width="32" height="32" alt="32">32</span>
      <span class="unit"><img src="icon-master.png" width="24" height="24" alt="24">24</span>
      <span class="unit"><img src="../../browser-extension/icon16.png" width="16" height="16" alt="16">16</span>
    </div>
  </section>

  <h2>像素核对<small>最近邻放大，无平滑处理（浏览器对非整数倍缩放可能平滑显示）</small></h2>
  <section class="pixel">
    <figure><img src="../../browser-extension/icon16.png" width="96" height="96" alt="16px ×6"><figcaption>16px ×6</figcaption></figure>
    <figure><img src="icon-master.png" width="72" height="72" alt="24px ×3"><figcaption>24px ×3</figcaption></figure>
    <figure><img src="../../browser-extension/icon32.png" width="64" height="64" alt="32px ×2"><figcaption>32px ×2</figcaption></figure>
  </section>

  <h2>文件与再生成<small>全部图标仅由仓库内脚本生成，无第三方素材</small></h2>
  <table>
    <thead><tr><th>文件</th><th>说明</th></tr></thead>
    <tbody>
      <tr><td><code>docs/branding/generate_icon.py</code></td><td>原创几何绘制 + ICO 写入 + 程序化验收；<code>preview_icon.py</code> 负责预览排版</td></tr>
      <tr><td><code>docs/branding/icon-master.png</code></td><td>1024×1024 抗锯齿母版（含极细纸面网格）</td></tr>
      <tr><td><code>src/DMaster.App/Assets/DMaster.ico</code></td><td>16/20/24/32/40/48/64/96/128/256 共 10 帧；小帧 32bpp BMP，256 为 PNG</td></tr>
      <tr><td><code>src/DMaster.App/Assets/DMaster-about.png</code></td><td>512×512 RGBA，关于页 96×96 展示用</td></tr>
      <tr><td><code>browser-extension/icon*.png</code></td><td>16 / 32 / 48 / 128 RGBA，同一几何缩放到对应尺寸</td></tr>
    </tbody>
  </table>
  <footer><span>DMaster · Swiss Paper 品牌图标系统 / 原创程序化几何 · Python + Pillow</span><span>MASTER 1024 · ICO 10 帧 · 0 渐变 / 0 阴影</span></footer>
</main>
</body>
</html>
"""
    (brand / "icon-preview.html").write_text(html, encoding="utf-8")
