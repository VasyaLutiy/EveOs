"""Atlas scenarios, run by navigator_stdio.py on its temporary pilot profile."""
import datetime
import time

def exercise(rpc, restart):
    def atlas(action, request=None, error=None, **kwargs):
        if request:
            kwargs['requestId'] = request
        result = rpc('tools/call', dict(name='atlas', arguments=dict(action=action, **kwargs)))
        if error:
            assert result.get('isError') and result['content'][0]['text'] == error, result
            return
        assert not result.get('isError'), result
        return result['structuredContent']

    def wh(**q):
        return rpc('tools/call', dict(name='wormhole_chain', arguments=q))['structuredContent']

    def stamp():
        return datetime.datetime.now(datetime.UTC).strftime('%Y-%m-%dT%H:%M:%S.%fZ')

    assert atlas('expedition')['activeExpeditionId'] is None
    trip = atlas('expedition', 'start', op='start', title='Прокси')
    assert trip['activeExpeditionId'] == 'EXP-0001'
    atlas('expedition','start',op='start',title='other',error='request_id_conflict')
    atlas('expedition','again',op='start',title='other',error='expedition_already_active')
    a = dict(system='J152433', category='EXIT', label='EXIT Shihuken', signature='XYZ-001')
    b = atlas('register','a',**a)['bookmarks'][0]
    assert b['gameLabel']=='A001 EXIT Shihuken' and not b['gameConfirmed']
    assert atlas('register','a',**a)['duplicate']
    atlas('confirm','bad',system='Jita',bookmarkId='A001',gameLabel=b['gameLabel'],error='label_or_system_mismatch')
    atlas('confirm','confirmed',system=31000421,bookmarkId='A001',gameLabel=b['gameLabel'])
    report = atlas('reconcile','frame1',system='J152433',visible=['A001 wrong','Unknown'])
    assert report['reconciliation']==dict(mismatches=['A001 wrong'],unregistered=['Unknown'],notSeen=['A001'])
    assert atlas('find',bookmarkId='A001')['bookmarks'][0]['gameConfirmed']
    restart()
    assert atlas('expedition')['total']==1
    edge = wh(action='observe',observationId='cross',observedAt=stamp(),evidence='traversal',
              **{'from':dict(system='J152433',signature='XYZ-001',bookmarkRef='A001')},
              to=dict(system='Shihuken',signature='XYZ-002'))['edgeId']
    atlas('register','b',system='Shihuken',category='BACK',label='Назад',signature='XYZ-002',edgeId=edge)
    def status():
        return wh(action='route',system='J152433',target='Shihuken')['routes'][0]['returnStatus']
    assert status()=='missing_bookmarks'
    atlas('reconcile','frame2',system='Shihuken',visible=['A002 Назад'])
    assert status()=='verified'
    atlas('update','rename',bookmarkId='A002',label='Возврат')
    assert status()=='missing_bookmarks'
    atlas('confirm','new',system='Shihuken',bookmarkId='A002',gameLabel='A002 Возврат')
    assert status()=='verified'
    atlas('archive','archive',bookmarkId='A002',reason='test')
    assert status()=='missing_bookmarks'
    assert atlas('find',bookmarkId='A002')['bookmarks'][0]['status']=='archived'
    wh(action='close',observationId='collapse',observedAt=stamp(),edgeId=edge,reason='test')
    assert atlas('cleanup')['bookmarks'][0]['bookmarkId']=='A001'
    assert atlas('cleanup')['total']==1
    report=atlas('expedition','finish',op='finish',expeditionId='EXP-0001')
    assert report['activeExpeditionId'] is None and report['summary']['traversals']==1 and report['total']==2
    assert atlas('expedition',op='report',expeditionId='EXP-0001')['summary']['closed']==1
    assert atlas('expedition',op='list')['extra']['total']==1
    times=[]
    for i in range(100):
        t=time.perf_counter()
        item=atlas('register','safe-'+str(i),system='Jita',category='SAFE',label='Тест '+str(i))
        times.append((time.perf_counter()-t)*1000)
    assert item['bookmarks'][0]['bookmarkId']=='A102'
    assert atlas('list',category='SAFE',limit=10,offset=90)['nextOffset'] is None
    assert atlas('find',system='Jita',category='SAFE')['total']==100
    print('Atlas restart, WH binding, reconciliation, archive, trip and 100 registrations OK. p95 %.2f ms'%sorted(times)[94])
    back = atlas('register','back-first',system='J152433',category='BACK',label='BACK Shihuken')['bookmarks'][0]
    code=back['bookmarkId']
    assert back['signaturePending'] and not back['gameConfirmed']
    atlas('confirm','back-visible',system='J152433',bookmarkId=code,gameLabel=back['gameLabel'])
    restart()
    back=atlas('find',bookmarkId=code)['bookmarks'][0]
    assert back['gameConfirmed'] and back['signaturePending']
    crossing=wh(action='observe',observationId='new-cross',observedAt=stamp(),evidence='traversal',
                **{'from':dict(system='Shihuken',signature='BBB-123',bookmarkRef='out')},
                to=dict(system='J152433',signature='AAA-456'))['edgeId']
    assert status()=='missing_bookmarks'
    atlas('update','early-link',bookmarkId=code,edgeId=crossing,error='signature_required_for_link')
    atlas('update','wrong-side',bookmarkId=code,signature='BBB-123',edgeId=crossing,error='atlas_reference_mismatch')
    item=atlas('update','scan',bookmarkId=code,signature='AAA-456',edgeId=crossing)['bookmarks'][0]
    assert not item['signaturePending'] and item['gameConfirmed'] and item['gameLabel']==back['gameLabel']
    assert status()=='verified'
    atlas('update','replace',bookmarkId=code,signature='BBB-123',error='signature_conflict')
    legacy=atlas('register','legacy',system='Jita',category='OTHER',label='BACK Test')['bookmarks'][0]
    atlas('confirm','legacy-visible',system='Jita',bookmarkId=legacy['bookmarkId'],gameLabel=legacy['gameLabel'])
    fixed=atlas('update','fix',bookmarkId=legacy['bookmarkId'],category='BACK',signature='AAA-123')['bookmarks'][0]
    assert fixed['gameConfirmed'] and fixed['category']=='BACK' and fixed['bookmarkId']==legacy['bookmarkId']
    atlas('register','invalid',system='Jita',category='BACK',label='bad',signature='K162',error='invalid_signature')
    atlas('register','no-wh',system='Jita',category='WH',label='bad',error='invalid_signature')
    print('BACK before scan, later binding, conflict rollback and OTHER migration OK')
