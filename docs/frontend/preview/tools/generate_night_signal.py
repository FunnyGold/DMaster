# -*- coding: utf-8 -*-
"""方向 A「夜间信号台」：1440×900 主窗口探索稿。运行后生成 night-signal.svg。"""
from pathlib import Path
from svg_kit import T, R, L, P, C, write_svg, DISPLAY, MONO

OUT = Path(__file__).resolve().parents[1] / "night-signal.svg"
W, H = 1440, 900
ACC = "#C8F357"
INK = "#0A111B"
MAIN = "#E9F0FA"
SUB = "#8599B2"
MUTED = "#5D748F"
b = []

C_HTTP = "#86AEDC"

def http_icon(cx, cy, color):
    return [C(cx, cy, 7.5, "none", color, 1.5),
            '<ellipse cx="%s" cy="%s" rx="3.4" ry="7.5" fill="none" stroke="%s" stroke-width="1.3"/>' % (cx, cy, color),
            L(cx - 7, cy, cx + 7, cy, color, 1.3)]

def bt_icon(cx, cy, color):
    return [P(f"M{cx-7} {cy-6}v5a7 7 0 0 0 14 0v-5", color, 1.8),
            L(cx - 7, cy - 1, cx - 2, cy - 1, color, 1.8),
            L(cx + 2, cy - 1, cx + 7, cy - 1, color, 1.8)]

def hls_icon(cx, cy, color):
    return [f'<path d="M{cx-4} {cy-6}l10 6-10 6z" fill="{color}"/>']

# ---------- 背景与侧栏 ----------
b += [R(0, 0, W, H, "#080E16"), R(236, 0, 1204, 900, "#0A111C"),
      R(236, 0, 1204, 250, "url(#topGlow)"), R(0, 0, 236, 900, "#090F18"), R(235, 0, 1, 900, "#1B2C41")]
# 品牌
b += [R(26, 24, 36, 36, ACC, 10),
      P("M44 32v15m-6-5l6 6 6-6", INK, 2.8),
      T(74, 46, "DMaster", 22, "#F2F6FD", 700, spacing="-0.3"),
      T(75, 63, "TRANSFER CONSOLE", 9.5, "#687F9B", 500, font=MONO, spacing=1.6)]

# 队列导航
b.append(T(28, 118, "队列  /  QUEUE", 10.5, "#617993", 600, spacing=1.1))
nav = [("全部任务", "12", True, "grid"), ("下载中", "4", False, "down"), ("已完成", "7", False, "check"), ("失败", "1", False, "bang")]
for i, (label, cnt, active, glyph) in enumerate(nav):
    top = 132 + i * 46
    y = top + 27
    if active:
        b += [R(16, top, 204, 42, "#15261F", 10), R(16, top + 11, 3, 20, ACC, 1.5)]
    col = "#F0F5FC" if active else "#9BADCA"
    gc = ACC if active else ("#FF6B6B" if glyph == "bang" else "#7891AF")
    if glyph == "grid":
        for dx in (0, 7):
            for dy in (0, 7):
                b.append(R(34 + dx, top + 14 + dy, 5, 5, gc, 1))
    elif glyph == "down":
        b += [P(f"M41 {top+12}v15m-4-4l4 4 4-4", gc, 1.6), L(35, top + 31, 47, top + 31, gc, 1.6)]
    elif glyph == "check":
        b.append(P(f"M34 {top+22}l5 5 9-11", gc, 1.8))
    else:
        b.append(T(41, top + 26, "!", 17, gc, 700, anchor="middle", font=DISPLAY))
    b += [T(58, y, label, 13.5, col, 600 if active else 400),
          T(204, y, cnt, 12 if not active else 12.5, gc if active else "#7188A4", 600, anchor="end", font=MONO)]

# 来源筛选
b.append(T(28, 350, "来源  /  SOURCE", 10.5, "#617993", 600, spacing=1.1))
sources = [("HTTP", "6", C_HTTP), ("BitTorrent", "4", "#8FA6C4"), ("HLS / DASH", "2", "#B3A4D9"), ("ED2K", "0", "#657B95")]
for i, (label, cnt, col) in enumerate(sources):
    top = 364 + i * 36
    y = top + 23
    b += [C(42, top + 18, 3, col if cnt != "0" else "#3A4C62"),
          T(58, y, label, 12.5, "#9BADCA" if cnt != "0" else "#526983"),
          T(204, y, cnt, 11.5, "#6C829D" if cnt != "0" else "#445972", anchor="end", font=MONO)]

