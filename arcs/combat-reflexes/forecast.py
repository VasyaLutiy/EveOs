"""Single-frame replay. Inputs hand-read from archived Overview, metres and signed m/s."""
import csv
from pathlib import Path
from statistics import median
root = Path(__file__).resolve().parent
# Each row stands alone. No cross-frame target identity assumed.
cases = [
    ('II-1',49,229,24000,-728,23000,-723),
    ('II-1',50,234,19000,-1346,18000,-1376),
    ('II-1',52,248,9704,-281,9531,43),
    ('II-1',53,253,10000,-53,9796,-25),
    ('II-1',54,258,9620,0,9632,-15),
    ('IV-2',84,354,21000,0,20000,0),
    ('IV-2',86,362,19000,-185,20000,-185),
    ('IV-2',87,367,19000,-207,20000,-207),
    ('IV-2',89,377,7146,-1300,6445,-1144),
    ('IV-2',90,382,6366,-114,6484,-111),
    ('V-1',110,450,35000,-1827,37000,-1961),
    ('V-1',111,455,21000,-473,23000,-2133),
    ('V-1',114,466,11000,-778,7941,-814),
    ('V-1',116,472,7613,-619,4944,-307),
    ('V-1',117,477,6067,-596,4339,-104)]
def forecast(frame, seconds):
    _,_,_,d,v,r,w=frame
    return min(d+v*seconds,r+w*seconds)
def eta(frame, limit):
    _,_,_,d,v,r,w=frame
    return min(0 if x<=limit else (x-limit)/(-y) if y<0 else float('inf')
               for x,y in [(d,v),(r,w)])
def run():
    with (root/'saana.csv').open() as f:
        times={int(r['n']):float(r['finish']) for r in csv.DictReader(f)}
    results=[]
    for a,b in zip(cases,cases[1:]):
        if a[0]!=b[0]: continue
        dt=times[b[1]]-times[a[1]]
        now=forecast(a,0)
        obs=forecast(b,0)
        pred=forecast(a,dt)
        results.append(dict(belt=a[0],source=a[1],image=a[2],target=b[1],seconds=round(dt,3),
            now_m=now,eta_10_s=round(eta(a,10000),2),eta_15_s=round(eta(a,15000),2),
            signed_projection_m=round(pred),observed_m=obs,invalid=pred<0,
            error_m=round(abs(pred-obs)) if pred>=0 else None,static_error_m=abs(now-obs)))
    with (root/'forecast.csv').open('w',newline='') as f:
        w=csv.DictWriter(f,fieldnames=results[0])
        w.writeheader()
        w.writerows(results)
    for group in [results[:8],results[8:],results]:
        valid=[x for x in group if not x['invalid']]
        print(len(group),len(valid),sum(x['error_m']<x['static_error_m'] for x in valid),
              [median(x[k] for x in valid) for k in ('error_m','static_error_m')])
if __name__=='__main__':
    run()
