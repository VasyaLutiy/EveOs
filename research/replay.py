"""Read-only historical replay, Istanbul, 18–19 Dec 2026. Never run logged code."""
import base64
import bisect
import collections
import csv
import datetime as dt
import hashlib
import html
import json
import os
import re
import struct
import subprocess
from pathlib import Path
from report import ROOT, HOME, LOCAL, local, percentile, local_settings

OUT = ROOT/'research'/'reports'
START = dt.datetime(2026,12,18)
END = dt.datetime(2026,12,20)


def size(data):
    if data.startswith(b'\x89PNG\r\n\x1a\n'):
        return struct.unpack_from('>II',data,16)
    if data.startswith(b'\xff\xd8'):
        i = 2
        while i+9 < len(data) and data[i] == 255:
            marker = data[i+1]
            if marker in (192,193,194,195):
                h,w = struct.unpack_from('>HH',data,i+5)
                return w,h
            i += 2 + int.from_bytes(data[i+2:i+4],'big')
    raise ValueError('Unsupported image format')

def logs():
    rows = {}
    for path in sorted((LOCAL/'Logs').glob('eveos-*.jsonl')):
        with path.open('rb') as stream:
            for line in stream:
                a = json.loads(line)
                if a['event']!='call.finish' or a.get('backend')!='win32' or a['tool'].endswith('_tick'):
                    continue
                t = local(a['utc'])
                if START<=t<END:
                    rows[a['runId'],a['callId']] = dict(a,time=t)
    data = sorted(rows.values(),key=lambda a:a['time'])
    for i,a in enumerate(data):
        a['index'] = i
        a['next'] = None
        if i+1<len(data) and data[i+1]['runId']==a['runId']:
            a['next'] = data[i+1]['tool']
    return data

# Only literal rectangle assignments. Ignore computed assignments, never eval JS.
STORE = re.compile(r"""store\(\s*['"]([\w-]+)['"]\s*,\s*""")
RECT = re.compile(r'\[\s*(?:\[\s*)?(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*\]\s*\]?\s*\)')
def rectangles(q, aliases):
    for m in STORE.finditer(q):
        key = m[1]
        rect = RECT.match(q,m.end())
        if rect:
            aliases[key] = tuple(map(int,rect.groups()))
        else:
            aliases.pop(key,None)
    return {aliases[k] for k in re.findall(r"""['"]([\w-]+)['"]""",q) if k in aliases}

def match(images, rows):
    # A server call may yield several images. Reject conflicting groups.
    options = collections.defaultdict(list)
    for a in rows:
        k = a.get('regionCount',0)
        if k<=0 or not a.get('imageBytes'):
            continue
        groups = []
        for j in range(len(images)-k+1):
            group = images[j:j+k]
            if (sum(x['bytes'] for x in group)==a['imageBytes'] and
                sum(x['pixels'] for x in group)==a.get('pixels')):
                groups.append(range(j,j+k))
        for g in groups:
            for j in g:
                options[j].append((a,g,len(groups)))
    for j,opts in options.items():
        a,g,count = opts[0]
        if count==1 and all(len(options[u])==1 for u in g):
            images[j]['log'] = a

def topic(a):
    # Public narration only. A keyword is a hint, not proof of intent.
    text = ' '.join(c.get('text','') for c in a.get('content',[]) if isinstance(c,dict)).lower()
    return ', '.join(k for k,pattern in [
        ('взлом','взлом|вскры|ядр[аоу]|hacking|вирус'),
        ('лут','лут|трюм|добыч|контейнер'),
        ('навигация','сближ|варп|прыж|лечу|переход|стыков|андок'),
        ('сканирование','скан|зонд|пробк|сигнатур'),
        ('закладки','заклад|bookmark|сейф'),
        ('бой','дрон|атак|ракет|урон')] if re.search(pattern,text))

