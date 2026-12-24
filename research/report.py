"""Offline EveOS Research. Standard library only; aggregate locally, discard payloads."""
import argparse
import base64
from collections import Counter, defaultdict
import datetime as dt
import hashlib
import json
import math
import os
from pathlib import Path
import re
import sqlite3

ROOT = Path(__file__).resolve().parents[1]
HOME = Path.home()
LOCAL = Path(os.environ.get("LOCALAPPDATA", HOME)) / "EveOS"
ZONE = dt.timezone(dt.timedelta(hours=3))
TOKENS = ('total_tokens','input_tokens','cached_input_tokens','output_tokens','reasoning_output_tokens')

def local_settings():
    path = ROOT / '.local' / 'sessions.json'
    return json.loads(path.read_text(encoding='utf-8-sig')) if path.exists() else {}

def local(s):
    return dt.datetime.fromisoformat(s.replace('Z','+00:00')).astimezone(ZONE).replace(tzinfo=None)

def percentile(xs, p):
    return round(sorted(xs)[math.ceil(len(xs)*p)-1],2) if xs else None

def active(times, minutes):
    return round(sum(t-s for s,t in zip(times,times[1:]) if 0 <= t-s <= minutes*60),2)

def latency(rows):
    ms=[r['serverMs'] for r in rows if isinstance(r.get('serverMs'),(int,float))]
    return dict(calls=len(rows),p50=percentile(ms,.5),p95=percentile(ms,.95),
                imageBytes=sum(r.get('imageBytes',0) for r in rows),
                pixels=sum(r.get('pixels',0) for r in rows),
                inputs=sum(r.get('inputEvents',0) for r in rows),
                actions=sum(bool(r.get('inputAttempts')) for r in rows),
                rejected=sum(r.get('status')=='rejected' for r in rows),
                unconfirmed=sum(r.get('status')=='unconfirmed' for r in rows))

