import csv,sys,collections,statistics
from pathlib import Path
d=Path(__file__).parent/Path(sys.argv[1]).name
def get(name):
 with (d/name).open(encoding='utf-8-sig') as stream:return list(csv.DictReader(stream))
rows=get('motion.csv')
ticks=get('samples.csv')
fields=['distance_m','name_ocr','type_ocr','size_m','velocity','radial','transversal','angular']
tracks=collections.defaultdict(list)
for r in rows: tracks[r['track']].append(r)
def shifts(a):
 return sum(int(y['slot'])==int(x['slot'])+1 and y['row']!=x['row'] for x,y in zip(a,a[1:]))
with (d/'track-index.csv').open('w',newline='',encoding='utf8') as stream:
 w=csv.writer(stream)
 w.writerow(['track','first','last','observations','shifts','name_ocr','type_ocr'])
 for k,v in tracks.items():
  w.writerow([k,v[0]['slot'],v[-1]['slot'],len(v),shifts(v),v[0]['name_ocr'],v[0]['type_ocr']])
print('frames, on-time, observed frames, rows, tracks, shifts',len(ticks),sum(float(r['latency_ms'])<=200 for r in ticks),len(set(r['slot'] for r in rows)),len(rows),len(tracks),sum(map(shifts,tracks.values())))
print({f:sum(bool(r[f]) for r in rows) for f in fields})
print('complete numeric',sum(all(r[f] for f in fields if not f.endswith('ocr')) for r in rows))
print('pair',sum(bool(r['distance_m'] and r['radial']) for r in rows))
