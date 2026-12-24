"""Offline range forecasts for the Targets station recording."""
import csv
from pathlib import Path
from statistics import median,mean
from math import ceil

root=Path(__file__).resolve().parent
def read(file):
    with (root/file).open(encoding='utf-8-sig') as f:
        yield from csv.DictReader(f)

time={int(r['slot']):(float(r['start_ms'])+float(r['capture_ms']))/1000 for r in read('samples.csv')}
tracks={}
for r in read('motion.csv'):
    if r['distance_m'] and r['radial']:
        d,v=int(r['distance_m']),int(r['radial'])
        if 10000<=d<=100000 and abs(v)<=500:
            tracks.setdefault(int(r['track']),{})[int(r['slot'])]=(d,v)

def forecast(points,i,h):
    # Carry earlier readings forward to now by trapezoidal integration.
    j=i
    offset=0
    estimates=[points[i][0]]
    speeds=[]
    while j-1 in points and time[i]-time[j-1]<=5:
        a,b=points[j-1][1],points[j][1]
        offset+=(a+b)*(time[j]-time[j-1])/2
        if time[i]-time[j]<=1:
            speeds.append(b)
        j-=1
        estimates.append(points[j][0]+offset)
    if time[i]-time[j]<2:
        return
    d,v=points[i]
    return d,d+h*v,median(estimates)+h*median(speeds)

def test(h):
    for k,p in tracks.items():
        for i in sorted(p):
            pred=forecast(p,i,h)
            if pred is None: continue
            j=min(time,key=lambda x:abs(time[x]-time[i]-h))
            dt=time[j]-time[i]
            if abs(dt-h)>.15 or any(x not in p for x in range(i+1,j+1)):continue
            yield k,i,j,h,round(dt,4),p[i][1],p[j][0],*pred

rows=[r for h in (1,3,5,10) for r in test(h)]
with (root/'predictions.csv').open('w',newline='',encoding='utf-8') as f:
    w=csv.writer(f)
    w.writerow('track slot target_slot horizon_s elapsed_s radial actual_m hold_m frame_m history_m'.split())
    w.writerows(rows)
for group,include in [('all',lambda r:True),('fast',lambda r:abs(r[5])>=100),('14',lambda r:r[0]==14),('without14',lambda r:r[0]!=14)]:
    for h in (1,3,5,10):
        part=[r for r in rows if r[3]==h and include(r)]
        print(group,h,len(part),len(set(r[0] for r in part)),end=' ')
        for col in (7,8,9):
            err=sorted(abs(r[6]-r[col]) for r in part)
            hit=mean(round(r[col]/1000)*1000==r[6] for r in part)
            print('%.1f/%d/%.1f%%'%(mean(err),err[ceil(.95*len(err))-1],100*hit),end=' ')
        print()

from collections import Counter
common={key for key,n in Counter(r[:2] for r in rows).items() if n==4}
for h in (1,3,5,10):
    part=[r for r in rows if r[3]==h and r[:2] in common]
    print('paired',h,len(part),[round(mean(abs(r[6]-r[c]) for r in part)) for c in (7,8,9)])
    print('worst',max(part,key=lambda r:abs(r[6]-r[9])))
for k,i,j,h,dt,v,d,*pred in rows:
    assert abs(dt-h)<=.15 and d%1000==0
    assert forecast({x:y for x,y in tracks[k].items() if x<=i},i,h)==tuple(pred)