class Research:
    def __init__(self, start, end, offset=3):
        self.start=start
        self.end=end
        self.offset=offset
        self.hours=defaultdict(Counter)
        self.times=defaultdict(list)
        self.images=defaultdict(set)
        self.diag=defaultdict(list)
        self.notes=Counter()
        self.trips=[]
        self.first_mouse=None
        self.phases=[Counter(),Counter()]
        self.first_call=None
        self.game_days=set()
        self.daykeys=[(start+dt.timedelta(days=i)).isoformat() for i in range((end-start).days+1)]

    def bucket(self,t):
        t=t+dt.timedelta(hours=self.offset-3)
        if self.start<=t.date()<=self.end:
            return t.isoformat()[:13]
        return None

    def codex(self,file):
        last=None
        # Fixed EOF for a running session. Each read holds at most one JSONL record.
        with file.open('rb') as f:
            end=os.fstat(f.fileno()).st_size
            while f.tell()<end:
                line=f.readline(end-f.tell())
                prefix=line[:250]
                usage=b'"type":"token_count"' in prefix
                if not usage and b'"type":"response_item"' not in prefix: continue
                if not usage and b'_call"' not in prefix and b'"type":"input_image"' not in line: continue
                try:
                    obj=json.loads(line)
                    t=local(obj['timestamp'])
                    item=obj['payload']
                except (ValueError,KeyError):
                    self.notes['malformed_session']+=1
                    continue
                k=self.bucket(t)
                if usage:
                    info=item.get('info') or {}
                    cur=info.get('total_token_usage')
                    if not cur: continue
                    if last and cur['total_tokens']==last['total_tokens']:
                        if k:self.hours[k]['duplicateCounters']+=1
                        continue
                    reset=last and cur['total_tokens']<last['total_tokens']
                    delta={x:cur.get(x,0)-(last or {}).get(x,0) for x in TOKENS}
                    if reset or not last and info.get('last_token_usage') and cur['total_tokens']!=info['last_token_usage']['total_tokens']:
                        delta={x:(info.get('last_token_usage') or {}).get(x,0) for x in TOKENS}
                        if k:self.notes['counter_restart']+=1
                    last=cur
                    if not k:continue
                    if any(n<0 for n in delta.values()) or delta['cached_input_tokens']>delta['input_tokens']:
                        self.notes['invalid_delta']+=1
                        continue
                    if delta['total_tokens']!=(info.get('last_token_usage') or {}).get('total_tokens'):self.notes['last_delta_difference']+=1
                    c=self.hours[k]
                    c.update(delta)
                    c['newInput']+=delta['input_tokens']-delta['cached_input_tokens']
                    c['updates']+=1
                    phase=self.phases[int(self.first_mouse is not None)]
                    phase.update(updates=1,newInput=delta['input_tokens']-delta['cached_input_tokens'],output=delta['output_tokens'])
                    self.times[k,'model'].append(t.timestamp())
                    continue
                if item['type'] in ('function_call','custom_tool_call'):
                    if b'mcp__eveos_mouse__' in line and not self.first_mouse:self.first_mouse=t
                    if not k:continue
                    if item.get('name')=='exec':
                        self.hours[k]['exec']+=1
                        self.times[k,'exec'].append(t.timestamp())
                    self.hours[k]['tools']+=1
                    continue
                if not k:continue
                blocks=item.get('output',item.get('content',[]))
                if not isinstance(blocks,list):continue
                found=False
                for part in blocks:
                    if not isinstance(part,dict) or part.get('type')!='input_image':continue
                    c=self.hours[k]
                    if item.get('role')=='user':
                        c['userImages']+=1
                        continue
                    c['images']+=1
                    found=True
                    url=part.get('image_url') or ''
                    if not isinstance(url,str) or ';base64,' not in url:continue
                    try:raw=base64.b64decode(url.split(',',1)[1],validate=True)
                    except ValueError:continue
                    c['encodedImages']+=1
                    c['imageBytes']+=len(raw)
                    digest=hashlib.blake2b(raw,digest_size=16).digest()
                    if digest in self.images[k[:10]]:
                        c['repeatImages']+=1
                        c['repeatBytes']+=len(raw)
                    self.images[k[:10]].add(digest)
                if found:
                    self.hours[k]['imageReplies']+=1
                    self.times[k,'image'].append(t.timestamp())

    def eveos(self,folder):
        seen=set()
        for file in sorted(folder.glob('eveos-*.jsonl')):
            with file.open('rb') as f:
                for row in f:
                    if b'"call.finish"' not in row[:120]:continue
                    try:r=json.loads(row)
                    except ValueError:
                        self.notes['malformed_log']+=1
                        continue
                    if r.get('event')!='call.finish' or r.get('backend')!='win32':continue
                    t=local(r['utc'])
                    k=self.bucket(t)
                    if not k:continue
                    key=r['runId'],r['callId']
                    if key in seen:continue
                    seen.add(key)
                    self.first_call=min(self.first_call or t,t)
                    self.diag[k].append(r)

    def game(self,folder,pilot):
        for f in folder.glob('*.txt'):
            if not re.match(r'\d{8}_',f.name):continue
            if f.name[:8]>(self.end+dt.timedelta(days=1)).strftime('%Y%m%d'):continue
            raw=f.read_bytes()
            text=raw.decode('utf-16' if raw[:2] in (b'\xff\xfe',b'\xfe\xff') else 'utf-8-sig',errors='replace')
            if not re.search(r'(?m)^\s*Listener:\s*'+re.escape(pilot)+r'\s*$',text):continue
            for stamp,msg in re.findall(r'\[ (\d{4}\.\d\d\.\d\d \d\d:\d\d:\d\d) \] \(.*?\) (.*)',text):
                k=self.bucket(dt.datetime.strptime(stamp,'%Y.%m.%d %H:%M:%S')+dt.timedelta(hours=3))
                if not k:continue
                self.game_days.add(k[:10])
                self.hours[k]['events']+=1
                if msg.startswith('Jumping from '):self.hours[k]['jumps']+=1
                if msg.startswith('Undocking from '):self.hours[k]['undocks']+=1

    def atlas(self,path):
        if not path.exists():
            self.notes['no_atlas']=1
            return
        conn=None
        try:
            conn=sqlite3.connect(path.as_uri()+'?mode=ro',uri=True,timeout=1)
            trips={}
            for raw, in conn.execute('select data from atlas_events order by rowid'):
                event=json.loads(raw)
                trip=event.get('trip')
                if trip:trips[trip['expeditionId']]=trip
                k=self.bucket(local(event['at']))
                if k and event['request']['action']=='register':self.hours[k]['bookmarks']+=1
            for raw, in conn.execute('select data from log'):
                obs=json.loads(raw)
                k=self.bucket(local(obs['observedAt']))
                if k:self.hours[k]['whObservations']+=1
            for ident,trip in trips.items():
                start=local(trip['startedAt'])+dt.timedelta(hours=self.offset-3)
                end=trip.get('finishedAt')
                end=local(end)+dt.timedelta(hours=self.offset-3) if end else None
                if start.date()<=self.end and (not end or end.date()>=self.start):
                    self.trips.append(dict(id=ident,start=str(start)[:16],end=str(end)[:16] if end else None,
                                           minutes=round((end-start).total_seconds()/60) if end else None))
        except (sqlite3.Error,KeyError,ValueError):self.notes['atlas_not_readable']=1
        finally:
            if conn:conn.close()

    def aggregate(self,keys):
        c=Counter()
        for k in keys:c.update(self.hours[k])
        for kind in ['model','image','exec']:
            times=sorted(v for k in keys for v in self.times[k,kind])
            for gap in (2,5,10,15):c[kind+str(gap)]=active(times,gap)
        rows=[row for k in keys for row in self.diag[k]]
        api=[r for r in rows if not r['tool'].endswith('_tick')]
        c['diag']=latency(api) if api else None
        c['background']=len(rows)-len(api)
        c['hasGame']=any(k[:10] in self.game_days for k in keys)
        if c['updates']:
            c['cachePct']=round(100*c['cached_input_tokens']/max(1,c['input_tokens']),4)
            for name in ('newInput','output_tokens','total_tokens'):
                c[name+'Avg']=round(c[name]/c['updates'],2)
        return dict(c)

    def result(self):
        keys=[d+'T%02d'%h for d in self.daykeys for h in range(24)]
        groups=defaultdict(list)
        for k in keys:
            for r in self.diag[k]:groups[r['tool']].append(r)
        errors=Counter((r.get('reason') or r['status']) for group in groups.values() for r in group if r['status'] in ('rejected','unconfirmed'))
        return dict(offset=self.offset,days={d:self.aggregate([k for k in keys if k.startswith(d)]) for d in self.daykeys},
            hours={k:self.aggregate([k]) for k in keys},tools={n:latency(v) for n,v in sorted(groups.items(),key=lambda x:-len(x[1]))},
            issues=dict(errors.most_common(12)),trips=self.trips,notes=dict(self.notes),phases=self.phases,
            firstMouse=str(self.first_mouse+dt.timedelta(hours=self.offset-3))[:19] if self.first_mouse else None,
            firstLog=str(self.first_call+dt.timedelta(hours=self.offset-3))[:19] if self.first_call else None)

