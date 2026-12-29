"""Draws Sasanqua.ico: the round control of the steering wheel, with a sasanqua (camellia) flower as its middle button. usage: make_icon.py [preview.png]   needs Pillow
Small sizes are drawn with fewer and larger parts, not just scaled down."""
import math,os,sys
from PIL import Image,ImageDraw,ImageFilter
def disc(n,cx,cy,r,top,bottom):      # a disc shaded from top to bottom
    g=Image.new('RGBA',(1,n)); g.putdata([tuple(int(a+(b-a)*min(1,max(0,(y-cy+r)/(2*r)))) for a,b in zip(top,bottom))+(255,) for y in range(n)]); g=g.resize((n,n))
    m=Image.new('L',(n,n)); ImageDraw.Draw(m).ellipse((cx-r,cy-r,cx+r,cy+r),fill=255); g.putalpha(m); return g
def draw(size):
    k=max(4,1024//size); n=size*k; c=n/2; im=Image.new('RGBA',(n,n)); small=size<=24; mid=size<=40
    def put(l): im.alpha_composite(l)
    ring=.49; w=.075 if small else .05 if mid else .035
    put(disc(n,c,c,n*ring,(250,250,252),(120,124,132))); put(disc(n,c,c,n*(ring-w),(66,69,76),(20,21,24)))      # chrome ring, dark dial
    d=ImageDraw.Draw(im); white=(245,246,248,255)
    if not small:
        r=n*.335; s=n*(.062 if mid else .05); t=n*(.02 if mid else .013)
        for x,y in((c,c-r),(c,c+r)): d.rounded_rectangle((x-s,y-t,x+s,y+t),t*.6,fill=white)
        d.rounded_rectangle((c-t,c-r-s,c+t,c-r+s),t*.6,fill=white)
        for q in(-1,1): d.polygon([(c+q*(r+s),c),(c+q*(r-s*.8),c-s*1.05),(c+q*(r-s*.8),c+s*1.05)],fill=white)
    R=n*(.37 if small else .235 if mid else .225)      # flower
    if not mid: put(disc(n,c,c,R*1.12,(14,15,17),(52,54,60)))
    for i in range(6):
        l=Image.new('RGBA',(n,n)); e=ImageDraw.Draw(l); a=R*.56; b=R*.40
        shade=(236,84,138) if i%2 else (246,116,162); e.ellipse((c-b,c-a*1.76,c+b,c+R*.10),fill=(188,40,96,255)); g=R*.045; e.ellipse((c-b+g,c-a*1.76+g,c+b-g,c+R*.10-g),fill=shade+(255,))
        if not mid: e.ellipse((c-b*.5,c-a*1.6,c+b*.5,c-R*.25),fill=tuple(min(255,v+22) for v in shade)+(255,))
        put(l.rotate(i*60,Image.BICUBIC,center=(c,c)))
    d=ImageDraw.Draw(im); q=R*.29; d.ellipse((c-q,c-q,c+q,c+q),fill=(250,190,40,255))
    if not mid:
        for i in range(12): x,y=c+q*1.02*math.cos(i*math.pi/6),c+q*1.02*math.sin(i*math.pi/6); z=R*.065; d.ellipse((x-z,y-z,x+z,y+z),fill=(255,222,110,255))
        q*=.5; d.ellipse((c-q,c-q,c+q,c+q),fill=(226,150,24,255))
    return im.resize((size,size),Image.LANCZOS)
S=[256,128,64,48,40,32,24,20,16]; P=[draw(s) for s in S]
P[0].save(os.path.join(os.path.dirname(os.path.abspath(__file__)),'Sasanqua.ico'),sizes=[(s,s) for s in S],append_images=P[1:])
if len(sys.argv)>1:      # each size as it is, on light and dark; then the small ones enlarged
    v=Image.new('RGB',(900,720),(243,243,243)); v.paste((32,32,32),(0,270,900,540)); 
    for y in(0,270):
        x=8
        for p in P: v.paste(p,(x,y+8),p); x+=p.width+12
    x=8
    for p in P[5:]: b=p.resize((160,160),Image.NEAREST); v.paste(b,(x,550),b); x+=175
    v.save(sys.argv[1])
