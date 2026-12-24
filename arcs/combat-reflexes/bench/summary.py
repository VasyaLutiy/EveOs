from pathlib import Path
from statistics import median
from math import ceil
import csv
base=Path(__file__).resolve().parent
def read(path):
    with (base/path).open(encoding='utf-8-sig') as f:
        return list(csv.DictReader(f))
def stats(values):
    v=sorted(values)
    return [len(v),round(median(v),2),round(v[ceil(.95*len(v))-1],2),round(v[-1],2)]
with (base/'summary.csv').open('w',newline='') as f:
    w=csv.writer(f)
    w.writerow(['source','metric_ms','n','median','p95','max'])
    for name in ['saana','bahromab']:
        rows=read('../'+name+'.csv')
        v=[float(r['capture_ms']) for r in rows if r['tool']=='screenshot' and r['status']=='observed' and r['capture_ms']]
        w.writerow([name,'capture',*stats(v)])
    for name in ['times','positive','compact']:
        rows=read(name+'.csv')
        assert len(rows)==40
        for k in ['hud','drone','overview','scan','total']:
            w.writerow([name,k,*stats([float(r[k]) for r in rows])])
        w.writerow([name,'hud+overview',*stats([float(r['hud'])+float(r['overview']) for r in rows])])
