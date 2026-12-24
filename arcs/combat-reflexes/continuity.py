"""Offline virtual-clock experiment. No EVE connection or input."""
import csv, math
from collections import defaultdict,Counter
from datetime import datetime
from pathlib import Path
from statistics import median
root=Path(__file__).resolve().parent
archive=root/'observer/field-20261222-132555-700'
def read(path):
    with path.open(encoding='utf-8-sig') as f:
        yield from csv.DictReader(f)
def save(name,rows):
    with (root/name).open('w',newline='',encoding='utf-8') as f:
        w=csv.DictWriter(f,fieldnames=list(rows[0]))
        w.writeheader()
        w.writerows(rows)
def p95(xs):
    return sorted(xs)[math.ceil(len(xs)*.95)-1]

belt=list(read(root/'belt-timeline.csv'))
def timings(prefix):
    sub=[r for r in belt if prefix<=r['utc'][11:19] and r['utc'][11:19]<('16:55:13' if prefix=='16:54' else '16:56:55')]
    def t(r):return datetime.fromisoformat(r['utc'])
    click=next(r for r in sub if r['detail'].startswith('ok click'))
    req=max(t(r) for r in sub if r['detail'].startswith('request click') and t(r)<t(click))
    frame=max(t(r) for r in sub if ' frameId=' in r['detail'] and t(r)<req and r['event']=='ok')
    stop=next(t(r) for r in sub if r['event']=='sensor.stopped')
    end=next(t(r) for r in sub if r['event']=='mission.closed')
    return round((req-frame).total_seconds()*1000),round((end-stop).total_seconds()*1000)

capture={};ready={}
for r in read(archive/'samples.csv'):
    i=int(r['slot'])
    capture[i]=float(r['start_ms'])+float(r['capture_ms'])
    ready[i]=capture[i]+float(r['analysis_ms'])
points={(int(r['slot']),int(r['row'])):tuple(int(r[k]) if r[k] else None for k in ('distance_m','radial')) for r in read(archive/'motion.csv')}
ref={}
runs=defaultdict(lambda:defaultdict(dict))
for r in read(archive/'rate-links.csv'):
    p,a,l,i,row,k=map(int,r.values())
    if l==5 and p in (1,50):
        ref[p,a,i,k]=row
        runs[5 if p==1 else 2,a][i][k]=points[i,row]
assert len(runs)==6
def valid(x):
    return x and None not in x and 10000<=x[0]<=100000 and abs(x[1])<=500
def verdict(points,age,ttl):
    if not points or age>ttl or not all(map(valid,points)):return 'unknown'
    d,v=points[0]
    if any(abs(a-d)>=1000 or abs(b-v)>=20 for a,b in points[1:]):return 'review'
    return 'stable'

class Handoff:
    def __init__(self,run):
        self.run=run
        self.phase='pilot'
        self.ticks=0
    def close(self,run):
        if run==self.run and self.phase=='pilot':self.phase='waiting'
    def ack(self,run):
        if run==self.run and self.phase=='waiting':self.phase='released'
    def observe(self):
        if self.phase!='released':self.ticks+=1
    def can_input(self,run):
        return self.run==run and self.phase=='pilot'

def faults():
    a=(30000,-30)
    assert verdict([a,(29000,-30),a],100,800)=='review'
    assert verdict([a,None,a],100,800)=='unknown'
    assert verdict([a,a],801,800)=='unknown'
    assert verdict([a,a],800,800)=='stable'
    assert verdict([a,(30000,-10)],100,800)=='review'
    h=Handoff('current')
    h.ack('current');h.close('old')
    assert h.can_input('current')
    h.close('current');h.ack('old')
    for _ in range(100):h.observe()
    assert h.phase=='waiting' and h.ticks==100 and not h.can_input('current')
    h.ack('current');h.observe()
    assert h.phase=='released' and h.ticks==100 and not h.can_input('current')
