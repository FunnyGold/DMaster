# -*- coding: utf-8 -*-
"""把生成好的矢量稿封装为 DrawAI 原生 .drawai（一个画布 = 一张 UI 探索稿）。

仅为新建探索稿：结构与 diagram_apply 在空白路径上创建的格式一致，之后交给
DrawAI 的 diagram_read/diagram_export 验证与导出。
"""
import json
import sys
import uuid
from pathlib import Path
from urllib.parse import quote

ROOT = Path(__file__).resolve().parents[1]


def make(svg_name, out_name, x=40, y=40, w=1440, h=900, page_name="第 1 页"):
    svg = (ROOT / svg_name).read_text(encoding="utf-8")
    encoded = quote(svg, safe="")
    style = "shape=image;imageAspect=0;image=data:image/svg+xml," + encoded + ";"
    doc = {
        "format": "dsh-drawai",
        "schemaVersion": 1,
        "id": str(uuid.uuid4()),
        "pages": [{
            "id": str(uuid.uuid4()),
            "name": page_name,
            "doc": {
                "version": 2,
                "meta": {"layout": "none"},
                "nodes": [{"id": "n1", "label": "", "style": style, "w": w, "h": h, "x": x, "y": y}],
                "edges": [],
                "layers": [{"id": "1", "name": "", "visible": True, "locked": False}],
                "labels": [],
            },
        }],
    }
    out = ROOT / out_name
    out.write_text(json.dumps(doc, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"wrote {out} ({out.stat().st_size} bytes)")


if __name__ == "__main__":
    make(sys.argv[1], sys.argv[2], page_name=sys.argv[3] if len(sys.argv) > 3 else "第 1 页")
