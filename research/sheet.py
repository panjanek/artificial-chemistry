# contact sheet: sheet.py out.png label=frame.png ...   (tiles scaled to 560 px wide)
import sys
from PIL import Image, ImageDraw, ImageFont
W=560; items=[a.split('=',1) for a in sys.argv[2:]]; f=ImageFont.truetype("arial.ttf",20)
ims=[]
for l,p in items:
    im=Image.open(p).convert('RGB'); im=im.resize((W,int(im.height*W/im.width)),Image.LANCZOS); t=Image.new('RGB',(W,im.height+28),(16,18,26)); t.paste(im,(0,28)); ImageDraw.Draw(t).text((6,3),l,font=f,fill=(230,230,235)); ims.append(t)
cols=min(3,len(ims)); rows=[ims[i:i+cols] for i in range(0,len(ims),cols)]
S=Image.new('RGB',(cols*W+(cols-1)*6,sum(max(i.height for i in r) for r in rows)+6*(len(rows)-1)),(60,62,70)); y=0
for r in rows:
    x=0
    for i in r: S.paste(i,(x,y)); x+=W+6
    y+=max(i.height for i in r)+6
S.save(sys.argv[1])
