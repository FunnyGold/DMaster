# -*- coding: utf-8 -*-
"""方向 B「瑞士纸张」：1440×900 主窗口探索稿。运行后生成 swiss-paper.svg。"""
from pathlib import Path
from svg_kit import T, R, L, P, C, write_svg, DISPLAY, MONO

OUT = Path(__file__).resolve().parents[1] / "swiss-paper.svg"
W, H = 1440, 900
PAPER = "#F2EEE4"
SUR = "#FBF8F1"
INK = "#151515"
MUTED = "#6D665D"
HAIR = "#D6CEC0"
ACC = "#1E3EFF"
DONE = "#0C7C5B"
PAUSE = "#9E5808"
FAIL = "#C6372C"
b = []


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


# ---------- 纸面与左侧墨块 ----------
b += [R(0, 0, W, H, PAPER), R(220, 0, 1220, H, PAPER)]
b.append('<rect x="1040" y="0" width="400" height="126" fill="url(#dots)"/>')
b += [R(0, 0, 220, 900, "#131312")]
# 品牌
b += [R(24, 24, 36, 36, ACC), P("M42 32v15m-6-5l6 6 6-6", "#FFFFFF", 2.8),
      T(72, 45, "DMaster", 22, "#FAF6EC", 700, spacing="-0.3"),
      T(73, 62, "DOWNLOAD DESK / 01", 9, "#969085", 500, font=MONO, spacing=1.2),
      L(24, 98, 196, 98, "#38352F")]

b.append(T(24, 126, "队列 / QUEUE", 10, "#969085", 500, font=MONO, spacing=1.1))
nav = [("全部任务", "12", True), ("下载中", "4", False), ("已完成", "7", False), ("失败", "1", False)]
for i, (label, cnt, active) in enumerate(nav):
    top = 142 + i * 46
    if active:
        b.append(R(16, top, 188, 42, ACC))
    idx_col = "#CDD5FF" if active else "#716D64"
    label_col = "#FFFFFF" if active else "#D2CCBF"
    cnt_col = "#FFFFFF" if active else ("#FF8A7B" if label == "失败" else "#898378")
    b += [T(27, top + 26, f"{i+1:02d}", 9.5, idx_col, 500, font=MONO),
          T(56, top + 27, label, 13.5, label_col, 700 if active else 400),
          T(190, top + 27, cnt, 12, cnt_col, 600, anchor="end", font=MONO)]

b.append(T(24, 366, "来源 / SOURCE", 10, "#969085", 500, font=MONO, spacing=1.1))
sources = [("HTTP", "6", "#F2EEE4"), ("BitTorrent", "4", "#F2EEE4"), ("HLS / DASH", "2", "#F2EEE4"), ("ED2K", "0", "#77736B")]
for i, (label, cnt, col) in enumerate(sources):
    top = 382 + i * 35
    b += [T(27, top + 22, "—", 10, "#67635B", font=MONO),
          T(56, top + 22, label, 12.5, col, 400),
          T(190, top + 22, cnt, 11.5, "#77736B" if cnt != "0" else "#55524B", anchor="end", font=MONO)]

# 带宽主视觉
b += [L(24, 570, 196, 570, "#38352F"),
      T(24, 598, "实时带宽 / LIVE", 9.5, "#969085", 500, font=MONO, spacing=0.9),
      T(21, 682, "12.8", 68, "#FAF6EC", 700, font=DISPLAY, spacing="-1.5"),
      T(160, 679, "MB/s", 11, "#B7B1A4", 500, font=MONO),
      R(24, 703, 172, 3, ACC),
      T(24, 728, "↓ 下载", 10.5, "#9E988C"),
      T(196, 728, "↑ 0.8 MB/s", 10.5, "#B1AA9D", anchor="end", font=MONO)]
# 磁盘与设置
b += [L(24, 760, 196, 760, "#38352F"),
      T(24, 786, "D: 下载目录", 10.5, "#969085"),
      T(196, 786, "剩余 412 GB", 11, "#C6C0B4", anchor="end"),
      R(24, 797, 172, 4, "#34322D"), R(24, 797, 126, 4, ACC),
      T(24, 861, "设置", 12.5, "#C6C0B4", 500),
      T(196, 861, "Ctrl+,", 10, "#807B72", anchor="end", font=MONO)]

