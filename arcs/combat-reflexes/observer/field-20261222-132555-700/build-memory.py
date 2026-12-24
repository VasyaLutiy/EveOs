from pathlib import Path
import csv,json,statistics as s
base=Path(__file__).resolve().parent
def read(name):
 with (base/name).open(encoding='utf-8-sig') as f:return list(csv.DictReader(f))
frames={int(r['slot']):round(float(r['start_ms'])+float(r['capture_ms'])) for r in read('samples.csv')}
assert len(frames)==298 and all((base/f'ov-{i:03}.png').exists() for i in frames)
audit={(int(r['slot']),int(r['track'])):r for r in read('verification.csv')}
tracks={}
seen=set()
for r in read('motion.csv'):
 i=int(r['slot']);k=int(r['track']);row=int(r['row'])
 assert i in frames and (i,row) not in seen
 seen.add((i,row))
 a=audit[i,k]
 t=tracks.setdefault(k,dict(name=r['name_ocr'],kind=r['type_ocr'],points={}))
 assert i not in t['points']
 t['points'][i]=[row,*[float(r[key]) if r[key] else None for key in ('distance_m','velocity','radial','transversal','angular','size_m')],float(a['reference_corr']),int(a['best_other']),float(a['other_corr'])]
assert len(seen)==len(audit)==4592
with (base/'histories.csv').open('w',encoding='utf-8-sig',newline='') as f:
 w=csv.writer(f);w.writerow(['track','first','last','frames','duration_s','shifts','missing_slots','distance_count','radial_count','min_corr','similar_rows'])
 for k,t in tracks.items():
  p=t['points']; indices=sorted(p); lo,hi=indices[0],indices[-1]
  t.update(lo=lo,hi=hi,n=len(p),shifts=[i for i in indices if i-1 in p and p[i][0]!=p[i-1][0]])
  w.writerow([k,lo,hi,len(p),(frames[hi]-frames[lo])/1000,len(t['shifts']),hi-lo+1-len(p),sum(a[1]!=None for a in p.values()),sum(a[3]!=None for a in p.values()),min(a[7] for a in p.values()),sum(a[9]>.8 for a in p.values())])
assert sum(len(t['shifts']) for t in tracks.values())==282
data=json.dumps([frames,tracks],ensure_ascii=False,separators=(',',':')).replace('<',r'\u003c')
html=(base/'memory.in.html').read_text(encoding='utf-8-sig').replace('/*DATA*/',data)
(base/'memory.html').write_text(html,encoding='utf-8')
