# -*- coding: utf-8 -*-
"""DMaster 前端预览稿的极简 SVG 生成工具（仅用于设计探索稿）。"""
from html import escape

SANS = "'Segoe UI Variable Text','Microsoft YaHei UI','Microsoft YaHei',sans-serif"
DISPLAY = "'Bahnschrift','Segoe UI Variable Display','Microsoft YaHei UI',sans-serif"
MONO = "'Cascadia Mono','Consolas','Microsoft YaHei UI',monospace"


def T(x, y, s, size=14, fill="#E8EEF8", weight=400, anchor=None, font=None,
      spacing=None, opacity=None):
    """生成一段文字。x/y 为基线坐标。"""
    a = [f'x="{x}"', f'y="{y}"', f'font-size="{size}"', f'font-weight="{weight}"', f'fill="{fill}"']
    if anchor:
        a.append(f'text-anchor="{anchor}"')
    if font:
        a.append(f'font-family="{font}"')
    if spacing is not None:
        a.append(f'letter-spacing="{spacing}"')
    if opacity is not None:
        a.append(f'opacity="{opacity}"')
    return f'<text {" ".join(a)}>{escape(str(s))}</text>'


def R(x, y, w, h, fill, rx=0, stroke=None, sw=1, opacity=None):
    a = [f'x="{x}"', f'y="{y}"', f'width="{w}"', f'height="{h}"', f'fill="{fill}"']
    if rx:
        a.append(f'rx="{rx}"')
    if stroke:
        a += [f'stroke="{stroke}"', f'stroke-width="{sw}"']
    if opacity is not None:
        a.append(f'opacity="{opacity}"')
    return f'<rect {" ".join(a)}/>'


def L(x1, y1, x2, y2, stroke="#1A2B40", sw=1, opacity=None):
    op = f' opacity="{opacity}"' if opacity is not None else ''
    return f'<line x1="{x1}" y1="{y1}" x2="{x2}" y2="{y2}" stroke="{stroke}" stroke-width="{sw}"{op}/>'


def P(d, stroke, sw=1.5, fill="none", cap="round", join="round", opacity=None):
    op = f' opacity="{opacity}"' if opacity is not None else ''
    return (f'<path d="{d}" stroke="{stroke}" stroke-width="{sw}" fill="{fill}" '
            f'stroke-linecap="{cap}" stroke-linejoin="{join}"{op}/>')


def C(cx, cy, r, fill, stroke=None, sw=1, opacity=None):
    a = [f'cx="{cx}"', f'cy="{cy}"', f'r="{r}"', f'fill="{fill}"']
    if stroke:
        a += [f'stroke="{stroke}"', f'stroke-width="{sw}"']
    if opacity is not None:
        a.append(f'opacity="{opacity}"')
    return f'<circle {" ".join(a)}/>'


def write_svg(path, width, height, body, defs=""):
    txt = (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} {height}" '
           f'width="{width}" height="{height}" font-family="{SANS}">\n'
           f'<defs>{defs}</defs>\n' + "\n".join(body) + "\n</svg>\n")
    with open(path, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(txt)
    return len(txt)
