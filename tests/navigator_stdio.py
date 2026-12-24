"""Run after cmd_runners/build/build-navigator.cmd. Uses disposable fixture profiles only."""
from atlas_cases import exercise
from celestial_cases import exercise_sky
import datetime
import json
import os
from pathlib import Path
import subprocess
import sqlite3
import time
import uuid

exe = Path(__file__).resolve().parents[1] / 'bin/navigator-1.3.0/EveOS.Navigator.exe'
profile = 'test-' + uuid.uuid4().hex
db = Path(os.environ['LOCALAPPDATA']) / 'EveOS/Navigator' / (profile + '.sqlite')

def rpc(method, params):
    request = dict(jsonrpc='2.0', id=1, method=method, params=params)
    print(json.dumps(request), file=process.stdin, flush=True)
    reply = json.loads(process.stdout.readline())
    assert reply['id'] == 1
    return reply['result']

def tool(**args):
    result = rpc('tools/call', dict(name='wormhole_chain', arguments=args))
    assert not result.get('isError'), result
    assert len(result['content'][0]['text'].splitlines()) <= 6
    return result['structuredContent']

def start(name):
    global process
    process = subprocess.Popen([exe, name], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                               stderr=subprocess.PIPE, encoding='utf8')
    rpc('initialize', dict(protocolVersion='2025-06-18', capabilities={}))
    assert {'wormhole_chain', 'navigator', 'atlas', 'celestial'} == {t['name'] for t in rpc('tools/list', {})['tools']}

def stop():
    process.stdin.close()
    assert process.wait(timeout=5) == 0
    assert not process.stderr.read()

obs = dict(action='observe', observationId='flight-test', evidence='traversal',
           observedAt=datetime.datetime.now(datetime.UTC).strftime('%Y-%m-%dT%H:%M:%SZ'),
           to=dict(system='Shihuken', signature='BBB-002', bookmarkRef='Тест'),
           **{'from': dict(system='J152433', signature='AAA-001', bookmarkRef='Выход')})
start(profile)
edge = tool(**obs)['edgeId']
stop()
# Recreate a pre-Atlas database on the disposable profile with its existing WH journal.
with sqlite3.connect(db) as conn:
    before = conn.execute("select id,data from log").fetchall()
    assert before and conn.execute("select count(*) from atlas_events").fetchone()[0] == 0
    conn.execute("drop table atlas_events")
conn.close()
start(profile)
assert tool(**obs)['edgeId'] == edge
rows = tool(action='inspect', system='J152433')['edges']
assert len(rows) == 1 and rows[0]['to']['bookmarkRef'] == 'Тест'
assert tool(action='route', system='J152433', target='Jita', maxGateHops=4)['routes'][0]['gatesToJita'] == 4
stop()
with sqlite3.connect(db) as conn:
    assert before == conn.execute("select id,data from log").fetchall()
    assert conn.execute("select count(*) from atlas_events").fetchone()[0] == 0
conn.close()
db.unlink()
print('MCP restart, Unicode, idempotency and Jita OK')
start(profile)
data = tool(action='inspect', system='J152433')
assert data['system']['systemId'] == 31000421 and data['system']['class'] == 'c2'
assert len(data['expectedStatics']) == 2
times = []
for i in range(100):
    t = time.perf_counter()
    tool(action='inspect', system='J152433')
    times.append((time.perf_counter()-t)*1000)
print('edges', len(data['edges']), 'warm n=100 p50=%.2f p95=%.2f max=%.2f ms' %
      (sorted(times)[49], sorted(times)[94], max(times)))
for target in ('ns', 'Jita', 'c3'):
    print(target, tool(action='route', system='J152433', target=target)['status'])
exercise(rpc, lambda: (stop(), start(profile)))
stop()
db.unlink()
start(profile)
try:
    exercise_sky(rpc)
finally:
    stop()
    db.unlink()
