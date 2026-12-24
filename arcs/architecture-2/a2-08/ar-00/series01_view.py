"""Generate the standalone chart from the extracted series and fitted parameters."""
from series01 import OUT, cmd, speed, distance, times, rows, section, predict, read, mae
import html

fits = {x["segment"]:tuple(float(x[k]) for k in ("initial_m_s","target_m_s","lag_s","tau_s"))
        for x in read("fits.csv")}
new = fits["E1"]
old = (*new[:3],5.0)
obs = section(speed,cmd["E2"],cmd["E2"]+9)
def num(x):
    return f"{x:.1f}".replace(".",",")
def chart(start, length, maximum, step, series, unit, lines=(), marks=(), band=None):
    def x(t):return 57+490*t/length
    def y(v):return 209-162*v/maximum
    def text(a,b,value,anchor="middle",color="#4e6274"):
        return f'<text x="{a:.1f}" y="{b:.1f}" text-anchor="{anchor}" fill="{color}">{html.escape(str(value))}</text>'
    buf=['<svg viewBox="0 0 568 252" role="img">',text(6,23,unit,"start")]
    if band:
        a,b=band
        buf.append(f'<rect x="{x(a):.1f}" width="{x(b)-x(a):.1f}" y="47" height="162" fill="#fff1d7"/>')
    for i in range(5):
        v=maximum*i/4
        buf += [f'<path d="M57 {y(v)} H547" stroke="#dae4ea"/>',text(48,y(v)+4,f"{v:g}".replace(".",","),"end")]
    for t in range(0,length+1,step):
        buf.append(text(x(t),230,t))
    buf.append(text(561,230,"с","end"))
    for t,label in marks:
        buf += [f'<path d="M{x(t):.1f} 37 V209" stroke="#956115" stroke-dasharray="4 4"/>',
                text(x(t),28,label,"start" if t<length*.15 else "middle","#956115")]
    for p,stroke,dash in lines:
        pts=" ".join(f"{x(i*length/300):.1f},{y(predict(i*length/300,*p)):.1f}" for i in range(301))
        buf.append(f'<polyline points="{pts}" fill="none" stroke="{stroke}" stroke-width="2.3" stroke-dasharray="{dash}"/>')
    # Individual measurements only. Do not connect across unobserved intervals.
    for data,stroke,title in series:
        for t,v in section(data,start,start+length):
            tip=f"{title} · +{t:.3f} с · {v:g} {unit}".replace(".",",")
            buf.append(f'<circle cx="{x(t):.2f}" cy="{y(v):.2f}" r="{1.9 if length>35 else 3.1}" fill="{stroke}"><title>{tip}</title></circle>')
    for a,b in zip(times,times[1:]):
        if b-a>.5 and a<start+length and start<b:
            buf.append(f'<path d="M{x(max(0,a-start)):.2f} 213 H{x(min(length,b-start)):.2f}" stroke="#df6242" stroke-width="3"/>')
    return "".join(buf)+"</svg>"

teal="#007569"
blue="#2258ba"
gold="#a46a16"
dots=[(speed,teal,"HUD")]
def line(name):
    return [(fits[name],blue,"none")]
def card(title,caption,plot):
    return f"<article><h2>{title}</h2>{plot}<p>{caption}</p></article>"
