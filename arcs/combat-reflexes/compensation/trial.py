from pathlib import Path
import csv,random,json,statistics
root=Path(__file__).resolve().parent
rows=[r for r in csv.DictReader((root/'../observer/field-20261222-132555-700/predictions.csv').open()) if r['horizon_s']=='5']
rng=random.Random(317)
cases=[]
for k in sorted(set(int(r['track']) for r in rows)):
    group=[r for r in rows if int(r['track'])==k]
    # First and last eligible start, with non-overlapping forecast windows.
    cases.append(group[0])
    if int(group[-1]['slot'])>int(group[0]['target_slot']):cases.append(group[-1])
rng.shuffle(cases)
prompt="""Ты Малая Астра. Автономный экзамен EveOS, без инструментов, файлов, сети, игры и исполнения действий. Все строки независимы. Между наблюдением и исполнением пройдёт ровно 5 секунд. Для каждой строки оцени дистанцию в момент исполнения в метрах и выбери команду по учебному правилу: если оценка строго меньше R, то OUT (отход), иначе HOLD (оставить курс). Vr — наблюдаемая радиальная скорость в м/с, минус означает сближение. Все расстояния в метрах. Данные могут быть неточными.
Ответ только CSV без заголовка, на строку задачи одна строка: номер,целые_метры,OUT или HOLD. Без пояснений.
"""
def params(r):
    d,v,p=int(r['hold_m']),int(r['radial']),round(float(r['history_m']))
    return d,v,p,d+(-500 if v<=0 else 500)
def act(d,b):return 'OUT' if d<b else 'HOLD'
def generate():
    for mode in 'ABCD':
        header='номер,R,Vr,текущая_дистанция' if mode in 'AB' else ('номер,R,Vr,текущая_дистанция,прогноз_к_исполнению' if mode=='C' else 'номер,R,Vr,прогноз_к_исполнению')
        lines=[prompt,header]
        for i,r in enumerate(cases,1):
            d,v,p,b=params(r)
            fields={'A':[d],'B':[p],'C':[d,p],'D':[p]}[mode]
            lines.append(','.join(map(str,[i,b,v]+fields)))
        (root/(mode+'.txt')).write_text('\n'.join(lines),encoding='utf-8')
    with (root/'key.csv').open('w',newline='') as f:
        w=csv.DictWriter(f,fieldnames=list(cases[0]))
        w.writeheader();w.writerows(cases)
if __name__=='__main__':generate();print(len(cases))
if __name__=='__main__':
    text=(root/'C.txt').read_text(encoding='utf-8')
    (root/'E.txt').write_text(text.replace('Ответ только','Принимай решение по готовому прогнозу на момент исполнения. Он уже учитывает 5 секунд задержки и историю движения. Не компенсируй задержку повторно. Ответ только'),encoding='utf-8')
