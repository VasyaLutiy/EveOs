"""Acceptance tests on real CCP landmarks. Only the disposable Atlas profile is modified."""
import itertools
import json
import math


def exercise_sky(rpc):
    def call(action, system='Simbeloud', error=None, **kwargs):
        if action != 'constellation':
            kwargs['system'] = system
        result = rpc('tools/call', dict(name='celestial', arguments=dict(action=action, **kwargs)))
        if error:
            assert result.get('isError') and result['content'][0]['text'] == error, result
            return
        assert not result.get('isError'), result
        data = result['structuredContent']
        assert data == json.loads(result['content'][0]['text'])
        assert data['partial'] == bool(data['missing'])
        return data

    def atlas(action, **args):
        return rpc('tools/call', dict(name='atlas', arguments=dict(action=action, **args)))['structuredContent']

    moon = 'Simbeloud VI – Moon 1'
    station = moon + ' – Freedom Extension Storage'
    belt = 'Simbeloud V - Asteroid Belt 1'
    inspection = call('inspect')
    empty = call('inspect',32000001)
    assert empty['partial'] and 'sde_geometry' in empty['missing'] and 'totals' not in empty
    assert inspection['totals']['belt'] == 3 and 'items' not in inspection
    coords = call('inspect', detail='coordinates', limit=100)['items']
    assert len(coords) == sum(inspection['totals'].values())
    distances = call('inspect', detail='distances', origin=moon, limit=100)['items']
    assert len(distances) == len(coords)-1
    assert call('inspect', detail='distances', offset=1, limit=1)['nextOffset'] == 2
    cone = call('cone', origin=moon, target=belt, angle=5, rangeAU=14.4)
    assert abs(cone['distanceAU']-2.423846455) < 1e-8
    assert math.isclose(math.hypot(*cone['directionXYZ']), 1, abs_tol=1e-9)
    assert cone['directionXYZ'][0] < 0 < cone['directionXYZ'][2]
    assert cone['minimumIsolationAngle'] == cone['widestIsolationAngle'] == 5
    assert cone['otherCount'] == 0 and cone['nearestByAngle'][0]['name'] == 'Simbeloud V'
    assert call('cone', origin=moon, target=belt, angle=15)['items'][0]['name'] == 'Simbeloud V'
    wrong = call('cone', origin=moon, target=belt, rangeAU=2)
    assert not wrong['targetInRange'] and wrong['minimumIsolationAngle'] is None
    st = call('cone', origin=station, target=belt)
    assert st['distanceAU'] != cone['distanceAU']
    print('Simbeloud 5 deg / moon', cone['distanceAU'], 'station', st['distanceAU'], 'planet offset', cone['nearestByAngle'][0]['offAxisDeg'])
    call('cone', origin=belt, target=belt, error='coincident_points')
    call('cone', origin=moon, target=belt, angle=10, error='unsupported_angle')
    call('coverage', origin=moon, rangeAU='14.4', error='invalid_numeric_value')
    call('coverage', origin='Unknown', error='unknown_landmark')
    call('inspect', requestId='write', error='unexpected_field')
    call('constellation', name='No such group', error='unknown_constellation')

    gate = 'Stargate (Mabnen)'
    coverage = call('coverage', 'Hedion', origin=gate, detail='objects', limit=100, kind='belt')
    assert len(coverage['items']) == 12 and sum(b['inside'] for b in coverage['items']) == 7
    assert coverage['covered']['belt'] == 7 and len(coverage['additionalPositions']) == 1
    assert call('coverage', 'Hedion', origin='Mabnen Gate')['covered'] == coverage['covered']
    # Independently prove the minimum for a much smaller radius using the full catalogue.
    xyz = [p['xyzMeters'] for p in coords]
    goals = [p['xyzMeters'] for p in coords if p['kind']=='belt']
    for r in [0.1, 1.3, 14.4]:
        sets = [{i for i,g in enumerate(goals) if math.dist(p,g)<=149597870700*r} for p in xyz]
        optimal = next(n for n in range(1,4) if any(len(set.union(*s))==3 for s in itertools.combinations(sets,n)))
        v = call('vantage', rangeAU=r)
        assert v['minimumProven'] and v['minimumPositions']==optimal
    group = call('constellation', name='Throne Worlds')
    assert any(s['name']=='Simbeloud' and s['belts']==3 for s in group['systems'])
    print('Hedion 7/12. Throne Worlds',len(group['systems']),'systems. Missing:',group['missing'])

    assert atlas('list')['total']==0
    route = dict(origin=moon, destination=belt, ship='Astero')
    prediction = call('safespot', **route)
    assert prediction['partial'] and prediction['optimalSaveMs'] is None and prediction['phases']['cruiseMs']==0
    assert prediction['bookmarkStatus']=='previewOnly' and atlas('list')['total']==0
    assert prediction['timeOrigin']=='confirmedWarpStart'
    a,b=[next(p['xyzMeters'] for p in coords if p['label']==n) for n in (moon.replace('–','-'),belt)]
    for i in range(101):
        point=[x+(y-x)*i/100 for x,y in zip(a,b)]
        assert min(math.dist(point,p) for p in xyz)/149597870700 <= prediction['nearestCelestialAU']+1e-8
    reserved=atlas('register', requestId='fixture-safe',system='Simbeloud',category='SAFE',label='SAFE Simbeloud 01')['bookmarks'][0]
    assert reserved['gameLabel']==prediction['bookmarkName']
    timing = dict(openDelayMs=820,saveDelayMs=130,uncertaintyMs=15,registration='save',fraction=.5,bookmarkId=reserved['bookmarkId'])
    saved=call('safespot',**route,**timing)
    assert not saved['partial'] and not saved['insufficientWarpTime']
    assert saved['optimalSaveMs']+130==saved['targetPassageMs']
    assert saved['saveWindowMs'][0]<=saved['optimalSaveMs']<=saved['saveWindowMs'][1]
    assert saved['bookmarkStatus']=='reserved' and saved['bookmarkName']==reserved['gameLabel']
    t=saved['targetPassageMs']
    opened=call('safespot',**route,**dict(timing,registration='open'),
                calibration=dict(observedDistanceAU=saved['fromOriginAU'],openedMs=t,savedMs=t+600))
    assert opened['optimalOpenMs']+820==t and abs(opened['calibration']['relativeToOpenMs'])<=1
    assert call('safespot',**route,**dict(timing,openDelayMs=45000))['insufficientWarpTime']
    assert call('safespot',**route,**dict(timing,uncertaintyMs=5000))['optimalSaveMs'] is None
    for ship,speed in [('Astero',5),('Heron',5),('Buzzard',8)]:
        long=call('safespot','Hedion',ship=ship)
        assert long['warpSpeedAU']==speed and long['phases']['cruiseMs']>0
    assert call('safespot',**route,warpSpeedAU=6.75)['warpSpeedAU']==6.75
    assert atlas('list')['total']==1
    print('PASS celestial / 3D geometry, cone, coverage, exact cover, constellation, Atlas, warp clock and calibration')