cards=[
card("01 · Первый разгон","95% от 423 м/с через 5,37 с после E. Первые 423 м/с через 12,57 с.",
     chart(cmd["E1"],14,480,2,dots,"м/с",line("E1"),[(0,"E · Keep at Range")])),
card("02 · Проверка на втором разгоне",f"Средняя ошибка на 31 замере за 9 с — <b>{num(mae(obs,new))} м/с</b> с параметрами первого разгона и {num(mae(obs,old))} м/с при τ = 5 с.",
     chart(cmd["E2"],9,480,1,dots,"м/с",line("E1")+[(old,gold,"7 5")],[(0,"E · повтор")])),
card("03 · Смена направления","Дальность достигла 8 533 м и начала сокращаться. Прямой замер скорости в точке разворота отсутствует. Синяя линия предполагает разворот на 180°.",
     chart(cmd["Q"],12,480,2,dots,"м/с",line("Q"),[(0,"Q · Approach")])),
card("04 · Торможение","Дальность до ориентира сократилась с 4 234 до 3 171 м. Первое измерение сделано за 87 мс до команды. Скорость ниже 1 м/с через 8,41 с.",
     chart(cmd["Stop"],14,480,2,dots,"м/с",line("Stop"),[(0,"Ctrl + Space")])),
card("05 · Импульс MWD","Два нажатия Alt + F1 через 5,82 с. За фазой отключения последовал спад с пика 2 788 м/с. Подсветка показывает примерное окно тяги по HUD.",
     chart(cmd["MWD1"],17,3000,2,dots,"м/с",(),[(0,"Alt + F1"),(cmd["MWD2"]-cmd["MWD1"],"Alt + F1"),(94.706-cmd["MWD1"],"inactive")],(84.462-cmd["MWD1"],94.706-cmd["MWD1"]))),
card("06 · Дальность за всю серию","Selected Item, время от начала записи. После разгона с MWD дальность достигла 33 км. К концу наблюдения после W она сократилась до 15 км.",
     chart(0,184,36,30,[([(t,v/1000) for t,v in distance],teal,"Selected Item")],"км",marks=[(cmd[k],k) for k in ("E1","Q","Stop","E2","W")]))
]
head="""<!doctype html><html lang="ru"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Astero 317 · Инерция · 01</title><style>
*{box-sizing:border-box}body{margin:0 auto;max-width:1310px;background:#edf2f4;color:#162b40;font:16px/1.48 'Segoe UI',Arial,sans-serif;padding:3vw}
header{border-top:5px solid #007569;padding:20px 0 6px}small{font-weight:bold;letter-spacing:1.8px;color:#007569}
h1{font-size:clamp(26px,3vw,40px);letter-spacing:-1px;margin:8px 0}p{margin:8px 0;color:#41576b}
main{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(430px,100%),1fr));gap:16px}
article{padding:20px;background:white;border-radius:14px;break-inside:avoid}h2{font-size:19px;margin:0}svg{width:100%;display:block;margin:4px 0;font-size:13px;font-variant-numeric:tabular-nums}
circle:hover{r:5;stroke:#123;stroke-width:1.2px}aside{display:flex;gap:6px 24px;flex-wrap:wrap;margin:16px 0 20px;font-size:14px;font-weight:600}
footer{margin:20px 0;color:#41576b;font-size:14px}@media print{body{padding:0;font-size:11px}main{grid-template-columns:1fr 1fr}article{padding:8px}h2{font-size:14px}}
</style><header><small>EVEOS &nbsp; / &nbsp; AR-00 &nbsp; / &nbsp; 23.12.2026</small>
<h1>Инерция Astero 317 · Серия 01</h1>
<p>846 наблюдений за 182,86 с &nbsp; · &nbsp; 4,62 Гц &nbsp; · &nbsp; 814 показаний скорости &nbsp; · &nbsp; 0 показаний радиальной скорости</p>
</header><aside><span style="color:#007569">● Показания приборов</span><span style="color:#2258ba">━ Модель</span><span style="color:#a46a16">┄ Модель с τ = 5 с</span><span style="color:#b64022">━ Пауза свыше 0,5 с</span></aside><main>"""
tail="""</main><footer>Время на графиках 01–05 отсчитывается от отправки команды. Наведи курсор на точку для точного значения. На графике 02 обе модели используют одинаковую задержку и предельную скорость. Остальные кривые подобраны по своим участкам. Пустые измерения пропущены.</footer></html>"""
(OUT/"index.html").write_text(head+"".join(cards)+tail,encoding="utf-8")
