# Are the strands of the 'cell' run really enclosed by the ring membranes? Winding number of each membrane (unwrapped over the periodic box) around each strand.
import csv,sys,math
L=60.0; at=list(csv.DictReader(open(sys.argv[1]+"/final.csv"))); n=len(at)
X=[float(a['x']) for a in at]; Y=[float(a['y']) for a in at]; E=[a['element'] for a in at]; B=[[int(b) for b in a['bonds'].split()] for a in at]
mi=lambda d:d-L*round(d/L); seen=set(); mem=[]; strands=[]
for i in range(n):
    if i in seen or not B[i]: continue
    comp=[i]; seen.add(i)
    for j in comp:
        for k in B[j]:
            if k not in seen: seen.add(k); comp.append(k)
    (mem if E[i]=='M' else strands).append(comp)
rings=[]
for m in mem:
    if len(m)<30: continue
    path=None # longest simple cycle through the ring: walk, always leaving by the neighbour that is farthest along
    import collections
    # remove an edge and take the shortest path back; choose the edge giving the longest cycle
    best=[]
    for a in m[::5]:
        b=B[a][0]; prev={a:None}; q=collections.deque([a])
        while q:
            u=q.popleft()
            for v in B[u]:
                if v in prev or (u==a and v==b): continue
                prev[v]=u; q.append(v)
        if b in prev:
            c=[]; u=b
            while u is not None: c.append(u); u=prev[u]
            if len(c)>len(best): best=c
    px,py=[X[best[0]]],[Y[best[0]]]
    for u,v in zip(best,best[1:]): px.append(px[-1]+mi(X[v]-X[u])); py.append(py[-1]+mi(Y[v]-Y[u]))
    rings.append((len(m),len(best),px,py))
def wind(px,py,x,y):
    w=0
    for ox in (-L,0,L):
        for oy in (-L,0,L):
            t=0
            for k in range(len(px)):
                a=math.atan2(py[k]-y-oy,px[k]-x-ox); b=math.atan2(py[(k+1)%len(px)]-y-oy,px[(k+1)%len(px)]-x-ox); d=b-a
                t+=d-2*math.pi*round(d/(2*math.pi))
            if abs(t)>3: w+=1
    return w
cnt=[0]*len(rings); out=0
for s in strands:
    c=s[0]; hit=[r for r,(a,b,px,py) in enumerate(rings) if wind(px,py,X[c],Y[c])]
    if hit: cnt[hit[0]]+=1
    else: out+=1
print("membranes (atoms, contour):",[(a,b) for a,b,_,_ in rings]," strands inside each:",cnt," outside all:",out)
