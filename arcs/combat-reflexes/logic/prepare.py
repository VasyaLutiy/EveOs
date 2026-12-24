import json,pathlib
p=pathlib.Path('EveLogc.md')
desc='Оценка угроз по Overview в EVE Online и самостоятельный выбор Малой рефлексов с учётом зоны безопасности, текущего приказа и роли исследователя, пиратки или бойца флота.'
body=p.read_text(encoding='utf-8-sig')
args=dict(name='eve-logic',description=desc,body=body)
def request(i,m,params):
 return json.dumps(dict(jsonrpc='2.0',id=i,method=m,params=params))+'\n'
init=request(1,'initialize',dict(protocolVersion='2025-06-18'))
for mode in ['create','read']:
 pathlib.Path(mode+'.jsonl').write_text(init+request(2,'tools/call',dict(name=mode+'_skill',arguments=args if mode=='create' else dict(name='eve-logic'))),encoding='ascii')