# 实时带宽面板
b += [R(16, 592, 204, 138, "#0F1926", 12, "#1D2F45")]
b += [T(30, 617, "实时带宽  /  LIVE", 9.5, "#738AA5", 500, font=MONO, spacing=0.8),
      C(198, 614, 3, ACC), T(30, 659, "12.8", 41, "#F1F6FD", 600, font=DISPLAY, spacing="-0.5"),
      T(124, 657, "MB/s", 11, "#8FA3BC", 500, font=MONO),
      P("M30 698 L42 692 L54 696 L66 686 L78 690 L90 699 L102 681 L114 687 L126 690 L138 675 L150 684 L162 696 L174 690 L186 682 L198 686 L206 680", ACC, 1.8),
      C(206, 680, 2.6, ACC)]
# 带宽折线下方淡填充
b.append('<path d="M30 698 L42 692 L54 696 L66 686 L78 690 L90 699 L102 681 L114 687 L126 690 L138 675 L150 684 L162 696 L174 690 L186 682 L198 686 L206 680 L206 710 L30 710 Z" fill="url(#sparkFill)"/>')

# 磁盘
b += [T(28, 768, "D: 下载目录", 11, "#7D92AD"),
      T(208, 768, "剩余 412 GB", 11, "#A6B9CF", anchor="end"),
      R(28, 781, 180, 4, "#1B2C41", 2), R(28, 781, 131, 4, "#5E84A8", 2)]
# 设置入口
b += [R(16, 836, 204, 40, "#0E1826", 9, "#1B2D44"),
      C(38, 856, 5, "none", "#93AAC4", 1.4), C(38, 856, 2, "#93AAC4"),
      T(58, 861, "设置", 12.5, "#B4C5D9", 500), T(204, 861, "Ctrl+,", 10, "#5F7691", anchor="end", font=MONO)]

# ---------- 主区头部 ----------
b += [T(272, 29, "WORKSPACE   /   TRANSFER QUEUE", 9.5, "#5A708C", 600, font=MONO, spacing=1.4)]
# 窗口按钮
b += [P("M1354 27h12", "#7288A2", 1.4), '<rect x="1388" y="22" width="10" height="10" rx="1.5" fill="none" stroke="#7288A2" stroke-width="1.4"/>',
      P("M1416 22l10 10m0-10l-10 10", "#7288A2", 1.4)]
b += [T(272, 87, "全部任务", 32, "#F3F7FD", 700, spacing="-0.5"),
      T(273, 110, "12 个任务  ·  4 个进行中  ·  队列按当前顺序执行", 12, "#7D93AE"),
      T(1016, 87, "媒体嗅探", 12, "#91A7C1", 500, anchor="end")]
# 搜索框
b += [R(1064, 60, 340, 42, "#0F1A29", 11, "#1F3148"),
      C(1086, 78, 5.6, "none", "#738BA7", 1.6), P("M1090.2 82.2l5 5", "#738BA7", 1.6),
      T(1105, 85, "搜索文件名、链接或错误…", 12.5, "#687E99"),
      R(1334, 68, 56, 25, "#17263A", 5), T(1362, 85, "Ctrl K", 10, "#7E95B1", anchor="middle", font=MONO)]

# 工具条
b += [R(272, 130, 138, 40, ACC, 10),
      P("M294 145v10m-4-3l4 4 4-4", "#0A121B", 2.2),
      T(312, 155, "新建任务", 13.5, "#0A121B", 700),
      R(420, 130, 112, 40, "#101C2C", 10, "#23374F"),
      T(476, 155, "＋  BT 任务", 13, "#DDE8F5", 500, anchor="middle"),
      L(548, 140, 548, 160, "#25374E")]
# 常用操作图标 + 标签
def ghost_action(x, label, icon_paths, color="#9FB5CE"):
    parts = []
    for d in icon_paths:
        parts.append(P(d, color, 1.55))
    parts.append(T(x + 19, 155, label, 12.5, "#B4C6DA"))
    return parts
