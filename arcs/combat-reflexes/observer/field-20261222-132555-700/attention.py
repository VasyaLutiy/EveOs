"""Offline attention replay. Inputs from rates.py and motion.csv."""
from pathlib import Path
import csv, json, os
from collections import defaultdict, Counter
from statistics import mean, median
from math import ceil
os.chdir(Path(__file__).resolve().parent)

def read(path):
    with open(path,encoding='utf-8-sig') as f:
        yield from csv.DictReader(f)

def save(path,records):
    with open(path,'w',newline='') as f:
        w=csv.DictWriter(f,fieldnames=records[0])
        w.writeheader()
        w.writerows(records)

time={int(r['slot']):round(float(r['start_ms'])+float(r['capture_ms'])) for r in read('samples.csv')}
origin=time[0]
data={(int(r['slot']),int(r['row'])):(int(r['track']),int(r['distance_m'] or 0),int(r['radial']) if r['radial'] else None) for r in read('motion.csv')}
runs=defaultdict(lambda:defaultdict(dict))
for r in read('rate-links.csv'):
    p,a,l,i,row,b=map(int,r.values())
    if (p,l) in [(1,5),(50,5)]:
        runs[5 if p==1 else 2,a][i][b]=data[i,row]
assert len(runs)==6

def replay(frames,radius,hz):
    events=[]
    last={}
    zone={}
    previous={}
    for i,frame in sorted(frames.items()):
        def emit(kind,b,pt,near,old=None):
            k,d,v=pt
            events.append(dict(ms=time[i]-origin,slot=i,id=b,reference=k,event=kind,
                               distance=d or None,radial=v,old_radial=old,near=near))
        for b,(j,pt) in list(last.items()):
            if b not in frame and time[i]-time[j]>=1200:
                emit('lost',b,pt,zone.pop(b,None))
                del last[b]
        for b,pt in frame.items():
            k,d,v=pt
            if d:
                prev=zone.get(b)
                zone[b]=d<=radius or (prev is True and d<radius+2000)
                if prev is not None and zone[b]!=prev:
                    emit('enter' if zone[b] else 'exit',b,pt,True)
                elif prev is None and b in last and zone[b]:
                    emit('located',b,pt,True)
            if b not in last and i!=next(iter(frames)):
                emit('new',b,pt,zone.get(b))
            if b in previous:
                _,x,u=previous[b]
                if (i-last[b][0]<=(1 if hz==5 else 3)
                    and 10000<=d<=100000 and 10000<=x<=100000
                    and None not in (u,v) and max(abs(u),abs(v))<=500 and abs(v-u)>=20):
                    emit('radial',b,pt,zone.get(b),u)
            last[b]=(i,pt)
        previous=frame
    return events

def packets(events,wait):
    out=[]
    for e in events:
        if not out or e['ms']>out[-1]['send_ms']:
            out.append(dict(send_ms=e['ms']+wait,events=[]))
        out[-1]['events'].append(e)
    assert [e for p in out for e in p['events']]==events
    return out

def compare(ref,events):
    # One-to-one matching of emitted signals, never used for generating them.
    used=set()
    delays=[]
    for e in events:
        for j,r in reversed(list(enumerate(ref))):
            if j in used or (r['reference'],r['event'])!=(e['reference'],e['event']):continue
            if e['event']=='radial' and (r['radial']-r['old_radial'])*(e['radial']-e['old_radial'])<0:continue
            if abs(e['ms']-r['ms'])<=1000 and (e['ms']>=r['ms'] or e['event']=='lost'):
                used.add(j)
                delays.append(e['ms']-r['ms'])
                break
    return len(delays)

logs=[]
stats=[]
examples=[]
for radius in (25000,30000,40000):
    refs={}
    for (hz,a),frames in sorted(runs.items(),reverse=True):
        stream=replay(frames,radius,hz)
        if radius==30000:
            logs.extend(dict(hz=hz,phase=a,**e) for e in stream)
        if hz==5:assert Counter(e['event'] for e in stream)['radial']==36
        for profile in ('all','motion','zone','arrival'):
            events=[e for e in stream if profile=='all' or
                    (profile=='motion' and e['event']=='radial') or
                    (profile=='zone' and e['near']) or
                    (profile=='arrival' and e['near'] and e['event'] in ('new','enter','located'))]
            if hz==5:refs[profile]=events
            matched=compare(refs[profile],events)
            if hz==5:assert matched==len(events)
            for wait in (0,1000,3000):
                groups=packets(events,wait)
                delays=sorted(p['send_ms']-e['ms'] for p in groups for e in p['events'])
                if radius==30000 and wait==(0 if profile=='arrival' else 1000):
                    examples.extend(dict(hz=hz,phase=a,profile=profile,**p) for p in groups)
                stats.append(dict(radius=radius,hz=hz,phase=a,profile=profile,window_ms=wait,
                    frames=len(frames),signals=len(events),reference=len(refs[profile]),matched=matched,
                    packets=len(groups),mean_wait_ms=round(mean(delays)) if delays else None,
                    max_size=max((len(p['events']) for p in groups),default=0)))
save('attention-events.csv',logs)
save('attention.csv',stats)
Path('attention-packets.jsonl').write_text(''.join(json.dumps(p)+'\n' for p in examples))
for radius in (25000,30000,40000):
    for hz in (5,2):
        for profile in ('all','motion','zone','arrival'):
            if radius!=30000 and profile not in ('zone','arrival'):continue
            part=[r for r in stats if (r['radius'],r['hz'],r['profile'])==(radius,hz,profile)]
            print(radius,hz,profile,*(round(mean(r[c] for r in part),2) for c in ('signals','matched')),
                [mean(r['packets'] for r in part if r['window_ms']==w) for w in (0,1000,3000)],
                [round(mean(r['mean_wait_ms'] for r in part if r['window_ms']==w and r['mean_wait_ms']!=None)) for w in (1000,3000)])
for zone in (False,True):
    print(Counter(e['event'] for e in logs if e['hz']==5 and (not zone or e['near'])))


# Separate the common observation interval from initialisation.
ref={e['reference']:e['ms'] for e in logs if e['hz']==5 and e['near'] and e['event'] in ('enter','new','located')}
late=[]
for (hz,a),frames in runs.items():
    if hz!=2:continue
    first=min(frames)
    hits={e['reference']:e['ms'] for e in logs if e['hz']==hz and e['phase']==a and e['near'] and e['event'] in ('enter','new','located')}
    print(a,first,[d for k,d,v in frames[first].values() if k==5],set(ref)-set(hits))
    late.extend(hits[k]-t for k,t in ref.items() if t>=1000 and k in hits)
print('after 1s',len(late),median(late),max(late))
