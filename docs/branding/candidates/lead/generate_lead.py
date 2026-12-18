from __future__ import annotations
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont, ImageFilter
import numpy as np, math

HERE = Path(__file__).resolve().parent
S = 1024
SS = 2  # supersample

PAPER = (242, 238, 228)
WHITE = (251, 248, 241)
INK = (19, 19, 18)
IKB = (30, 62, 255)
FONT_D = Path(r"C:\Windows\Fonts\seguibl.ttf")


def lerp(c1, c2, t):
    return tuple(int(round(c1[i] + (c2[i]-c1[i])*t)) for i in range(3))

def vertical_gradient(size, top, bottom):
    w, h = size
    a = np.linspace(0, 1, h, dtype=np.float32)[:, None, None]
    c1 = np.array(top, dtype=np.float32)[None, None, :]
    c2 = np.array(bottom, dtype=np.float32)[None, None, :]
    arr = np.repeat(c1*(1-a)+c2*a, w, axis=1).astype(np.uint8)
    return Image.fromarray(arr, 'RGB').convert('RGBA')

def rounded_mask(size, box, radius):
    m = Image.new('L', size, 0)
    ImageDraw.Draw(m).rounded_rectangle(box, radius=radius, fill=255)
    return m

def add_shadow(canvas, mask, offset=(0, 24), blur=36, color=(0,0,0), alpha=95):
    # shadow from mask
    sh = Image.new('RGBA', canvas.size, (0,0,0,0))
    a = mask.filter(ImageFilter.GaussianBlur(blur))
    # reduce alpha
    a = a.point(lambda v: int(v * alpha / 255))
    sh.putalpha(a)
    sh_rgb = Image.new('RGBA', canvas.size, color + (255,))
    sh_rgb.putalpha(a)
    canvas.alpha_composite(sh_rgb, dest=offset)

def shadowed_round_tile(size, box, radius, fill_func, shadow_alpha=100, blur=32, offset=(0,24), rim=None):
    S2 = size
    tile_mask = rounded_mask(size, box, radius)
    base = Image.new('RGBA', size, (0,0,0,0))
    add_shadow(base, tile_mask, offset=offset, blur=blur, alpha=shadow_alpha)
    fill = fill_func(size).convert('RGBA')
    fill.putalpha(tile_mask)
    base.alpha_composite(fill)
    if rim:
        rim_layer = Image.new('RGBA', size, (0,0,0,0))
        d = ImageDraw.Draw(rim_layer)
        col, width = rim
        d.rounded_rectangle(box, radius=radius, outline=col, width=width)
        # mask rim to tile
        rim_layer.putalpha(Image.composite(rim_layer.getchannel('A'), Image.new('L', size, 0), tile_mask))
        base.alpha_composite(rim_layer)
    return base, tile_mask

def add_radial_glow(img, cx, cy, rx, ry, color, strength=0.18):
    w,h = img.size
    yy,xx = np.mgrid[0:h,0:w].astype(np.float32)
    d = ((xx-cx)/rx)**2 + ((yy-cy)/ry)**2
    falloff = np.clip(1-d,0,1)**2 * strength
    arr = np.array(img).astype(np.float32)
    for i in range(3):
        arr[...,i] = arr[...,i]*(1-falloff) + color[i]*falloff
    return Image.fromarray(np.clip(arr,0,255).astype(np.uint8),'RGBA')

def save_candidate(im, name):
    # im is 1024 RGBA transparent
    out512 = im.resize((512,512), Image.Resampling.LANCZOS)
    out512.save(HERE / f"{name}.png")
    return out512