def main():
    p=argparse.ArgumentParser()
    p.add_argument('start',nargs='?',default='2026-12-18',type=dt.date.fromisoformat)
    p.add_argument('end',nargs='?',default='2026-12-19',type=dt.date.fromisoformat)
    prefs = local_settings()
    p.add_argument('--session',default=prefs.get('pilot', ''))
    p.add_argument('--pilot',default=prefs.get('character', ''))
    p.add_argument('--offset',type=int,default=3,choices=range(-12,15))
    args=p.parse_args()
    if not 0<=(args.end-args.start).days<=30:p.error('Choose 1–31 calendar days')
    if not re.fullmatch('[0-9a-f-]{36}',args.session):p.error('Invalid session ID')
    if not args.pilot:p.error('Configure character in .local/sessions.json or pass --pilot')
    files=list((HOME/'.codex/sessions').rglob('*'+args.session+'.jsonl'))
    if len(files)!=1:p.error('Expected a single matching session log')
    r=Research(args.start,args.end,args.offset)
    r.codex(files[0])
    r.eveos(LOCAL/'Logs')
    r.game(HOME/'Documents/EVE/logs/Gamelogs',args.pilot)
    r.atlas(LOCAL/'Navigator/astra.sqlite')
    data=r.result()
    output=ROOT/'research'/'reports'
    output.mkdir(exist_ok=True)
    base=output/f'EveOS-{args.start}_{args.end}_UTC{args.offset:+}'
    js=json.dumps(data,ensure_ascii=False).replace('<',r'\u003c')
    base.with_suffix('.json').write_text(js,encoding='utf8')
    template=Path(__file__).with_name('report.html').read_text(encoding='utf8')
    base.with_suffix('.html').write_text(template.replace('/*DATA*/null',js),encoding='utf8')
    for day,v in data['days'].items():print(day,v)
    print('MCP',data['tools'])
    print('Issues',data['issues'],'Notes',data['notes'],'Atlas',data['trips'])
    print(base.with_suffix('.html'))

if __name__=='__main__':main()
