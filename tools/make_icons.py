from PIL import Image, ImageDraw
import math, os
OUT=os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'nx', 'application')
S=128
def base(color):
    im=Image.new('RGBA',(S,S),(0,0,0,0)); d=ImageDraw.Draw(im)
    d.rectangle([0,0,S,S],fill=color)
    return im,d
W=(255,255,255,255)
def lock(d,closed,cx=64,cy=70,sc=1.0):
    bw,bh=int(56*sc),int(42*sc)
    d.rounded_rectangle([cx-bw//2,cy-bh//2+8,cx+bw//2,cy+bh//2+8],radius=int(6*sc),fill=W)
    r=int(18*sc); top=cy-bh//2+8
    if closed:
        d.arc([cx-r,top-2*r+4,cx+r,top+4+2],180,360,fill=W,width=int(9*sc))
        d.line([cx-r+4,top-r+4,cx-r+4,top+2],fill=W,width=int(9*sc)); d.line([cx+r-4,top-r+4,cx+r-4,top+2],fill=W,width=int(9*sc))
    else:
        d.arc([cx-r+14,top-2*r-6,cx+r+14,top-6+2],180,360,fill=W,width=int(9*sc))
        d.line([cx+r+10,top-r-6,cx+r+10,top-4],fill=W,width=int(9*sc))
    d.ellipse([cx-5,cy+4,cx+5,cy+14],fill=(0,0,0,90))
def arrow_circle(d,col=W):
    d.arc([28,28,100,100],40,320,fill=col,width=12)
    a=math.radians(40); x=64+36*math.cos(a); y=64+36*math.sin(a)
    d.polygon([(x+14,y-22),(x+18,y+8),(x-12,y-4)],fill=col)
def save(im,name):
    rgb=im.convert('RGB')
    for sz,suf in ((48,'.2l'),(32,'.2s'),(24,'.lc'),(16,'.sc'),(32,'')):
        rgb.resize((sz,sz),Image.LANCZOS).save(os.path.join(OUT,name+suf+'.bmp'))
im,d=base((230,126,34,255)); lock(d,False); save(im,'knx_check_out')
im,d=base((39,174,96,255)); lock(d,True); save(im,'knx_check_in')
im,d=base((39,174,96,255)); lock(d,True,cx=56,cy=74,sc=0.85); d.rounded_rectangle([70,18,118,52],radius=8,fill=W); d.polygon([(80,50),(76,64),(92,50)],fill=W); save(im,'knx_check_in_comment')
im,d=base((192,57,43,255)); d.arc([30,34,100,104],200,450 ,fill=W,width=12); d.polygon([(18,52),(50,40),(44,72)],fill=W); save(im,'knx_undo_check_out')
for nm,col,cl in (('knx_check_out_assy',(230,126,34,255),False),('knx_check_in_assy',(39,174,96,255),True)):
    im,d=base(col); 
    for i,(x,y) in enumerate(((18,18),(30,30))): d.rectangle([x,y,x+34,y+34],outline=W,width=6)
    lock(d,cl,cx=78,cy=78,sc=0.75); save(im,nm)
im,d=base((41,128,185,255)); arrow_circle(d); save(im,'knx_refresh')
im,d=base((41,128,185,255)); arrow_circle(d); d.rectangle([44,44,84,84],outline=W,width=6); save(im,'knx_refresh_assy')
im,d=base((52,73,94,255)); d.ellipse([56,24,72,40],fill=W); d.rounded_rectangle([56,50,72,104],radius=4,fill=W); save(im,'knx_status')
im,d=base((142,68,173,255))
for i in range(3): d.rectangle([26+i*12,22+i*12,78+i*12,86+i*12],fill=W,outline=(142,68,173,255),width=4)
save(im,'knx_versions')
im,d=base((142,68,173,255)); d.ellipse([22,22,106,106],outline=W,width=10); d.line([64,64,64,36],fill=W,width=9); d.line([64,64,86,76],fill=W,width=9); save(im,'knx_history')
im,d=base((243,156,18,255)); d.polygon([(20,40),(52,40),(60,50),(108,50),(108,100),(20,100)],fill=W); save(im,'knx_explorer')
im,d=base((127,140,141,255))
for k in range(8):
    a=math.radians(k*45); d.line([64+30*math.cos(a),64+30*math.sin(a),64+48*math.cos(a),64+48*math.sin(a)],fill=W,width=14)
d.ellipse([30,30,98,98],fill=W); d.ellipse([50,50,78,78],fill=(127,140,141,255)); save(im,'knx_settings')
im,d=base((127,140,141,255)); d.rectangle([32,20,96,108],fill=W)
for y in (40,58,76,94): d.line([42,y,86,y],fill=(127,140,141,255),width=6)
save(im,'knx_log')
im,d=base((41,128,185,255)); d.text((40,30),"K",fill=W); 
d.polygon([(38,24),(54,24),(54,58),(80,24),(98,24),(68,62),(100,104),(80,104),(54,70),(54,104),(38,104)],fill=W); save(im,'knx_kenesto')
print(sorted(os.listdir(OUT)))
# --- row state icons for the Status dialog
im,d=base((39,174,96,255)); lock(d,True); save(im,'knx_row_mine')
im,d=base((192,57,43,255)); lock(d,True); save(im,'knx_row_other')
im,d=base((149,165,166,255)); lock(d,False); save(im,'knx_row_free')
im,d=base((241,196,15,255)); arrow_circle(d); save(im,'knx_row_old')
im,d=base((189,195,199,255)); d.text((52,40),"?",fill=W); d.ellipse([44,30,84,70],outline=W,width=10); d.rectangle([58,64,70,84],fill=W); d.ellipse([57,92,71,106],fill=W); save(im,'knx_row_unknown')
# --- Force Refresh All: refresh arrows with an exclamation mark
im,d=base((192,57,43,255)); arrow_circle(d); d.rectangle([58,40,70,72],fill=W); d.ellipse([57,80,71,94],fill=W); save(im,'knx_force_refresh_all')
# --- Health Check: magnifier over a plus sign; My Check-Outs: clipboard with a lock
im,d=base((22,160,133,255)); d.rectangle([26,52,74,64],fill=W); d.rectangle([44,34,56,82],fill=W)
d.ellipse([58,58,98,98],outline=W,width=9); d.line([92,92,112,112],fill=W,width=12); save(im,'knx_health')
im,d=base((142,68,173,255)); d.rectangle([30,22,98,110],outline=W,width=8); d.rectangle([48,14,80,30],fill=W)
lock(d,True,cx=64,cy=66,sc=0.6); save(im,'knx_reminder')
# ---- 1.5.0: BOM, tubes, library
im,d=base((22,160,133,255))
for i,yy in enumerate([30,56,82]):
    d.rectangle([24,yy,38,yy+14],fill=W); d.rectangle([46,yy+3,104,yy+11],fill=W)
save(im,'knx_bom')
im,d=base((52,152,219,255))
d.arc([24,24,104,104],180,270,fill=W,width=14); d.line([24,64,24,108],fill=W,width=14); d.line([64,24,108,24],fill=W,width=14)
d.line([60,70,104,70],fill=W,width=5); d.line([60,86,104,86],fill=W,width=5); d.line([60,102,90,102],fill=W,width=5)
save(im,'knx_tubes')
im,d=base((211,84,0,255))
for x in (22,44,66): d.rectangle([x,26,x+16,102],fill=W)
d.polygon([(86,30),(100,26),(114,98),(100,102)],fill=W)
save(im,'knx_lib_add')
im,d=base((211,84,0,255))
d.rectangle([22,22,106,106],outline=W,width=7)
for yy in (46,66,86): d.line([22,yy,106,yy],fill=W,width=4)
d.line([52,22,52,106],fill=W,width=4)
save(im,'knx_lib_sheets')
im,d=base((211,84,0,255)); arrow_circle(d)
d.rectangle([52,52,76,76],fill=W)
save(im,'knx_lib_sync')
im,d=base((44,62,80,255))
d.rectangle([52,18,76,40],fill=W); d.line([64,40,64,58],fill=W,width=6); d.line([30,58,98,58],fill=W,width=6)
for x in (30,64,98): d.line([x,58,x,74],fill=W,width=6); d.rectangle([x-14,74,x+14,96],fill=W)
save(im,'knx_systems')
im,d=base((52,152,219,255))
d.arc([24,24,104,104],180,270,fill=W,width=14); d.line([24,64,24,108],fill=W,width=14); d.line([64,24,108,24],fill=W,width=14)
d.ellipse([60,60,108,108],fill=(241,196,15,255)); d.ellipse([72,72,96,96],fill=W)
save(im,'knx_tube_mat')
im,d=base((44,62,80,255))
d.ellipse([44,20,84,60],fill=W); d.pieslice([24,64,104,140],180,360,fill=W)
save(im,'knx_user')