b += ghost_action(564, "开始", ["M566 144l11 6-11 7z"])
b += ghost_action(640, "暂停", ["M642 144v13", "M648 144v13"])
b += ghost_action(715, "删除", ["M718 148h12", "M721 148v-4h6v4", "M720 149l1 10h8l1-10"])
b += ghost_action(802, "打开文件夹", ["M804 149h6l2 3h9v10h-17z"], "#8DA8C6")
# 右侧批量按钮
b += [R(1244, 132, 78, 36, "#0F1A29", 8, "#1D2E44"), T(1283, 155, "全部开始", 11.5, "#90A7C2", 500, anchor="middle"),
      R(1330, 132, 74, 36, "#0F1A29", 8, "#1D2E44"), T(1367, 155, "全部暂停", 11.5, "#90A7C2", 500, anchor="middle")]

# ---------- 任务表面板 ----------
b.append('<g clip-path="url(#panelClip)">')
b += [R(272, 194, 1132, 632, "#0D1623"), R(272, 194, 1132, 42, "#0C1522"),
      R(272, 314, 1132, 78, "#11241E"), R(272, 314, 3, 78, ACC)]
# 表头
for x, label in [(300, "任务 / 来源"), (780, "进度"), (970, "速度"), (1090, "剩余"), (1190, "状态")]:
    b.append(T(x, 220, label, 10.5, "#637C98", 600, spacing=0.5))
b += [T(1378, 220, "↕", 12, "#5D7692", anchor="end"), L(272, 236, 1404, 236, "#182A3F")]

rows = [
    dict(y=236, kind="http", name="ubuntu-24.04.2-desktop-amd64.iso", sub="HTTP  ·  releases.ubuntu.com  ·  16 线程",
         pct=78, color=ACC, pct_txt="78%", speed="11.2 MB/s", eta="02:05", state="下载中", state_col=ACC, sub_col="#7188A3"),
    dict(y=314, kind="bt", name="The.Last.Harvest.2160p.HDR.mkv", sub="BitTorrent  ·  健康 41↑ / 86↓  ·  仅加密连接",
         pct=42, color=ACC, pct_txt="42%", speed="1.4 MB/s", eta="28:14", state="下载中", state_col=ACC, sub_col="#7F9A98"),
    dict(y=392, kind="http", name="Whispers.in.the.Woods.2024.1080p.mkv", sub="HTTP  ·  mirror.archive.org  ·  8 线程",
         pct=63, color="#FFB454", pct_txt="63%", speed="—", eta="—", state="已暂停", state_col="#FFB454", sub_col="#7188A3"),
    dict(y=470, kind="http", name="Archive_2026_Q4_project.zip", sub="HTTP  ·  1.24 GB  ·  用时 03:12",
         pct=100, color="#4FD1B5", pct_txt="100%", speed="—", eta="—", state="已完成", state_col="#4FD1B5", sub_col="#7188A3"),
    dict(y=548, kind="hls", name="Ocean_Documentary_S01E04_1080p.mp4", sub="HLS  ·  403 Forbidden  ·  重试已用尽",
         pct=36, color="#FF6B6B", pct_txt="36%", speed="0 B/s", eta="—", state="下载失败", state_col="#FF6B6B", sub_col="#B47C87"),
]
for r in rows:
    top = r["y"]; c = top + 39
    selected = r["state"] == "下载中" and r["kind"] == "bt"
    badge_fill = "#162D27" if selected else "#132137"
    badge_stroke = "#2D5542" if selected else "#20354D"
    if r["kind"] == "http":
        glyph = http_icon(316, top + 39, "#6EA9EF" if r["state"] == "已完成" else "#88ADD9")
    elif r["kind"] == "bt":
        glyph = bt_icon(316, top + 39, ACC)
    else:
        glyph = hls_icon(316, top + 39, "#FF8B8B")
    b += [R(298, top + 21, 36, 36, badge_fill, 9, badge_stroke)] + glyph
    b += [T(348, top + 31, r["name"], 14.5, MAIN, 600),
          T(348, top + 51, r["sub"], 10.8, r["sub_col"]),
          R(780, top + 32, 140, 6, "#1B2C42", 3),
          R(780, top + 32, round(140 * r["pct"] / 100, 1), 6, r["color"], 3),
          T(932, top + 38, r["pct_txt"], 11.5, "#C4D3E4", 500, font=MONO),
          T(970, top + 38, r["speed"], 12.5, "#E6EEF8" if r["state"] == "下载中" else "#9BAFC7", 500, font=MONO),
          T(1090, top + 38, r["eta"], 12, "#93A9C2", font=MONO),
          C(1190, top + 34, 3.2, r["state_col"]),
          T(1202, top + 38, r["state"], 12, r["state_col"], 600)]
    if top < 548:
        b.append(L(298, top + 78, 1378, top + 78, "#16263A"))