faults()
comparisons=Counter()
windows=[];scores=[];handoffs=[]
for tag in ('16:56','16:54'):
    delay,gap=timings(tag)
    print('delay, stop to close',delay,gap)
    for (hz,phase),frames in sorted(runs.items(),reverse=True):
        slots=sorted(frames)
        assert all(ready[i]<ready[j] for i,j in zip(slots,slots[1:]))
        ages=[];updates=[];counts=defaultdict(Counter)
        for n,i in enumerate(slots):
            now=ready[i]+delay
            if now>max(ready.values()):continue
            path=[s for s in slots[n:] if ready[s]<=now]
            age=now-capture[path[-1]]
            ages.append(age);updates.append(len(path)-1)
            # Omitted planned ticks remain visible even after a later good sample.
            gap_flag=any(i<z<=path[-1] and (hz==5 or (z-phase)%5 in (0,2)) for z in set(range(300))-capture.keys())
            outcomes=Counter()
            full=[s for s in runs[5,0] if s>=i and ready[s]<=now]
            for k,x in frames[i].items():
                if not valid(x):continue
                values=[frames[s].get(k) for s in path]
                if hz==2:
                    row=ref[50,phase,i,k]
                    old=next(b for b in runs[5,0][i] if ref[1,0,i,b]==row)
                    truth=verdict([runs[5,0][s].get(old) for s in full],now-capture[full[-1]],800)
                    comparisons[delay,truth,verdict(values,age,800)]+=1
                for ttl in (500,800,1000):
                    result=verdict(values,age,ttl)
                    counts[ttl][result]+=1
                    if ttl==800:outcomes[result]+=1
            windows.append(dict(hz=hz,phase=phase,delay=delay,start=i,gap_flag=gap_flag,last=path[-1],updates=len(path)-1,age_ms=round(age),**{s:outcomes[s] for s in ('stable','review','unknown')}))
        for ttl,c in counts.items():
            scores.append(dict(delay_ms=delay,hz=hz,phase=phase,ttl=ttl,windows=len(ages),updates=median(updates),min_updates=min(updates),age50=round(median(ages)),age95=round(p95(ages)),age_max=round(max(ages)),stale=sum(x>ttl for x in ages),stable=c['stable'],review=c['review'],unknown=c['unknown']))
        for extra in (0,3000,10000):
            for i in slots:
                start=ready[i]
                close=start+gap
                ack=close+extra
                if ack>max(ready.values()):continue
                h=Handoff(i)
                h.close(i)  # input disabled at request in this test only
                for j in slots:
                    if start<ready[j]<close:h.observe()
                before=h.ticks
                h.close(i)
                for j in slots:
                    if close<=ready[j]<ack:h.observe()
                assert not h.can_input(i)
                h.ack(i);h.observe()
                assert h.phase=='released'
                handoffs.append(dict(gap=gap,hz=hz,phase=phase,start=i,ack_delay=extra,before=before,after=h.ticks-before))
save('continuity-windows.csv',windows)
save('continuity-scores.csv',scores)
save('continuity-handoff.csv',handoffs)
for delay in (4386,5931):
    for hz in (5,2):
        part=[x for x in windows if x['delay']==delay and x['hz']==hz]
        ages=[x['age_ms'] for x in part]
        n=[x['updates'] for x in part]
        print(delay,hz,len(part),min(n),median(n),median(ages),p95(ages),max(ages),[sum(x[k] for x in part) for k in ('stable','review','unknown')], [sum(r['stale'] for r in scores if r['hz']==hz and r['delay_ms']==delay and r['ttl']==ttl) for ttl in (500,800,1000)])
for gap in sorted(set(x['gap'] for x in handoffs)):
    for hz in (5,2):
        rows=[x for x in handoffs if x['gap']==gap and x['hz']==hz and x['ack_delay']==3000]
        print(gap,hz,len(rows),median(x['before'] for x in rows),median(x['after'] for x in rows))

save('continuity-compare.csv',[dict(delay=d,reference5=a,observed2=b,n=n) for (d,a,b),n in sorted(comparisons.items())])
for d in (4386,5931):
    for hz in (5,2):
        group=[x for x in windows if x['delay']==d and x['hz']==hz]
        print(d,hz,'interrupted',sum(x['gap_flag'] for x in group),'all stable',sum(x['stable'] for x in group if not x['gap_flag']))
    assert sum(n for (delay,a,b),n in comparisons.items() if d==delay)==sum(x['stable']+x['review']+x['unknown'] for x in group)
