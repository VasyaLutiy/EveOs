"""Timed archive playback. Only the observer thread consumes replay frames."""
import csv,threading,time
from pathlib import Path
base=Path(__file__).resolve().parent
archive=base/'observer/field-20261222-132555-700'
def read(name):
    with (archive/name).open(encoding='utf-8-sig') as f:return list(csv.DictReader(f))
frames={}
for x in read('motion.csv'):
    if x['track']=='14':frames[int(x['slot'])]=(int(x['distance_m']),int(x['radial']))
schedule=[]
for r in read('samples.csv'):
    capture=float(r['start_ms'])+float(r['capture_ms'])
    schedule.append((capture+float(r['analysis_ms']),capture,int(r['slot'])))
origin=schedule[0][0]
lock=threading.Lock()
finished=threading.Event()
begun=threading.Event()
history=[]
phase='thinking'
clock=lambda:(time.monotonic()-start)*1000
def worker():
    for ready,capture,i in schedule:
        if finished.wait(max(0,(ready-origin-clock())/1000)):return
        with lock:
            if finished.is_set():return
            history.append((round(clock(),2),phase,i,*frames[i],round(clock()-capture+origin,2)))
            begun.set()
def ack(run):
    global phase
    with lock:
        if run=='current' and phase=='waiting':
            phase='released'
            finished.set()
def until(target):
    time.sleep(max(0,(target-clock())/1000))
start=time.monotonic()
thread=threading.Thread(target=worker,daemon=True)
thread.start()
assert begun.wait(1)
zero=history[0][0]
until(zero+4386)
with lock:
    first,last=history[0],history[-1]
    print('review',round(clock()-zero,1),'age',round(last[5]+clock()-last[0],1),len(history)-1,first,last,flush=True)
    assert first[3]-last[3]>=1000
    phase='closing'
until(zero+4386+7586)
with lock:phase='waiting'
ack('stale')
assert not finished.is_set()
until(zero+4386+7586+3000)
ack('current')
thread.join(1)
assert not thread.is_alive()
for name in ('thinking','closing','waiting'):
    subset=[r for r in history if r[1]==name]
    assert subset
    print(name,len(subset),subset[-1])
with (base/'continuity-timed.csv').open('w',newline='') as f:
    w=csv.writer(f)
    w.writerow(['elapsed_ms','phase','slot','distance_m','radial','age_ms'])
    w.writerows(history)
