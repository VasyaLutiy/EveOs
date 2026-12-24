"""Offline only. Drive the C# controller over stdin and verify every result."""
import csv, json, subprocess
from collections import Counter
from pathlib import Path

here = Path(__file__).resolve().parent
archive = here.parent/'observer/field-20261222-132555-700'
exe = here.parents[2]/'bin/EveOS.MovementBench.exe'

def read(path):
    with path.open(encoding='utf-8-sig') as f:
        yield from csv.DictReader(f)

def order(run, target, keys='WE'):
    return dict(op='start', ms=0, run=run, ship='317', revision=1, selection=1,
                target=target, allowed=keys, min=18000, max=30000, orbit=20000,
                keep=50000, margin=1500, horizonMs=1500, ttlMs=65000)

def frame(o,ms,captured,d,v,mode,validation='shadow_match'):
    return dict(op='frame',ms=ms,captured=captured,run=o['run'],ship=o['ship'],
                revision=o['revision'],selection=o['selection'],target=o['target'],
                distance=d,radial=v,mode=mode,modeTarget=o['target'],modeRange={'W':20000,'E':50000}.get(mode),validation=validation,
                mouseBusy=False,authority=True,focusSafe=True)

def check(name,events,keys):
    stream=''.join(json.dumps(x)+'\n' for x in events)
    output=subprocess.run([exe],input=stream,text=True,check=True,capture_output=True).stdout
    results=[json.loads(line) for line in output.splitlines()]
    assert len(results)==len(events) and all(r['shadow'] for r in results)
    issued=''.join(r['key'] or '' for r in results)
    assert issued==keys,(name,issued,Counter(r['reason'] for r in results))
    print(name,len(events),issued or '-',dict(Counter(r['reason'] for r in results)))
    if name=='synthetic':
        (here/'example.jsonl').write_text(stream,encoding='ascii')
        (here/'example-results.jsonl').write_text(output,encoding='ascii')
    return results

# Synthetic 10 Hz. The test fixture, not the controller, supplies confirmations.
o=order('scripted','NPC-A')
events=[o]
for i in range(1,34):
    ms=100*i
    d,v=(20500,-1600) if i<=11 else ((20500,400) if i<=22 else (20000,-1400))
    mode='none' if i<=2 else ('E' if i<=12 or i>23 else 'W')
    events.append(frame(o,ms,ms-80,d,v,mode))
events.extend([dict(op='revoke'), frame(o,3400,3320,17000,0,'E')])
result=check('synthetic',events,'EWE')
assert result[-1]['state']=='stopped'
assert sum(r['reason']=='confirmed' for r in result)==3

# The station recording does not contain a Selected Item crop or HUD mode.
samples=list(read(archive/'samples.csv'))
measurements={(int(r['track']),int(r['slot'])):r for r in read(archive/'motion.csv')}
summary=[]
for track in (1,14):
    for scenario in ('unverified','fixture'):
        o=order(scenario+str(track),str(track),'QWE')
        events=[o]
        for s in samples:
            r=measurements[track,int(s['slot'])]
            captured=float(s['start_ms'])+float(s['capture_ms'])
            events.append(frame(o,round(captured+float(s['analysis_ms'])),round(captured),
                                int(r['distance_m']),int(r['radial']),'none',
                                'incomplete' if scenario=='unverified' else 'shadow_match'))
        expected='' if scenario=='unverified' else ('W' if track==1 else 'Q')
        result=check(o['run'],events,expected)
        assert result[-1]['state']=='paused'
        for e,r in zip(events,result):
            if r['reason'] not in ('inactive','await_hud'):
                summary.append(dict(scenario=scenario,track=track,ms=r['ms'],state=r['state'],
                                    reason=r['reason'],distance=e.get('distance'),forecast=r['forecastM'],key=r['key']))
with (here/'station.csv').open('w',newline='') as f:
    w=csv.DictWriter(f,fieldnames=list(summary[0]))
    w.writeheader()
    w.writerows(summary)


# Real event timings, without inventing Overview samples or selections.
log=here.parents[2]/'bus-20261222-190415-648.jsonl'
if log.exists():
    from datetime import datetime
    records=[json.loads(line)['value'] for line in log.read_text(encoding='utf-8-sig').splitlines()]
    reports=[e for e in records if e.get('missionId')=='belt-we-02' and e['type']=='pilot.report']
    times=[datetime.fromisoformat(e['publishedUtc'].rstrip('Z')) for e in reports]
    gaps=[round((b-a).total_seconds()*1000) for a,b in zip(times,times[1:])]
    print('belt reports, gaps ms',gaps)
    assert reports and min(gaps)>500
    check('belt-no-source',[order('belt','Upholder'),dict(op='tick',ms=501)],'')