# ---------- L1: Blue Leaf D ----------
def make_blue_leaf():
    W = S
    # build at 1024 directly with antialias via rounded rectangle in supersampled layer for tile
    box=(54,50,970,970); radius=218
    # fill gradient with subtle radial sheen clipped
    top=(47,91,255); bottom=(17,40,210)
    fill=vertical_gradient((W,W),top,bottom)
    fill=add_radial_glow(fill, 315,245, 660,540, (180,205,255), 0.27)
    # second subtle sheen band diagonal
    arr=np.array(fill).astype(np.float32)
    yy,xx=np.mgrid[0:W,0:W].astype(np.float32)
    band=np.exp(-((xx+yy-1080)/170)**2)*0.08
    for i,c in enumerate((255,255,255)):
        arr[...,i]=arr[...,i]*(1-band)+c*band
    fill=Image.fromarray(np.clip(arr,0,255).astype(np.uint8),'RGBA')
    base,tile_mask=shadowed_round_tile((W,W),box,radius,lambda _:fill,shadow_alpha=86,blur=34,offset=(0,22),rim=((255,255,255,88),5))
    # main white D with soft inner dark shadow
    font=ImageFont.truetype(str(FONT_D), 720)
    layer=Image.new('RGBA',(W,W),(0,0,0,0)); d=ImageDraw.Draw(layer)
    text='D'
    bb=d.textbbox((0,0),text,font=font)
    tw,th=bb[2]-bb[0],bb[3]-bb[1]
    x=(W-tw)/2-bb[0]-22; y=(W-th)/2-bb[1]-18
    # dark blue offset shadow
    sh=Image.new('RGBA',(W,W),(0,0,0,0)); ImageDraw.Draw(sh).text((x+8,y+16),text,font=font,fill=(8,20,110,100))
    sh=sh.filter(ImageFilter.GaussianBlur(12)); sh.putalpha(Image.composite(sh.getchannel('A'), Image.new('L',(W,W),0), tile_mask))
    base.alpha_composite(sh)
    # white slightly warm gradient text mask
    mask=Image.new('L',(W,W),0); ImageDraw.Draw(mask).text((x,y),text,font=font,fill=255)
    grad=vertical_gradient((W,W),(255,255,252),(239,236,222))
    grad.putalpha(mask)
    base.alpha_composite(grad)
    # folded warm paper corner bottom-right clipped to tile
    fold=Image.new('RGBA',(W,W),(0,0,0,0)); d=ImageDraw.Draw(fold)
    # triangle paper fold: cut square corner
    pts=[(970,742),(970,970),(742,970)]
    d.polygon(pts, fill=(250,246,235,255))
    # subtle shadow band under fold
    d.line([(742,970),(970,742)], fill=(9,24,120,70), width=8)
    # a tiny darker fold side
    d.polygon([(970,742),(970,806),(806,970),(742,970)], fill=(226,217,197,255))
    # clip fold to tile
    fa=Image.composite(fold.getchannel('A'), Image.new('L',(W,W),0), tile_mask)
    fold.putalpha(fa); base.alpha_composite(fold)
    # inner rim accent at top-left
    rim=Image.new('RGBA',(W,W),(0,0,0,0)); d=ImageDraw.Draw(rim)
    d.arc((box[0]+12,box[1]+12,box[2]-12,box[3]-12), 198, 282, fill=(255,255,255,74), width=7)
    rim.putalpha(Image.composite(rim.getchannel('A'), Image.new('L',(W,W),0), tile_mask)); base.alpha_composite(rim)
    return save_candidate(base,'lead-1-blue-leaf')

# ---------- L2: Paper Sun D ----------
def make_paper_sun():
    W=S; box=(54,48,970,970); radius=220
    fill=vertical_gradient((W,W),(252,249,242),(233,223,203))
    fill=add_radial_glow(fill, 320,220,760,600,(255,255,252),0.35)
    base,tile_mask=shadowed_round_tile((W,W),box,radius,lambda _:fill,shadow_alpha=78,blur=36,offset=(0,24),rim=((255,255,255,175),5))
    # IKB sun/disk top right; clip to tile
    sun=Image.new('RGBA',(W,W),(0,0,0,0)); ds=ImageDraw.Draw(sun)
    ds.ellipse((620,165,948,493), fill=(30,62,255,255))
    # subtle gradient overlay on sun
    sun=add_radial_glow(sun, 700,240, 260,240, (128,150,255),0.45)
    sun.putalpha(Image.composite(sun.getchannel('A'),Image.new('L',(W,W),0),tile_mask)); base.alpha_composite(sun)
    # subtle black hairline underline lower left
    # black D in Segoe UI Black, size 690 positioned slightly left; shadow warm
    font=ImageFont.truetype(str(FONT_D),700)
    layer=Image.new('RGBA',(W,W),(0,0,0,0)); d=ImageDraw.Draw(layer)
    text='D'; bb=d.textbbox((0,0),text,font=font); tw,th=bb[2]-bb[0],bb[3]-bb[1]
    x=(W-tw)/2-bb[0]-62; y=(W-th)/2-bb[1]+18
    # soft shadow
    sh=Image.new('RGBA',(W,W),(0,0,0,0)); ImageDraw.Draw(sh).text((x+4,y+12),text,font=font,fill=(70,50,18,80)); sh=sh.filter(ImageFilter.GaussianBlur(10)); sh.putalpha(Image.composite(sh.getchannel('A'),Image.new('L',(W,W),0),tile_mask)); base.alpha_composite(sh)
    mask=Image.new('L',(W,W),0); ImageDraw.Draw(mask).text((x,y),text,font=font,fill=255)
    # dark ink with subtle warm bottom
    grad=vertical_gradient((W,W),(25,25,23),(12,12,11)); grad.putalpha(mask); base.alpha_composite(grad)
    # small paper-white diagonal cut? Add three tiny typographic bars bottom right maybe "01 / 26" too tiny
    # thin ink rule under D at bottom left
    dline=Image.new('RGBA',(W,W),(0,0,0,0)); dd=ImageDraw.Draw(dline)
    dd.rectangle((154,870,428,884), fill=(19,19,18,235))
    dline.putalpha(Image.composite(dline.getchannel('A'),Image.new('L',(W,W),0),tile_mask)); base.alpha_composite(dline)
    return save_candidate(base,'lead-2-paper-sun')