def read(path, rows):
    times = [a['time'] for a in rows]
    aliases, calls, frames = {}, {}, []
    user = said = first = None
    hint = ''
    pending = []
    with path.open('rb') as stream:
        end = os.fstat(stream.fileno()).st_size
        for number,line in enumerate(stream,1):
            if stream.tell()>end: break
            if b'"type":"response_item"' not in line[:150]: continue
            r = json.loads(line)
            if r['type']!='response_item': continue
            t = local(r['timestamp'])
            if t>=END: break
            a = r['payload']
            typ = a['type']
            if a.get('role')=='user':
                user,said = number,None
                hint = ''
                pending.clear()
            if a.get('role')=='assistant' or typ in ('function_call','custom_tool_call'):
                for x in pending: x['following'] = number
                pending.clear()
                if a.get('role')=='assistant':
                    said,hint = number,topic(a)
            if typ in ('function_call','custom_tool_call'):
                if first is None and b'mcp__eveos_mouse__' in line: first = t
                q = a.get('input',a.get('arguments',''))
                calls[a['call_id']] = t,number,user,said,rectangles(q,aliases),hint
                continue
            if t<START or not typ.endswith('_call_output'): continue
            blocks = a.get('output')
            if not isinstance(blocks,list): continue
            group = []
            start,call,task,comment,rects,tag = calls.pop(a['call_id'])
            for part in blocks:
                if part.get('type')!='input_image': continue
                raw = base64.b64decode(part['image_url'].split(';base64,')[1],validate=True)
                w,h = size(raw)
                bounds = [b for b in rects if b[2:]==(w,h)]
                x = dict(id=len(frames)+1, time=t, mouse=bool(first and t>=first),
                         user=task,comment=comment,topic=tag,call=call,output=number,slot=len(group),
                         following=None,log=None,rect=bounds[0] if len(bounds)==1 else None,
                         w=w,h=h,pixels=w*h,bytes=len(raw),patches=((w+31)//32)*((h+31)//32),
                         digest=hashlib.blake2b(raw,digest_size=16).digest(),raw=raw)
                frames.append(x)
                group.append(x)
            if group:
                lo,hi = bisect.bisect_left(times,start),bisect.bisect_right(times,t)
                match(group,rows[lo:hi])
                for x in group:
                    a = x['log']
                    x['afterInput'] = bool(a and any(z.get('inputAttempts') for z in rows[lo:a['index']]))
                pending.extend(group)
    return frames,first

def source():
    session = local_settings().get('pilot', '')
    if not re.fullmatch(r'[0-9a-f-]{36}', session):
        raise ValueError('Configure pilot in .local/sessions.json')
    path, = (HOME/'.codex/sessions').rglob('*'+session+'.jsonl')
    rows = logs()
    frames,first = read(path,rows)
    return rows,frames,first


class Meter:
    def __init__(self):
        self.measures = {}

    def __enter__(self):
        self.pipe = subprocess.Popen([ROOT/'bin'/'ReplayPixels.exe'],stdin=subprocess.PIPE,stdout=subprocess.PIPE)
        return self

    def __exit__(self,*args):
        if self.pipe.poll() is None:
            self.pipe.stdin.write(b'\x00')
            self.pipe.stdin.close()
        self.pipe.stdout.close()
        if self.pipe.wait() and not args[0]: raise RuntimeError('ReplayPixels failed')

    def __call__(self,base,x):
        key = (base['id'],x['id'])
        if key not in self.measures:
            self.pipe.stdin.write(b'\x01')
            for item in (base,x):
                self.pipe.stdin.write(struct.pack('<I',item['bytes']))
                self.pipe.stdin.write(item['raw'])
            self.pipe.stdin.flush()
            count,peak,tile,edge,ms = self.pipe.stdout.readline().split()
            self.measures[key] = (int(count),int(peak),int(tile),int(edge),float(ms))
        return self.measures[key]

def decide(mode,values,n):
    count,peak,tile,edge,_ = values
    if mode=='exact': return peak==0
    if mode=='pixel': return count*1000<=n
    if mode in ('structure','context'):
        return tile<=3 and edge<=24 and peak<=40
    raise ValueError(mode)

def candidates(frames):
    return sorted([x for x in frames if x['log'] and x['log']['tool']=='screenshot'
                   and x['rect'] and x['log']['status']=='observed'
                   and x['log']['delivery']=='written'],key=lambda x:x['log']['index'])

def replay(series,rows,meter,mode):
    cache = {}
    pairs = []
    for x in series:
        a = x['log']
        key = (x['user'],a['runId'],a['clientWidth'],a['clientHeight'],a['dpi'],a['format'],x['rect'])
        base,skips = cache.get(key,(None,0))
        if base and skips<5:
            old = base['log']
            gap = (a['time']-old['time']).total_seconds()
            between = rows[old['index']+1:a['index']]
            reset = any(z['status']=='rejected' or z['tool']=='focus_game' for z in between)
            if 0<gap<10 and not reset:
                values = meter(base,x)
                quiet = (not x['afterInput'] and all(z['tool']=='screenshot' for z in between)
                         and a['next']=='screenshot' and rows[a['index']+1]['status']=='observed')
                skip = decide(mode,values,x['pixels']) and (mode!='context' or quiet)
                pairs.append((base,x,values,quiet,skip))
                if skip:
                    cache[key] = base,skips+1
                    continue
        cache[key] = x,0
    return pairs


MODES = ('exact','pixel','structure','context')
def totals(xs):
    return dict(images=len(xs), **{k:sum(x[k] for x in xs) for k in ('bytes','pixels','patches')})

def phase(xs):
    seen = set()
    duplicates = []
    for x in xs:
        key = x['time'].date(),x['digest']
        if key in seen: duplicates.append(x)
        seen.add(key)
    return dict(**totals(xs),duplicates=totals(duplicates),calls=len({x['call'] for x in xs}))

def examples(frames,meter,initial,file):
    cases = []
    with (ROOT/'research'/file).open(encoding='utf-8') as f:
        for row in csv.DictReader(f,delimiter='\t'):
            i,j = int(row['base']),int(row['current'])
            b,x = frames[i-1],frames[j-1]
            for a,k in [(b,'digest1'),(x,'digest2')]:
                if not a['digest'].hex().startswith(row[k]): raise ValueError('Archive differs from labels')
            values = meter(b,x)
            expired = row['label']=='expired'
            if not expired and (i,j) not in initial: raise ValueError('Missing pair '+str(i))
            decisions = {m:decide(m,values,x['pixels']) and (m!='context' or initial.get((i,j),False))
                         for m in MODES}
            cases.append(dict(pair=[i,j],label=row['label'],note=row['note'],changed=values[0],
                              pixels=x['pixels'],skip=decisions,seconds=round((x['time']-b['time']).total_seconds(),3)))
    return cases

def analyze(rows,frames,first,meter):
    if len(frames)!=10183 or not rows or first is None:
        raise ValueError('Expected original 18–19 Dec session and Win32 logs')
    logged = [x for x in frames if x['log']]
    screens = [x for x in logged if x['log']['tool']=='screenshot']
    series = candidates(frames)
    if not series: raise ValueError('No comparable screen regions')
    # Count backend calls once even when their results contain several crops.
    matched = {x['log']['index'] for x in logged}
    consecutive = []
    for j in sorted({x['log']['index'] for x in screens if x['afterInput']}):
        a = rows[j-1]
        if (j and a['tool']=='click' and a['status']=='captured'
            and a['runId']==rows[j]['runId'] and a.get('imageBytes')):
            consecutive.append(j)
    hidden = [j for j in consecutive if j-1 not in matched]
    double = dict(clickThenScreen=len(consecutive),unmatchedClicks=len(hidden),
                  tinyClicks=sum(rows[j-1]['pixels']<=2500 for j in hidden),
                  clickBytes=sum(rows[j-1]['imageBytes'] for j in hidden),
                  screenServerSeconds=round(sum(rows[j]['serverMs'] for j in hidden)/1000,2),
                  screenCaptureSeconds=round(sum(rows[j]['captureMs'] for j in hidden)/1000,2),
                  medianGapMs=percentile([(rows[j]['time']-rows[j-1]['time']).total_seconds()*1000
                                          for j in hidden],.5))
    counts = dict(all=phase(frames),before=phase([x for x in frames if not x['mouse']]),
                  after=phase([x for x in frames if x['mouse']]),matched=totals(logged),
                  screens=totals(screens),regions=totals(series),
                  afterInput=totals([x for x in screens if x['afterInput']]),
                  beforeClick=totals([x for x in screens if x['log']['next']=='click']),
                  narration=totals([x for x in frames if x['comment']]),
                  topics=totals([x for x in frames if x['topic']]))
    modes = {}
    initial = {}
    pair_data = []
    for mode in MODES:
        pairs = replay(series,rows,meter,mode)
        if mode=='exact':
            initial = {(b['id'],x['id']):q for b,x,v,q,k in pairs}
            counts['compared'] = totals([x for b,x,v,q,k in pairs])
            counts['quiet'] = totals([x for b,x,v,q,k in pairs if q])
        skipped = [x for b,x,v,q,k in pairs if k]
        ms = [v[-1] for b,x,v,q,k in pairs]
        modes[mode] = dict(**totals(skipped),pairs=len(pairs),p50=percentile(ms,.5),p95=percentile(ms,.95),
                           beforeClick=sum(x['log']['next']=='click' for x in skipped),
                           afterInput=sum(x['afterInput'] for x in skipped))
        pair_data.extend([mode,b['id'],x['id'],*v[:4],int(q),int(k)] for b,x,v,q,k in pairs)
    cases = examples(frames,meter,initial,'replay_cases.tsv')
    sample = examples(frames,meter,initial,'replay_sample.tsv')
    for m in modes:
        for label in ('show','same','uncertain'):
            modes[m][label] = sum(c['skip'][m] for c in cases if c['label']==label)
            modes[m]['sample_'+label] = sum(c['skip'][m] for c in sample if c['label']==label)
    return dict(firstMouse=first.isoformat(),counts=counts,modes=modes,cases=cases,double=double,
                sample=sample,labels=dict(collections.Counter(c['label'] for c in cases))),pair_data

def save(report,frames,pairs):
    OUT.mkdir(exist_ok=True)
    path = OUT/'Context-Replay'
    with path.with_suffix('.csv').open('w',encoding='utf-8-sig',newline='') as f:
        writer = csv.writer(f)
        writer.writerow('id local userLine assistantLine topics callLine outputLine imageIndex nextLine width height bytes tool nextTool inputEarlierInCall inferredRect'.split())
        for x in frames:
            a = x['log'] or {}
            writer.writerow([x['id'],x['time'],x['user'],x['comment'],x['topic'],x['call'],x['output'],
                             x['slot'],x['following'],x['w'],x['h'],x['bytes'],a.get('tool'),a.get('next'),
                             int(x['afterInput']) if a else '',str(x['rect']) if x['rect'] and a else ''])
    with (OUT/'Context-Pairs.csv').open('w',encoding='utf-8-sig',newline='') as f:
        writer = csv.writer(f)
        writer.writerow('mode base current changed peak tile edge quiet skip'.split())
        writer.writerows(pairs)
    path.with_suffix('.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
    path.with_suffix('.html').write_text(render(report),encoding='utf-8')
    print(path.with_suffix('.html'))

def fmt(n):
    return f'{n:,}'.replace(',',' ')

def render(report):
    c = report['counts']
    m = report['modes']
    d = report['double']
    labels = report['labels']
    def pct(v,key='screens'):
        return f"{100*v/c[key]['bytes']:.2f}%".replace('.',',')
    def table(head,rows):
        return ('<div><table><thead><tr>'+''.join('<th>'+html.escape(k)+'</th>' for k in head)
                +'</tr></thead><tbody>'+''.join('<tr>'+''.join('<td>'+html.escape(str(v))+'</td>' for v in row)
                +'</tr>' for row in rows)+'</tbody></table></div>')
    modes = dict(exact='Точное RGB',pixel='Пиксели',structure='Контуры',context='Контуры + контекст')
    stages = dict(all='Все изображения',before='До первого eveos_mouse',after='С первого eveos_mouse',
                  matched='Связаны с Win32',screens='Из них screenshot',regions='Выведены координаты',
                  compared='Сравнены в Exact',quiet='Из них между наблюдениями')
    names = dict(show='Показать',same='Без перемен',uncertain='Сомнение',expired='Истёк срок')
    return f"""<!doctype html><html lang="ru"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1"><title>EveOS · Context Replay</title>
<style>
body{{margin:0 auto;padding:4vw;max-width:1120px;background:#101823;color:#eaf2fa;font:16px/1.55 "Segoe UI",sans-serif}}
h1{{font-size:clamp(30px,4vw,52px);margin:.2em 0}}h2{{margin:1.7em 0 .4em}}p{{max-width:85ch;color:#c0cfe0}}
b,a,small{{color:#6be2c6}}div{{overflow:auto;margin:16px 0}}table{{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}}
th,td{{text-align:right;padding:9px 12px;border-bottom:1px solid #344158;white-space:nowrap}}
th:first-child,td:first-child{{text-align:left}}th{{color:#9cb6cd}}tr:hover{{background:#243247}}
aside{{border-left:4px solid #6be2c6;padding:14px 22px;background:#182637}}small{{letter-spacing:.12em}}
div:last-of-type td:nth-child(2){{white-space:normal;text-align:left;min-width:195px}}
th{{white-space:normal}}td{{font-size:15px}}
</style><small>EVEOS　/　RESEARCH 02　·　18–19 ДЕКАБРЯ 2026　·　UTC+3</small>
<h1>Что изменилось между кадрами</h1>
<aside>Фильтр по доле пикселей пропустил <b>{m['pixel']['show']} из {labels['show']}</b> специально отобранных значимых изменений.
Контуры с учётом соседних команд убрали бы <b>{m['context']['images']} изображения</b> из {fmt(c['screens']['images'])} сопоставленных вырезок screenshot.
Для Locations профиля STATION нет пары в пределах 10 секунд.</aside>
<h2>От журнала к сопоставимым областям</h2>
<p>Граница двух периодов — {report['firstMouse'][11:19]} 19 декабря. До неё встречается и EveOS Capture.
Точных повторов байтов внутри суток по всем инструментам — {c['all']['duplicates']['images']}.
В предыдущем периоде отдельно — {c['before']['duplicates']['images']}, после границы — {c['after']['duplicates']['images']}. У каждого периода свой набор эталонов.</p>
{table(['Выборка','Картинок','Байт','Пикселей'],[[title,*[fmt(c[k][v]) for v in ('images','bytes','pixels')]] for k,title in stages.items()])}
<p>В пределах одного вызова Младшей после попытки ввода получено {fmt(c['afterInput']['images'])} вырезок screenshot
({pct(c['afterInput']['bytes'])} байтов). Следом за {fmt(c['beforeClick']['images'])} вырезками журнал фиксирует click. Категории пересекаются.
Пропуск может потребовать нового кадра для ввода.</p>
<h2>Два захвата подряд</h2>
<p>В {fmt(d['clickThenScreen'])} случаях за успешным click сразу шёл screenshot внутри вызова Младшей.
Для {fmt(d['unmatchedClicks'])} из них изображение от click не удалось сопоставить с показанной картинкой.
Из этих вырезок {fmt(d['tinyClicks'])} занимали до 2 500 пикселей. Медиана между завершениями команд — {d['medianGapMs']} мс.</p>
<p>Последующие screenshot заняли {d['screenServerSeconds']} с серверного времени, из них {d['screenCaptureSeconds']} с на захват.
Это измеренная нагрузка. Устранение второго захвата требует отдельной проверки актуальности и покрытия области.
В коде одного из обработчиков Младшая брала статус click, а нужную панель запрашивала отдельно.
Не следует вычитать байты первой картинки из входа модели.</p>
<h2>Что можно было бы убрать</h2>
<p>База — все {fmt(c['screens']['images'])} сопоставленных картинок screenshot. Пропуск показан до затрат на метаданные и дополнительные запросы.
Это исследование всех типов панелей. Для пилота Locations фактических кандидатов нет.
В каждой строке свой последний переданный эталон. Лимит — 10 секунд или 5 пропусков.</p>
{table(['Сценарий','Сравнений','Пропусков','Байт','Доля базы','Пикселей','Блоков 32²','До click','p95, мс'],[[name,fmt(m[k]['pairs']),fmt(m[k]['images']),fmt(m[k]['bytes']),pct(m[k]['bytes']),fmt(m[k]['pixels']),fmt(m[k]['patches']),m[k]['beforeClick'],m[k]['p95']] for k,name in modes.items()])}
<p>Блоки 32×32 — условная оценка размера визуального входа без масштабирования. Реальная токенизация, стоимость и эффект кэша неизвестны.
p95 относится к одному общему расчёту признаков на паре без декодирования JPEG. Он не измеряет задержку MCP.</p>
<p>Пиксели допускают до 0,1% точек с разницей RGB свыше 16. Контуры ограничивают максимум в плитке 16×16 тремя такими точками, пик RGB — 40, изменение градиента — 24.
Контекст дополнительно исключает ввод ранее в вызове и требует только screenshot между кадрами и успешный screenshot следом. Последнее известно лишь задним числом.</p>
<h2>Ручная проверка</h2>
<p>Каждый метод получает одну и ту же пару независимо от истории кэша. «Пропуск» у строки «Показать» — ошибка.
Первые 16 пар отобраны после просмотра результатов, с акцентом на сложные случаи. Последние 10 выбраны случайно без подстройки порогов.
В этой десятке фильтр пикселей пропустил {m['pixel']['sample_show']} из 8 значимых изменений, контуры — {m['structure']['sample_show']}.
Выборка мала для оценки частоты ошибок в полёте.
«Без перемен» относится к содержимому. Для HUD, Overview и подтверждений действий пропуск по-прежнему запрещён.</p>
{table(['ID пары','Содержание','Δ > 16','Разметка',*modes.values()],[
[' → '.join(map(str,e['pair'])),e['note'],e['changed'],names[e['label']],*['—' if e['label']=='expired' else 'Пропуск' if e['skip'][k] else 'Показ' for k in modes]] for e in report['cases']+report['sample']])}
<h2>Locations в полёте</h2>
<p>В отдельной области 365×267 нашлось пять сопоставимых пар. Ручная проверка показала смену списка в паре 7981 → 7985.
В парах 8178 → 8180 и 8272 → 8274 контуры позволили бы убрать повтор. В обоих случаях следом шёл click.
При пропуске понадобился бы свежий кадр для ввода. Это другая раскладка, выводы нельзя переносить на STATION.</p>
<h2>Как интерпретировать контекст</h2>
<p>При сближении с K162 Младшая объявила цель, сверила Overview и продолжила наблюдение с ожиданием. Смена дистанции затронула 45 пикселей выше порога.
В паре 8889 → 8890 она проверяла перенос добычи, затем запросила инвентарь. Повтор пустого списка мог служить подтверждением.</p>
<p>Связь с вызовом восстановлена по call_id. Для Win32 проверены время, суммарный размер и пиксели группы. Координаты выведены из литералов вызова, возможны ошибки.
В {fmt(c['topics']['images'])} случаях найдены тематические слова в предыдущей публичной реплике Младшей. Они не доказывают, что Младшая использовала конкретную деталь изображения.</p>
<p><a href="Context-Replay.csv">Индекс кадров и строк JSONL</a>　·　<a href="Context-Pairs.csv">Сравнения</a>　·　<a href="Context-Replay.json">Сводка JSON</a></p></html>"""

if __name__=='__main__':
    rows,frames,first = source()
    with Meter() as meter:
        report,pairs = analyze(rows,frames,first,meter)
    save(report,frames,pairs)
