import csv,collections
from pathlib import Path
a=list(csv.DictReader(open('samples.csv')))
assert len(a)==300 and all(Path('ov-%03d.png'%i).exists() and int(r['slot'])==i for i,r in enumerate(a))
t=[(float(r['start_ms'])+float(r['capture_ms']))/1000 for r in a]
g=collections.defaultdict(list)
for r in csv.DictReader(open('matches.csv')):
 g[r['track']].append((int(r['slot']),int(r['row'])))
with open('tracks.csv','w',newline='') as f:
 w=csv.writer(f)
 w.writerow(['track','first','last','frames','shifts'])
 for k,v in g.items():
  assert len(set(n for n,x in v))==len(v)
  w.writerow([k,v[0][0],v[-1][0],len(v),sum(m==n+1 and x!=y for (n,x),(m,y) in zip(v,v[1:]))])
speed=(9028-15000)/(t[175]-t[165])
print(speed)
for i,real in [(180,7340),(190,7997),(200,9575)]:
 dt=t[i]-t[175]
 pred=9028+speed*dt
 print(i,round(dt,3),round(pred),real)
