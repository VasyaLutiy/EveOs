from pathlib import Path
import os,subprocess,tempfile,csv
from collections import defaultdict,Counter
from statistics import mean,median
from math import ceil
os.chdir(Path(__file__).resolve().parent)
src=Path('../Motion.cs').read_text(encoding='utf-8-sig').split(' static List<int[]> Seg')[0]
with tempfile.TemporaryDirectory() as tmp:
    cs=Path(tmp)/'Replay.cs'
    cs.write_text(src+Path('RateReplay.cs.inc').read_text())
    subprocess.run([Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe','/nologo','/optimize+','/r:System.Drawing.dll','/out:'+str(cs.with_suffix('.exe')),cs],check=True)
    subprocess.run([cs.with_suffix('.exe')],check=True)

def read(path):
    with open(path,encoding='utf-8-sig') as f:
        yield from csv.DictReader(f)
time={int(x['slot']):(float(x['start_ms'])+float(x['capture_ms']))/1000 for x in read('samples.csv')}
rows={}
tracks=defaultdict(dict)
for x in read('motion.csv'):
    i,r,k=map(int,(x['slot'],x['row'],x['track']))
    d,v=[int(x[f]) if x[f] else None for f in ('distance_m','radial')]
    rows[i,r]=k
    tracks[k][i]=(r,d,v)
runs=defaultdict(dict)
for x in read('rate-links.csv'):
    p,a,l,i,r,b=map(int,x.values())
    runs[p,a,l][rows[i,r],i]=b
assert len(runs)==91 and len(runs[1,0,5])==4592 and all(k==b for (k,i),b in runs[1,0,5].items())
def ok(pt):
    _,d,v=pt
    return d is not None and v is not None and 10000<=d<=100000 and abs(v)<=500
# Score only after replay. No reference IDs in the history estimator.
def predict(hist,step):
    i,d,v=hist[-1]
    now=[d]
    speeds=[]
    delta=0
    for (j,x,u),(z,y,w) in zip(hist[-2::-1],hist[:0:-1]):
        if time[i]-time[j]>(5.15 if step==25 else 5): break
        delta+=(u+w)*(time[z]-time[j])/2
        now.append(x+delta)
        if time[i]-time[z]<=1:speeds.append(w)
        oldest=j
    if len(now)<2 or time[i]-time[oldest]<2:return None
    return median(now),median(speeds)

threshold=int(os.environ.get('RATE_DELTA','20'))
events=[]
targets={}
for k,t in tracks.items():
    for i,pt in t.items():
        if not ok(pt):continue
        if i-1 in t and ok(t[i-1]) and abs(pt[2]-t[i-1][2])>=threshold:
            j=i
            while j in t and ok(t[j]) and abs(t[j][2]-t[i-1][2])>=threshold and (t[j][2]-t[i-1][2])*(pt[2]-t[i-1][2])>0:j+=1
            events.append((k,i,j))
        for h in (1,3,5,10):
            j=min(time,key=lambda z:abs(time[z]-time[i]-h))
            if abs(time[j]-time[i]-h)<=.15 and all(s in t and ok(t[s]) for s in range(i,j+1)):
                targets[k,i,h]=t[j][1]
def pct(x):return round(100*mean(x),1) if x else None
def avg(x):return round(mean(x),1) if x else None
results=[]
pooled=defaultdict(list)
forecasts={}
for (p,a,l),ids in runs.items():
    step=2.5 if p==50 else p
    slots=[i for i in range(300) if (i-a)%step in ((0,2) if p==50 else (0,))]
    assert set(slots)&time.keys()=={i for k,i in ids}
    prev={};owner={};hist=defaultdict(list);shifts=[];cuts=swaps=0
    predictions={}
    for (k,i),b in ids.items():
        t=tracks[k]
        r,d,v=t[i]
        if k in prev:
            j=prev[k]
            cuts+=ids[k,j]!=b
            if t[j][0]!=r:shifts.append(ids[k,j]==b)
        prev[k]=i
        if b in owner and owner[b]!=k:swaps+=1
        owner[b]=k
        seq=hist[b]
        if not ok(t[i]):
            seq.clear()
            continue
        if seq and i-seq[-1][0]>ceil(step):seq.clear()
        seq.append((i,d,v))
        estimate=predict(seq,step)
        if estimate:
            for h in (1,3,5,10):
                key=k,i,h
                if key in targets:predictions[key]=abs(estimate[0]+h*estimate[1]-targets[key])
    delays=[];used=set()
    for k,i,end in reversed(events):
        t=tracks[k]
        for j,z in zip(slots,slots[1:]):
            if not (j<i<=z<end) or (k,z) in used:continue
            if (k,j) not in ids or ids[k,z]!=ids[k,j] or not ok(t[j]):continue
            change=t[z][2]-t[j][2]
            if abs(change)>=threshold and change*(t[i][2]-t[i-1][2])>0:
                delays.append(time[z]-time[i]);used.add((k,z));break
    pooled[5/step,l].extend(delays)
    merged={17:2,26:23}
    missed29=29-len({merged.get(k,k) for k in prev})
    delays.sort()
    results.append(dict(hz=5/step,phase=a,ttl_slots=l,frames=len(set(slots)&time.keys()),missed=len(tracks)-len(prev),cuts=cuts,swaps=swaps,shifts=len(shifts),held=sum(shifts),events=len(events),detected=len(delays),delay_median=median(delays) if delays else None,delay_p95=delays[ceil(.95*len(delays))-1] if delays else None,forecasts=len(predictions),missed29=missed29))
    if l>5 or p==1:
        forecasts.setdefault(5/step,defaultdict(list))
        for key,e in predictions.items():forecasts[5/step][key].append(e)
def save(name,data):
    with open(name,'w',newline='') as f:
        w=csv.DictWriter(f,fieldnames=data[0]);w.writeheader();w.writerows(data)
if threshold==20: save('rate-runs.csv',results)
print('events',len(events),'eligible',len(targets))
for hz,l in sorted(set((r['hz'],r['ttl_slots']) for r in results),reverse=True):
    part=[r for r in results if r['hz']==hz and r['ttl_slots']==l]
    ds=sorted(pooled[hz,l])
    if ds:print('pooled',hz,l,len(ds),len(part)*len(events),round(median(ds),3),round(ds[ceil(.95*len(ds))-1],3),mean(r['missed29'] for r in part),max(r['missed'] for r in part))
    print(hz,l,*(avg([r[c] for r in part if r[c]!=None]) for c in list(results[0])[3:]))
common=set.intersection(*map(set,forecasts.values()))
scores=[]
for hz,f in sorted(forecasts.items(),reverse=True):
    for h in (1,3,5,10):
        keys=[key for key in common if key[2]==h]
        errors=[mean(f[key]) for key in keys]
        frame=[abs(tracks[k][i][1]+h*tracks[k][i][2]-targets[k,i,h]) for k,i,h in keys]
        scores.append(dict(hz=hz,h=h,available=sum(key[2]==h for key in f),paired=len(keys),tracks=len(set(key[0] for key in keys)),mae=avg(errors),one_frame=avg(frame)))
    print(hz,[(r['available'],r['paired'],r['mae'],r['one_frame']) for r in scores[-4:]])
if threshold==20: save('rate-errors.csv',scores)
