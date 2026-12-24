"""Recover REACTION-01 or REACTION-02 from saved decisions, including interrupted trials."""
import argparse
import json
import math
import os
import re
import statistics as st
from pathlib import Path


def evaluate(s):
    h, d, v = s['shield'], s['distance'], s['radial']
    if h is not None and h <= 65:
        choice = 'E'
    elif None in (h, d, v):
        choice = 'unknown'
    else:
        choice = 'E' if d + 3*v <= 2000 else 'hold'
    return choice, choice == 'E' and s['mwd'] == 'inactive'


def check_switches(rows):
    """Reference state follows the readings independently of pilot mistakes."""
    state = 'hold'
    switches, mismatches = [], []
    for row in rows:
        s = row['sample']
        h, d, v = s['shield'], s['distance'], s['radial']
        if h is not None and h <= 65:
            expected = 'E'
        elif None in (h, d, v):
            expected = 'unknown'
        else:
            projected = d + 3*v
            expected = 'E' if projected <= 20000 else 'hold' if projected >= 23000 else state
        correct = row['decision'] == expected and row['mwd'] is False
        if not correct:
            mismatches.append(row['sequence'])
        if expected != 'unknown' and expected != state:
            switches.append(dict(sequence=row['sequence'], expected=expected, actual=row['decision'],
                                 correct=correct, ageMs=row['ageMs']))
            state = expected
    return dict(mismatches=mismatches, expectedSwitches=switches,
                correctSwitches=sum(s['correct'] for s in switches))


def summarize(rows, trial, switches=False):
    if not rows:
        raise ValueError('No saved decisions')
    first = rows[0]
    for i, r in enumerate(rows, 1):
        if r['id'] != trial or r['sequence'] != i or i > first['count'] or r['inputEvents'] != 0:
            raise ValueError(f'Invalid trial, sequence or unexpected input at row {i}')
        if any(r[k] != first[k] for k in ('count', 'mode', 'source', 'boundary')):
            raise ValueError(f'Mixed runs at row {i}')
        if not (0 <= r['responseMs'] <= r['ageMs'] <= r['cycleMs']) or not math.isclose(
                r['cycleMs'], r['prepareMs']+r['deliveryMs']+r['responseMs'], abs_tol=1e-4):
            raise ValueError(f'Inconsistent clock at row {i}')
    seconds = sum(r['cycleMs'] for r in rows)/1000
    decisions = {k: sum(r['decision']==k for r in rows) for k in ('hold','E','unknown','Q','W')}
    result = dict(id=trial, mode=first['mode'], boundary=first['boundary'], answered=len(rows),
                  count=first['count'], seconds=seconds, hz=len(rows)/seconds,
                  usableHz=(len(rows)-decisions['unknown'])/seconds, decisions=decisions,
                  completeTelemetry=sum(r['complete'] for r in rows))
    if switches:
        result.update(check_switches(rows))
    else:
        result['mismatches'] = [r['sequence'] for r in rows
                                if evaluate(r['sample']) != (r['decision'],r['mwd'])]
    for k in ('cycleMs','ageMs','responseMs','prepareMs','deliveryMs'):
        vals = sorted(r[k] for r in rows)
        result[k] = dict(min=vals[0],mean=st.mean(vals),median=st.median(vals),
                         p95=vals[math.ceil(.95*len(vals))-1],max=vals[-1],
                         over10s=sum(v>=10000 for v in vals))
    result['windows10s'] = {}
    for length in (2, 3):
        spans = [sum(row['cycleMs'] for row in rows[i:i+length])
                 for i in range(len(rows)-length+1)]
        result['windows10s'][str(length)] = dict(
            total=len(spans), within=sum(t <= 10000 for t in spans),
            maxMs=max(spans, default=None),
            missedStarts=[i for i,t in enumerate(spans, 1) if t > 10000])
    return result


if __name__ == '__main__':
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument('trial')
    cli.add_argument('--reaction02', action='store_true', help='Check 20/23 km switching with MWD off')
    cli.add_argument('--first', type=int, help='Compare equal-length prefixes of multiple trials')
    args = cli.parse_args()
    trial = args.trial
    if not re.fullmatch('[a-f0-9]{32}', trial):
        cli.error('Expected a 32-character reaction trial ID')
    file = Path(os.environ['LOCALAPPDATA'])/'EveOS'/'Logs'/'Reaction'/(trial+'.jsonl')
    rows = [json.loads(line) for line in file.read_text(encoding='utf-8-sig').splitlines()]
    if args.first is not None:
        if not 1 <= args.first <= len(rows):
            cli.error('Requested prefix must contain 1 to %d recorded answers' % len(rows))
        rows = rows[:args.first]
    print(json.dumps(summarize(rows,trial,args.reaction02),indent=2))