# 对等连接抽屉
b += [R(273, 626, 1130, 199, "#09131F"), L(272, 626, 1404, 626, "#192C42"),
      T(298, 656, "对等连接", 13, "#EAF1FA", 600),
      T(374, 656, "84 个节点  ·  12 已连接", 11, "#7A91AC"),
      T(1195, 656, "↓ 1.4 MB/s", 11.5, ACC, 500, font=MONO),
      T(1318, 656, "↑ 0.8 MB/s", 11.5, "#8CA4C0", 500, font=MONO),
      L(298, 672, 1378, 672, "#182A3F")]
cols = [(300, "地址"), (416, "端口"), (480, "客户端"), (650, "方向"), (718, "加密"), (802, "标志"), (880, "进度"), (966, "下载"), (1088, "上传")]
for x, label in cols:
    b.append(T(x, 695, label, 10.3, "#5D7692", 600))
peers = [
    ("192.0.2.41", "51413", "qBittorrent 5.0.3", "入站", "RC4Full", "—", "42.0%", "412 KB/s", "36 KB/s"),
    ("198.51.100.24", "6881", "Transmission 4.0.6", "出站", "RC4Full", "感兴趣", "87.4%", "96 KB/s", "12 KB/s"),
    ("203.0.113.77", "52361", "libtorrent 2.0", "入站", "RC4Full", "种子", "100.0%", "0 B/s", "128 KB/s"),
]
for i, p in enumerate(peers):
    y = 720 + i * 26
    for j, (x, _) in enumerate(cols):
        col = "#D5E1EF" if j == 0 else ("#A4BBD3" if j >= 6 else "#B4C6DA")
        fnt = MONO if j in (0, 1, 6, 7, 8) else None
        b.append(T(x, y, p[j], 10.8, col, 400, font=fnt))
b += [L(298, 789, 1378, 789, "#16263A"),
      T(298, 808, "每秒刷新一次  ·  来源 tracker / DHT / PeX / 本地发现", 10.3, "#58718D"),
      T(1378, 808, "收起", 10.8, "#96AFCB", anchor="end")]
b.append('</g>')
# 面板描边在内容上方，保持边缘干净
b.append('<rect x="272" y="194" width="1132" height="632" rx="16" fill="none" stroke="#1C3047"/>')

# ---------- 底部状态栏 ----------
# 总速度用右对齐的单行文字，避免与标签位置错开
b += [T(272, 879, "自动保存已开启  ·  最近检查 09:41  ·  8 个等待", 11, "#6B829D"),
      T(1168, 879, "D: 下载目录  ·  剩余 412 GB", 11, "#6E86A1", anchor="end"),
      f'<text x="1404" y="879" text-anchor="end" font-size="11" fill="#7D95B1">总速度  '
      f'<tspan font-family="{MONO}" font-weight="600" fill="{ACC}">12.8 MB/s</tspan></text>']

defs = '''
<radialGradient id="topGlow" gradientUnits="userSpaceOnUse" cx="1270" cy="0" r="620">
  <stop offset="0" stop-color="#C8F357" stop-opacity="0.085"/>
  <stop offset="0.55" stop-color="#3C7A45" stop-opacity="0.03"/>
  <stop offset="1" stop-color="#0A111C" stop-opacity="0"/>
</radialGradient>
<linearGradient id="sparkFill" x1="0" y1="0" x2="0" y2="1">
  <stop offset="0" stop-color="#C8F357" stop-opacity="0.16"/>
  <stop offset="1" stop-color="#C8F357" stop-opacity="0"/>
</linearGradient>
<clipPath id="panelClip"><rect x="272" y="194" width="1132" height="632" rx="16"/></clipPath>
'''
n = write_svg(OUT, W, H, b, defs)
print(f"wrote {OUT} ({n} chars, {len(b)} elements)")