# ---------- L3: Ink Origami Drop ----------
def make_origami():
    W=S; box=(54,48,970,970); radius=228
    fill=vertical_gradient((W,W),(39,39,36),(11,11,10))
    fill=add_radial_glow(fill, 370,220,760,560,(120,118,108),0.20)
    base,tile_mask=shadowed_round_tile((W,W),box,radius,lambda _:fill,shadow_alpha=112,blur=36,offset=(0,25),rim=((255,255,255,38),4))
    # Arrow shadow
    arrow_pts_left=[(508,190),(430,190),(430,534),(284,534),(512,806)]
    arrow_pts_right=[(516,190),(594,190),(594,534),(740,534),(512,806)]
    # softer skew for fold: apex at512,816
    layer=Image.new('RGBA',(W,W),(0,0,0,0)); d=ImageDraw.Draw(layer)
    # shadow: full arrow polygon translated down
    full=[(430,190),(594,190),(594,534),(744,534),(512,814),(280,534),(430,534)]
    sh=Image.new('RGBA',(W,W),(0,0,0,0)); ImageDraw.Draw(sh).polygon([(x+2,y+20) for x,y in full], fill=(0,0,0,180)); sh=sh.filter(ImageFilter.GaussianBlur(18)); sh.putalpha(Image.composite(sh.getchannel('A'),Image.new('L',(W,W),0),tile_mask)); base.alpha_composite(sh)
    # left face warm gradient
    def poly_gradient(points, top, bottom, bbox):
        mask=Image.new('L',(W,W),0); ImageDraw.Draw(mask).polygon(points, fill=255)
        g=vertical_gradient((W,W),top,bottom); g.putalpha(mask); return g
    left=poly_gradient([(512,190),(430,190),(430,534),(284,534),(512,812)],(253,250,243),(228,217,195),(0,0,W,W))
    right=poly_gradient([(512,190),(594,190),(594,534),(740,534),(512,812)],(92,124,255),(22,54,222),(0,0,W,W))
    base.alpha_composite(left); base.alpha_composite(right)
    # center seam subtle light line left of center and dark line right
    seam=Image.new('RGBA',(W,W),(0,0,0,0)); ds=ImageDraw.Draw(seam)
    ds.line([(512,190),(512,812)], fill=(255,255,255,135), width=3)
    ds.line([(516,190),(516,812)], fill=(10,24,140,85), width=3)
    seam.putalpha(Image.composite(seam.getchannel('A'),Image.new('L',(W,W),0),tile_mask)); base.alpha_composite(seam)
    # top stem highlight and round caps? polygon already flat; add small rounded top via ellipse? keep flat swiss
    # small paper label tick at bottom left maybe 4 bars? no
    # Add thin blue horizontal accent baseline at bottom-left for brand rhythm
    acc=Image.new('RGBA',(W,W),(0,0,0,0)); da=ImageDraw.Draw(acc)
    da.rectangle((154,864,246,878), fill=(30,62,255,255))
    da.rectangle((262,864,352,878), fill=(251,248,241,150))
    acc.putalpha(Image.composite(acc.getchannel('A'),Image.new('L',(W,W),0),tile_mask)); base.alpha_composite(acc)
    return save_candidate(base,'lead-3-fold-drop')

