from pathlib import Path
from PIL import Image, ImageDraw, ImageFont
root=Path(__file__).resolve().parent
items=[
 ("lead","蓝页 D","Blue Leaf","LEAD",root/"lead/lead-1-blue-leaf.png"),
 ("lead","纸日 D","Paper Sun","LEAD",root/"lead/lead-2-paper-sun.png"),
 ("lead","折纸落","Fold Drop","LEAD",root/"lead/lead-3-fold-drop.png"),
 ("lab-a","蓝港","Blue Harbor","LAB A",root/"lab-a/a1-preview-512.png"),
 ("lab-a","纸间风","Paper Breeze","LAB A",root/"lab-a/a2-preview-512.png"),
 ("lab-a","夜航蓝","Night Flight","LAB A",root/"lab-a/a3-preview-512.png"),
 ("lab-b","蓝盘落点","Blue Landing","LAB B",root/"lab-b/b1-blue-landing-1024.png"),
 ("lab-b","俯冲蓝带","Diving Ribbon","LAB B",root/"lab-b/b2-diving-ribbon-1024.png"),
 ("lab-b","折纸成箭","Folded Descent","LAB B",root/"lab-b/b3-folded-descent-1024.png"),
 ("lab-c","纸间门廊","Paper Portal","LAB C",root/"lab-c/c1-paper-portal-512.png"),
 ("lab-c","折页落签","Foldmark","LAB C",root/"lab-c/c2-foldmark-512.png"),
 ("lab-c","纸页队列","Paper Queue","LAB C",root/"lab-c/c3-paper-queue-512.png"),
]
W,H=1680,1850
board=Image.new('RGB',(W,H),(246,243,236)); d=ImageDraw.Draw(board)
fb=Path(r'C:\Windows\Fonts\bahnschrift.ttf')
f_title=ImageFont.truetype(str(fb),46)
f_sub=ImageFont.truetype(r'C:\Windows\Fonts\segoeui.ttf',19)
f_no=ImageFont.truetype(r'C:\Windows\Fonts\consola.ttf',16)
f_name=ImageFont.truetype(str(fb),30)
f_en=ImageFont.truetype(r'C:\Windows\Fonts\consola.ttf',13)
f_small=ImageFont.truetype(r'C:\Windows\Fonts\segoeui.ttf',15)
d.text((54,34),'DMaster · Icon Candidates / 12',font=f_title,fill=(19,19,18))
d.text((56,94),'12 original concepts from lead + 3 labs · each shown at 256px on paper & ink, plus 32/16px actual pixels',font=f_sub,fill=(92,86,77))
d.line((56,132,W-56,132),fill=(19,19,18),width=2)
cellw=516; cellh=400; x0=54; y0=155; gapx=24; gapy=22
for i,(lab,cn,en,labname,path) in enumerate(items):
    col=i%3; row=i//3
    x=x0+col*(cellw+gapx); y=y0+row*(cellh+gapy)
    d.rounded_rectangle((x,y,x+cellw,y+cellh),radius=18,fill=(255,255,255),outline=(217,209,194),width=2)
    # light and dark halves for icon
    d.rounded_rectangle((x+14,y+14,x+250,y+250),radius=12,fill=(242,238,228))
    d.rounded_rectangle((x+264,y+14,x+cellw-14,y+250),radius=12,fill=(19,19,18))
    im=Image.open(path).convert('RGBA')
    big=im.resize((210,210),Image.Resampling.LANCZOS)
    board.paste(big,(x+27,y+27),big)
    board.paste(big,(x+284,y+27),big)
    # small sizes row below panels
    sx=x+22
    for sz in (32,24,16):
        sm=im.resize((sz,sz),Image.Resampling.LANCZOS); board.paste(sm,(sx,y+266),sm); sx+=sz+9
    sx=x+cellw-175
    for sz in (32,24,16):
        sm=im.resize((sz,sz),Image.Resampling.LANCZOS); board.paste(sm,(sx,y+270),sm); sx+=sz+9
    # label
    d.text((x+24,y+312),f'{i+1:02d}',font=f_no,fill=(30,62,255))
    d.text((x+58,y+302),cn,font=f_name,fill=(19,19,18))
    d.text((x+24,y+350),f'{en}  /  {labname}',font=f_en,fill=(100,94,85))
    d.text((x+cellw-112,y+348),lab,font=f_en,fill=(150,142,131))