# ---------- 主区报头 ----------
b += [T(264, 30, "TRANSFER DESK   /   QUEUE 01   /   2026.12", 9.5, "#6B655B", 600, font=MONO, spacing=1.4),
      P("M1354 27h12", "#686056", 1.4), '<rect x="1388" y="22" width="10" height="10" rx="0" fill="none" stroke="#686056" stroke-width="1.4"/>',
      P("M1416 22l10 10m0-10l-10 10", "#686056", 1.4),
      T(264, 92, "下载队列", 46, INK, 700, spacing="-0.8"),
      L(534, 55, 534, 101, INK, 1.5),
      T(554, 72, "QUEUE STATUS", 9.5, "#777064", 600, font=MONO, spacing=1.4),
      T(554, 96, "4 个进行中  /  12 个任务", 17, INK, 600),
      T(976, 82, "媒体嗅探", 12.5, "#37342F", 600, anchor="end"),
      R(924, 89, 52, 2, ACC),
      L(264, 126, 1400, 126, INK, 2)]

# 搜索框
b += [R(1036, 48, 322, 42, SUR, 0, INK, 1.5),
      T(1054, 74, "搜索文件名 / 链接 / 错误", 12.5, "#787267"),
      R(1358, 48, 42, 42, ACC), C(1372, 64, 5.3, "none", "#FFFFFF", 1.7), P("M1375.9 67.9l5 5", "#FFFFFF", 1.7)]

# 工具条
b += [R(264, 144, 150, 42, ACC), T(281, 171, "＋  新建任务", 13.5, "#FFFFFF", 700),
      R(424, 144, 110, 42, PAPER, 0, INK, 1.5), T(479, 171, "BT 下载", 13, INK, 500, anchor="middle")]


def action(x, label, paths, color="#2D2B27"):
    parts = [P(d, color, 1.55) for d in paths]
    parts.append(T(x + 19, 170, label, 12.5, "#34312C", 500))
    return parts


b += action(564, "开始", ["M566 158l11 6-11 7z"])
b += action(640, "暂停", ["M642 158v13", "M648 158v13"])
b += action(715, "删除", ["M718 162h12", "M721 162v-4h6v4", "M720 163l1 10h8l1-10"])
b += action(802, "打开文件夹", ["M804 163h6l2 3h9v10h-17z"])
b += [R(1244, 147, 74, 36, PAPER, 0, INK, 1.3), T(1281, 170, "全部开始", 11.3, INK, 500, anchor="middle"),
      R(1326, 147, 74, 36, PAPER, 0, INK, 1.3), T(1363, 170, "全部暂停", 11.3, INK, 500, anchor="middle")]

# ---------- 任务表面板 ----------
PX, PY, PW, PH = 264, 204, 1136, 608
b += [R(PX, PY, PW, PH, SUR), R(PX, PY, PW, 38, INK)]
for x, label in [(340, "任务 / 来源"), (780, "进度"), (970, "速度"), (1090, "剩余"), (1190, "状态")]:
    b.append(T(x, 227, label, 10.3, "#EEE8DB", 600, spacing=0.4))
b += [T(1374, 227, "↕", 12, "#D8D0C1", anchor="end"), R(264, 320, 1136, 78, "#E8EBFF"), R(264, 320, 4, 78, ACC)]

rows = [
    dict(top=242, kind="http", name="ubuntu-24.04.2-desktop-amd64.iso", sub="HTTP  ·  releases.ubuntu.com  ·  16 线程",
         pct=78, color=ACC, pct_txt="78%", speed="11.2 MB/s", eta="02:05", state="下载中", state_col=ACC, sub_col="#655F56"),
    dict(top=320, kind="bt", name="The.Last.Harvest.2160p.HDR.mkv", sub="BitTorrent  ·  健康 41↑ / 86↓  ·  仅加密连接",
         pct=42, color=ACC, pct_txt="42%", speed="1.4 MB/s", eta="28:14", state="下载中", state_col=ACC, sub_col="#465290"),
    dict(top=398, kind="http", name="Whispers.in.the.Woods.2024.1080p.mkv", sub="HTTP  ·  mirror.archive.org  ·  8 线程",
         pct=63, color=PAUSE, pct_txt="63%", speed="—", eta="—", state="已暂停", state_col=PAUSE, sub_col="#655F56"),
    dict(top=476, kind="http", name="Archive_2026_Q4_project.zip", sub="HTTP  ·  1.24 GB  ·  用时 03:12",
         pct=100, color=DONE, pct_txt="100%", speed="—", eta="—", state="已完成", state_col=DONE, sub_col="#655F56"),
    dict(top=554, kind="hls", name="Ocean_Documentary_S01E04_1080p.mp4", sub="HLS  ·  403 Forbidden  ·  重试已用尽",
         pct=36, color=FAIL, pct_txt="36%", speed="0 B/s", eta="—", state="下载失败", state_col=FAIL, sub_col="#A33E34"),
]
for r in rows:
    top = r["top"]
    selected = r["state"] == "下载中" and r["kind"] == "bt"
    if selected:
        bf, bs, gc = ACC, ACC, "#FFFFFF"
    else:
        bf, bs = "#F5F0E6", "#C9C0B2"
        gc = {"下载中": "#2E4CFF", "已暂停": PAUSE, "已完成": DONE, "下载失败": FAIL}[r["state"]]
    if r["kind"] == "http":
        glyph = http_icon(308, top + 39, gc)
    elif r["kind"] == "bt":
        glyph = bt_icon(308, top + 39, gc)
    else:
        glyph = hls_icon(308, top + 39, gc)
    b += [R(290, top + 21, 36, 36, bf, 0, bs, 1.3)] + glyph
    b += [T(340, top + 31, r["name"], 14.5, INK, 700),
          T(340, top + 51, r["sub"], 10.8, r["sub_col"]),
          R(780, top + 32, 140, 6, "#DCD4C6"), R(780, top + 32, round(140 * r["pct"] / 100, 1), 6, r["color"]),
          T(932, top + 38, r["pct_txt"], 11.5, INK, 500, font=MONO),
          T(970, top + 38, r["speed"], 12.5, INK if r["state"] == "下载中" else "#625D54", 500, font=MONO),
          T(1090, top + 38, r["eta"], 12, "#5E594F", font=MONO),
          C(1190, top + 34, 3.2, r["state_col"]),
          T(1202, top + 38, r["state"], 12, r["state_col"], 700)]
    if top < 554:
        b.append(L(290, top + 78, 1374, top + 78, "#D9D1C3"))

