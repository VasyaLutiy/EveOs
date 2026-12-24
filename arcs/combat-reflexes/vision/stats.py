import csv,statistics as s, math
from pathlib import Path
def read(name):
 with (Path(__file__).parent/name).open() as f:return list(csv.DictReader(f))
def stats(x):
 x=sorted(x)
 return len(x),round(s.median(x),3),x[math.ceil(.95*len(x))-1],x[-1]
r=read('scale.csv')
assert len(r)==30
for k in list(r[0])[1:]:print(k,stats(float(x[k]) for x in r))
print('paired savings',stats(round(float(x['full_ms'])-float(x['region_ms']),3) for x in r))
a=read('results.csv')
for group in [a[:30],a[30:],a]:
 for fields in [[('distance','expected_m')],[('radial','expected_mps')],[('distance','expected_m'),('radial','expected_mps')]]:
  accepted=[x for x in group if all(x[k] for k,_ in fields)]
  correct=[x for x in accepted if all(x[k]==x[v] for k,v in fields)]
  print(len(group),len(accepted),len(correct))
