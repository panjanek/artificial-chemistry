# usage: random_search.py <firstSeed> <secondsBudget>   or   random_search.py score <outname> ...
# Invent random chemistries, run each briefly, rank by "repeated complexity" and by sustained activity.
import csv,json,os,random,re,subprocess,sys,time
from concurrent.futures import ThreadPoolExecutor
S=os.environ.get("CHEMLAB_WORK",os.path.join(os.path.dirname(os.path.abspath(__file__)),"work")); N=450
def size(n): return sum(map(int,re.findall(r'[A-Z](\d+)',n.split(':')[1]))) if ':' in n else len(n)
def score(d):
    sp=list(csv.DictReader(open(d+"/species.csv"))); m=list(csv.DictReader(open(d+"/metrics.csv"))); last=sp[-1]['step'] if sp else None
    fin=[(r['species'],int(r['count'])) for r in sp if r['step']==last]; fin=list(dict(fin).items()); n=float(open(d+"/summary.txt").read().split('N=')[1].split()[0])
    rci=sum((c-1)*size(s) for s,c in fin if size(s)>=4)/n
    k=int(len(m)*.8); act=(int(m[-1]['reactions'])-int(m[k]['reactions']))/n/max(1,int(m[-1]['step'])-int(m[k]['step']))*1e4
    return dict(rci=rci,activity=act,species=int(m[-1]['species']),max=int(m[-1]['maxSize']),bonded=float(m[-1]['bondedFrac']),top=[f"{s} x{c}" for s,c in sorted(fin,key=lambda q:-q[1])[:4]])
def gen(seed):
    r=random.Random(seed); T="ABC"[:r.choice([2,3])]; ns=r.choice([2,3,4]); rules=[]; seen=set()
    while len(rules)<r.randint(5,9):
        a,b=r.choice(T),r.choice(T); lo=0 if len(rules)<2 else None; s=0 if lo==0 else r.randrange(ns); t=0 if lo==0 else r.randrange(ns); rel='+' if lo==0 else r.choice("+-^")
        if (a,s,rel,b,t) in seen or (b,t,rel,a,s) in seen: continue
        seen.add((a,s,rel,b,t)); out='-' if rel in '+^' else r.choice("--+"); u,v=r.randrange(ns),r.randrange(ns)
        if out==rel and (u,v)==(s,t): continue
        rules.append(f"{a}{s} {rel} {b}{t} -> {a}{u}{out if out=='-' else ' + '}{b}{v} @{r.choice([1,.3,.1,.01,.001])}")
    return dict(name=f"rnd{seed}",dim=2,box=[36,36],steps=30000,metricsEvery=1500,freeRepel=.3,bendK=r.choice([0,10]),elements={t:dict(count=N//len(T),valence=r.choice([2,2,3,4]),color=c) for t,c in zip(T,["#38bdf8","#fbbf24","#fb7185"])},rules=rules)
def run(seed):
    d=f"{S}/out/rnd/{seed}"; os.makedirs(d,exist_ok=True); json.dump(gen(seed),open(d+"/recipe.json","w"),indent=1)
    p=subprocess.run([S+"/bin/chemlab.exe","run",d+"/recipe.json","--out",d,"--max-seconds","6"],capture_output=True,text=True)
    return (seed,score(d)) if p.returncode==0 else (seed,None)
if __name__=="__main__":
    if sys.argv[1]=="score":
        for d in sys.argv[2:]: s=score(f"{S}/out/{d}"); print(f"{d:12} rci={s['rci']:.3f} activity={s['activity']:.2f} species={s['species']} max={s['max']}")
        sys.exit()
    t0=time.time(); budget=float(sys.argv[2]); res=[]; first=int(sys.argv[1])
    with ThreadPoolExecutor(3) as ex:
        def go(s): return run(s) if time.time()-t0<budget else None
        res=[r for r in ex.map(go,range(first,first+2000)) if r]
    bad=sum(1 for _,s in res if s is None); res=[r for r in res if r[1]]; json.dump(res,open(f"{S}/out/rnd/results-{first}.json","w"))
    inert=sum(1 for _,s in res if s['bonded']<.05); blob=sum(1 for _,s in res if s['max']>.5*N); print(f"{len(res)} chemistries in {time.time()-t0:.0f}s, failed {bad}; inert {inert}; one giant blob {blob}; still active {sum(1 for _,s in res if s['activity']>1)}; rci>0.1: {sum(1 for _,s in res if s['rci']>.1)}; rci>0.3: {sum(1 for _,s in res if s['rci']>.3)}")
    for s,q in sorted(res,key=lambda r:-r[1]['rci'])[:10]: print(f"  seed {s}: rci={q['rci']:.2f} act={q['activity']:.1f} species={q['species']} max={q['max']} {q['top']}")
