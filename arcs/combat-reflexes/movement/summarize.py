"""Summarize saved HUD snapshots without counting repeated reads as new samples."""
from pathlib import Path
from datetime import datetime
import csv,json,statistics,math,sys
base=Path(__file__).resolve().parent
path=Path(sys.argv[1]) if len(sys.argv)>1 else base.parents[2]/'belt-passive-20261222-191528.jsonl'
unique={}
for line in path.read_text(encoding='utf-8-sig').splitlines():
    r=json.loads(line)
    if r['kind']!='hud':continue
    x=r['value']
    if x['status']!='fresh' or not x.get('observedUtc'):continue
    unique.setdefault(x['observedUtc'],dict(observed=x['observedUtc'],received=r['utc'],age_ms=x['ageMs'],
        **{k:v for k,v in x['value'].items() if k!='changes'}))
rows=list(unique.values())
if len(rows)<2:raise SystemExit('insufficient observations')
with (base/(path.stem+'.csv')).open('w',newline='') as f:
    w=csv.DictWriter(f,fieldnames=list(rows[0]))
    w.writeheader();w.writerows(rows)
t=[datetime.fromisoformat(k.rstrip('Z')) for k in unique]
dt=[(b-a).total_seconds()*1000 for a,b in zip(t,t[1:])]
print(len(rows),t[0],t[-1],(len(t)-1)/(t[-1]-t[0]).total_seconds())
print('median, p95, max',statistics.median(dt),sorted(dt)[math.ceil(.95*len(dt))-1],max(dt))
for field in ['shieldPct','hullPct','armorPct','capacitorPct']:
    print(field,sorted(set(r[field] for r in rows if r[field]!=None)))
