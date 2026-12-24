import csv,collections,statistics as st,math
from pathlib import Path
def read(f):return list(csv.DictReader(open(f,encoding='utf-8-sig')))
a=read('samples.csv')
assert {int(p.stem[3:]) for p in Path().glob('ov-*.png')}=={int(r['slot']) for r in a}
t={int(r['slot']):(float(r['start_ms'])+float(r['capture_ms']))/1000 for r in a}
def stats(v):
 v=sorted(v);return [len(v),round(st.median(v),2),round(v[math.ceil(.95*len(v))-1],2),round(max(v),2)]
for k in ['capture_ms','analysis_ms','latency_ms']:print(k,stats(float(r[k]) for r in a))
for k in ['shield','drone']:print(k,collections.Counter(r[k] for r in a).most_common(4))
print('intervals',stats((y-x)*1000 for x,y in zip(list(t.values()),list(t.values())[1:])))
r=read('motion.csv')
print('tracks',sorted([(int(x['observations']),x['track'],x['shifts']) for x in read('track-index.csv')],reverse=True)[:6])
print('slot0',[(x['distance_m'],x['size_m'],x['velocity'],x['radial'],x['transversal'],x['angular']) for x in r if x['slot']=='0'])