# ---------- Preview board ----------
def make_preview(cands):
    W,H=1600,1120
    board=Image.new('RGB',(W,H),(247,244,238))
    d=ImageDraw.Draw(board)
    # fonts
    f_title=ImageFont.truetype(r'C:\Windows\Fonts\bahnschrift.ttf',44)
    f_label=ImageFont.truetype(r'C:\Windows\Fonts\bahnschrift.ttf',26)
    f_small=ImageFont.truetype(r'C:\Windows\Fonts\segoeui.ttf',18)
    f_micro=ImageFont.truetype(r'C:\Windows\Fonts\consola.ttf',14)
    d.text((60,34),'DMaster · icon concepts / LEAD',font=f_title,fill=(19,19,18))
    d.text((60,88),'3 new directions from lead · judged at 256 / 64 / 32 / 16 px on paper & ink',font=f_small,fill=(91,85,76))
    # light / dark halves per row
    rows=[(140,100,780,(247,244,238),(81,74,62)),(140,100,780,(19,19,18),(235,230,218))]
    # we'll have 3 columns each concept, top light bottom dark? easier 3 columns and each card has light top/dark bottom.
    colw=480; startx=70; y0=150; cardh=900
    for i,(name,concept,desc,img) in enumerate(cands):
        x=startx+i*(colw+30)
        # card light top 460, dark bottom 360
        d.rounded_rectangle((x,y0,x+colw,y0+cardh), radius=24, fill=(255,255,255), outline=(218,210,195), width=2)
        # light zone
        d.rounded_rectangle((x+18,y0+18,x+colw-18,y0+500), radius=16, fill=(242,238,228))
        # dark zone
        d.rounded_rectangle((x+18,y0+516,x+colw-18,y0+cardh-18), radius=16, fill=(20,20,19))
        # big icon 256
        big=img.resize((256,256),Image.Resampling.LANCZOS)
        board.paste(big,(x+112,y0+56),big)
        # light row small sizes 64,48,32,16
        small=[]
        for sz in (64,40,32,24,16):
            small.append(img.resize((sz,sz),Image.Resampling.LANCZOS))
        sx=x+52
        for sm in small:
            board.paste(sm,(sx,y0+342),sm); sx+=sm.width+18
        # dark zone: big 128 + smalls
        bigd=img.resize((128,128),Image.Resampling.LANCZOS)
        board.paste(bigd,(x+46,y0+580),bigd)
        sx=x+210
        for sz in (64,40,32,24,16):
            sm=img.resize((sz,sz),Image.Resampling.LANCZOS); board.paste(sm,(sx,y0+596),sm); sx+=sz+15
        # name
        d.text((x+30,y0+740),name,font=f_label,fill=(19,19,18))
        d.text((x+30,y0+780),concept,font=f_small,fill=(91,85,76))
        # wrap description
        words=desc
        # manual wrap via draw.textlength
        lines=[]; cur=''
        for ch in words:
            if d.textlength(cur+ch,font=f_small)>colw-60:
                lines.append(cur); cur=ch
            else: cur+=ch
        if cur: lines.append(cur)
        for li,line in enumerate(lines[:3]):
            d.text((x+30,y0+812+li*24),line,font=f_small,fill=(91,85,76))
        d.text((x+30,y0+cardh-32),'LEAD / 0'+str(i+1),font=f_micro,fill=(30,62,255))
    board.save(HERE/'preview-lead.png')
    # HTML gallery simple
    html='''<!doctype html><meta charset="utf-8"><title>DMaster icon concepts · Lead</title><style>body{font-family:Segoe UI,Microsoft YaHei,sans-serif;background:#f7f4ee;color:#131312;padding:28px}h1{font-family:Bahnschrift,sans-serif} .grid{display:flex;gap:24px;flex-wrap:wrap}.card{background:#fff;border:1px solid #dad2c3;border-radius:16px;padding:18px;width:480px}.light{background:#f2eee4;border-radius:12px;padding:24px;text-align:center}.dark{background:#131312;border-radius:12px;padding:24px;text-align:center;margin-top:10px}.sizes img{margin:8px 4px;vertical-align:middle}.desc{color:#5b554c;line-height:1.6}img{border-radius:0}</style><h1>DMaster · Icon candidates / LEAD</h1><div class="grid">'''
    for name,concept,desc,img in cands:
        html+=f'<div class="card"><h2>{name}</h2><div class="light"><img src="{name}.png" width="256"><div class="sizes">'+''.join(f'<img src="{name}.png" width="{s}" height="{s}">' for s in (64,40,32,24,16))+'</div></div>'
        html+=f'<div class="dark"><img src="{name}.png" width="128"><div class="sizes">'+''.join(f'<img src="{name}.png" width="{s}" height="{s}">' for s in (64,40,32,24,16))+'</div></div><p class="desc"><b>{concept}</b><br>{desc}</p></div>'
    html+='</div>'
    (HERE/'index.html').write_text(html,encoding='utf-8')

if __name__=='__main__':
    c1=make_blue_leaf(); c2=make_paper_sun(); c3=make_origami()
    make_preview([
        ('lead-1-blue-leaf','蓝页 D / Blue Leaf','IKB 蓝色圆角渐变底，超大纸白 D，右下暖纸折角，现代精致、对比强。',c1),
        ('lead-2-paper-sun','纸日 D / Paper Sun','暖纸底 + 墨黑 D + 右上 IKB 圆日，瑞士海报式强构成，轻盈有信心。',c2),
        ('lead-3-fold-drop','折纸落 / Fold Drop','深墨圆角底上的双色纸折箭头：暖纸与 IKB 两面折叠，表现下载与纸张。',c3),
    ])
    print('lead candidates generated')