# 对等连接：淡蓝纸块
DY = 632
b += [R(265, DY, 1134, 180, "#E9ECF8"), L(264, DY, 1400, DY, INK, 1.4),
      T(292, 661, "对等连接", 13.5, INK, 700),
      R(376, 648, 42, 19, ACC), T(397, 661, "LIVE", 9, "#FFFFFF", 600, anchor="middle", font=MONO),
      T(432, 661, "84 个节点  ·  12 已连接", 11, "#4D5470"),
      T(1392, 661, "↑ 0.8 MB/s", 11.3, "#565B74", 500, anchor="end", font=MONO),
      T(1284, 661, "↓ 1.4 MB/s", 11.3, ACC, 600, anchor="end", font=MONO),
      L(292, 675, 1372, 675, "#C2C8E3")]
cols = [(292, "地址"), (408, "端口"), (472, "客户端"), (640, "方向"), (708, "加密"), (792, "标志"), (870, "进度"), (956, "下载"), (1070, "上传")]
for x, label in cols:
    b.append(T(x, 697, label, 10.3, "#5B617C", 600))
peers = [
    ("192.0.2.41", "51413", "qBittorrent 5.0.3", "入站", "RC4Full", "—", "42.0%", "412 KB/s", "36 KB/s"),
    ("198.51.100.24", "6881", "Transmission 4.0.6", "出站", "RC4Full", "感兴趣", "87.4%", "96 KB/s", "12 KB/s"),
    ("203.0.113.77", "52361", "libtorrent 2.0", "入站", "RC4Full", "种子", "100.0%", "0 B/s", "128 KB/s"),
]
for i, p in enumerate(peers):
    y = 723 + i * 25
    for j, (x, _) in enumerate(cols):
        col = "#22263E" if j == 0 else "#343A52"
        fnt = MONO if j in (0, 1, 6, 7, 8) else None
        b.append(T(x, y, p[j], 10.8, col, 400, font=fnt))
b += [T(292, 799, "每秒刷新一次  ·  来源 tracker / DHT / PeX / 本地发现", 10.3, "#606782"),
      T(1372, 799, "收起", 10.8, ACC, 600, anchor="end")]
b.append(f'<rect x="{PX}" y="{PY}" width="{PW}" height="{PH}" fill="none" stroke="{INK}" stroke-width="1.5"/>')

# 底部状态条
b += [L(264, 834, 1400, 834, INK, 1.5),
      T(264, 858, "自动保存已开启  ·  最近检查 09:41  ·  8 个等待", 11, "#625C53"),
      T(1400, 858, "D: 下载目录  ·  剩余 412 GB", 11, "#625C53", anchor="end"),
      T(1036, 858, "总速度 12.8 MB/s", 11, ACC, 700, anchor="end")]

defs = '''
<pattern id="dots" width="20" height="20" patternUnits="userSpaceOnUse">
  <circle cx="2" cy="2" r="1" fill="#151515" opacity="0.12"/>
</pattern>
'''
n = write_svg(OUT, W, H, b, defs)
print(f"wrote {OUT} ({n} chars, {len(b)} elements)")
