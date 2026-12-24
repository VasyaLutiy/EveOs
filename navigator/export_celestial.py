"""Build a seekable local geometry catalogue from the same CCP JSONL snapshot as Navigator."""
import gzip
import json
import sys
import zipfile
from collections import defaultdict
from pathlib import Path

base = Path(__file__).parent
archive = zipfile.ZipFile(sys.argv[1])


def rows(table):
    with archive.open(table + ".jsonl") as source:
        for line in source:
            yield json.loads(line)


def roman(n):
    digits = [(10, 'X'), (9, 'IX'), (5, 'V'), (4, 'IV'), (1, 'I')]
    result = ''
    for value, symbol in digits:
        count, n = divmod(n, value)
        result += count * symbol
    return result


meta = next(rows('_sde'))
if meta['buildNumber'] != 3857798:
    raise ValueError('SDE build does not match Navigator')
systems = {r['_key']: (r['name']['en'], r['constellationID']) for r in rows('mapSolarSystems')}
groups = {r['_key']: r['name']['en'] for r in rows('mapConstellations')}
owners = {r['_key']: r['name']['en'] for r in rows('npcCorporations') if 'name' in r}
operations = {r['_key']: r['operationName']['en'] for r in rows('stationOperations') if 'operationName' in r}
blocks = defaultdict(bytearray)
names = {}
for table, kind in [('mapStars', 'star'), ('mapPlanets', 'planet'), ('mapMoons', 'moon'),
                    ('mapAsteroidBelts', 'belt'), ('mapStargates', 'gate'), ('npcStations', 'station')]:
    for row in rows(table):
        system = row['solarSystemID']
        key = row['_key']
        name = systems[system][0]
        if kind == 'star':
            name += ' - Star'
            pos = [0, 0, 0]
        else:
            pos = [row['position'][axis] for axis in 'xyz']
            if kind == 'gate':
                name = 'Stargate (' + systems[row['destination']['solarSystemID']][0] + ')'
            elif kind == 'station':
                name = names[row['orbitID']] + ' - ' + owners[row['ownerID']]
                if row['useOperationName']:
                    name += ' ' + operations[row['operationID']]
            else:
                name += ' ' + roman(row['celestialIndex'])
                if kind in ('moon', 'belt'):
                    name += (' - Moon ' if kind == 'moon' else ' - Asteroid Belt ') + str(row['orbitIndex'])
        if kind in ('moon', 'planet', 'star'):
            names[key] = name
        assert not any(c in name for c in '\t\r\n')
        blocks[system].extend(('\t'.join(map(str, [key, kind, name, *pos])) + '\n').encode())

prefix = base / '3857798.celestial'
with prefix.with_suffix('.celestial.gz').open('wb') as data, \
        prefix.with_suffix('.celestial.tsv').open('w', encoding='utf8', newline='\n') as index:
    print(meta['buildNumber'], meta['releaseDate'], sep='\t', file=index)
    for sid, (_, cid) in sorted(systems.items()):
        payload = gzip.compress(bytes(blocks[sid]), compresslevel=4, mtime=0)
        print(sid, groups[cid], data.tell(), len(payload), sep='\t', file=index)
        data.write(payload)
print(len(systems), 'systems,', sum(block.count(b'\n') for block in blocks.values()), 'objects')
