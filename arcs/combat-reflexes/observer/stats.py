from pathlib import Path
import csv,math,statistics as s
from collections import Counter
root=Path(__file__).parent
truth={Path(a[0]).stem:[a[1]+'/'+a[2],a[3]+'/'+a[4]] for a in csv.reader((root/'../vision/labels.csv').open()) if a[0].startswith('exam/')}
rows=list(csv.DictReader((root/'ticks.csv').open()))
def stats(v):
 v=sorted(v)
 return round(s.median(v),2),round(v[math.ceil(len(v)*.95)-1],2),round(max(v),2)
with (root/'summary.csv').open('w',newline='') as f:
 w=csv.writer(f)
 w.writerow(['native','hz','slots','done','late','skip','on_time_hz','shield_ok','drone_ok','one_or_more_correct','both_correct','wrong_pairs','wrong_fields','timely_hud_drone_one','p50_analysis','p95_analysis','max_analysis','p50_latency','p95_latency','max_latency','median_hud','median_ov','median_drone'])
 for mode in ('False','True'):
  for hz in (5,10):
   group=[r for r in rows if r['native']==mode and int(r['hz'])==hz]
   assert [int(r['slot']) for r in group]==list(range(15*hz))
   done=[r for r in group if r['status']!='skip']
   flags=Counter()
   for r in done:
    hud=r['shield']=='100'
    drone=r['drone']=='6/4'
    good=bad=wrong=0
    for a,b in zip(r['targets'].split(),truth[r['id']],strict=True):
     good+=a==b
     bad+=a!=b and '' not in a.split('/')
     wrong+=sum(x!=y for x,y in zip(a.split('/'),b.split('/')) if x)
    flags.update(dict(hud=hud,drone=drone,one=good>0,both=good==2,bad=bad,wrong=wrong,useful=hud and drone and good>0 and not wrong and r['status']=='ok'))
   late=sum(r['status']=='late' for r in done)
   line=[mode,hz,len(group),len(done),late,len(group)-len(done),round((len(done)-late)/15,2),*[flags[k] for k in ('hud','drone','one','both','bad','wrong','useful')]]
   for key in ('analysis','latency'):line.extend(stats(float(r[key]) for r in done))
   line.extend(round(s.median(float(r[k]) for r in done),2) for k in ('hud_ms','ov_ms','drone_ms'))
   w.writerow(line)
   print(line)
   print(Counter((r['id'],r['targets'],r['drone']) for r in done))