board.save(root/'overview-all.png')
# HTML gallery
parts=['<!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>DMaster 图标候选 · 12 方案</title>',
'<style>body{margin:0;background:#f2eee4;color:#131312;font-family:"Segoe UI","Microsoft YaHei",sans-serif;padding:32px 44px 60px}h1{font-family:Bahnschrift,sans-serif;font-size:40px;margin:0 0 4px}p.lead{color:#5b554c;margin:0 0 22px}.sheet{background:#fff;border:1px solid #d9d1c2;border-radius:16px;padding:12px;margin:18px 0;box-shadow:0 6px 24px rgba(19,19,18,.08)}.sheet img{width:100%;display:block;border-radius:10px}.grid{display:grid;grid-template-columns:repeat(4,1fr);gap:18px;margin-top:26px}.card{background:#fff;border:1px solid #d9d1c2;border-radius:14px;padding:14px}.pair{display:flex;gap:6px}.pair div{flex:1;border-radius:10px;display:flex;align-items:center;justify-content:center;padding:8px}.light{background:#f2eee4}.dark{background:#131312}.pair img{width:100%;max-width:160px}.name{font-family:Bahnschrift,sans-serif;font-size:22px;margin:10px 0 2px}.src{font:12px Consolas,monospace;color:#8a7f6e}.tag{display:inline-block;background:#1e3eff;color:#fff;padding:2px 7px;border-radius:3px;font:11px Consolas;margin-bottom:6px}.row{display:flex;align-items:center;gap:8px;margin-top:8px}.row img{display:inline-block!important;width:auto!important}code{background:#eeeadf;padding:2px 6px;border-radius:4px}</style>',
'<h1>DMaster · Icon Candidates</h1><p class="lead">12 个原创图标候选，3 个来自 lead、9 个来自 3 个设计实验室。用户已选定 <strong>Lab B · B1 蓝盘落点</strong> 并应用于生产图标；其余方案保留供对比与后续演进。</p>',
f'<div class="sheet"><img src="overview-all.png" alt="overview"></div>']
for lab,title in [('lead','LEAD · 主线自研'),('lab-a','LAB A · 现代精致圆角'),('lab-b','LAB B · 瑞士海报/编辑感'),('lab-c','LAB C · 抽象符号/新方向')]:
    p=root/lab/f'preview-{lab.split("-")[-1]}.png'
    if lab=='lead': p=root/'lead/preview-lead.png'
    parts.append(f'<h2>{title}</h2><div class="sheet"><img src="{p.relative_to(root).as_posix()}" alt="{lab}"></div>')
parts.append('<h2>逐项大图（浅底 / 深底）</h2><div class="grid">')
for lab,cn,en,labname,path in items:
    rel=path.relative_to(root).as_posix()
    parts.append(f'<div class="card"><div class="tag">{labname}</div><div class="pair"><div class="light"><img src="{rel}"></div><div class="dark"><img src="{rel}"></div></div><div class="name">{cn}</div><div class="src">{en}</div><div class="row"><span>32</span>'+''.join(f'<img src="{rel}" width="{s}" height="{s}">' for s in (32,24,16))+'</div></div>')
parts.append('</div></html>')
(root/'index.html').write_text('\n'.join(parts),encoding='utf-8')
print('overview-all.png', (root/'overview-all.png').stat().st_size, 'index.html', (root/'index.html').stat().st_size)
