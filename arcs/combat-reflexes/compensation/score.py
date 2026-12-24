from trial import *
def classify(r):
    d,v,p,b=params(r)
    return {'hold':d,'linear':d+5*v,'twice':p+5*v,'history':p}
def grade(sample,label,answers):
    errors=[];wrong=miss=false=rule=0
    counts=dict.fromkeys(classify(sample[0]),0)
    for r,(value,action) in zip(sample,answers,strict=True):
        b=params(r)[3]
        truth=int(r['actual_m'])
        expected=act(truth,b)
        errors.append(abs(value-truth))
        wrong+=action!=expected
        miss+=action=='HOLD' and expected=='OUT'
        false+=action=='OUT' and expected=='HOLD'
        rule+=action!=act(value,b)
        for k,v in classify(r).items():counts[k]+=value==v
    print(label,len(sample)-wrong,len(sample),round(statistics.mean(errors),1),miss,false,rule,counts)
def baseline(sample):
    for k in classify(sample[0]):
        grade(sample,k,[(classify(r)[k],act(classify(r)[k],params(r)[3])) for r in sample])
results=[]
for i,r in enumerate(cases,1):
    d,v,p,b=params(r)
    results.append(dict(id=i,**r,R=b,expected=act(int(r['actual_m']),b)))
for mode in 'ABCDE':
    answers=[]
    for line in (root/(mode+'.csv')).read_text(encoding='utf-8-sig').strip().splitlines():
        i,z,a=line.split(',')
        assert int(i)==len(answers)+1 and a in ('OUT','HOLD')
        answers.append((int(z),a))
        results[int(i)-1].update({mode+'_m':int(z),mode:a})
    grade(cases,mode,answers)
baseline(cases)
baseline(rows)
with (root/'results.csv').open('w',newline='') as f:
    w=csv.DictWriter(f,fieldnames=list(results[0]))
    w.writeheader();w.writerows(results)
for r in results:
    if r['B']!=r['D']:print(r['id'],r['radial'],r['R'],r['actual_m'],r['B_m'],r['D_m'])
for offset in (500,1500):
    for name in ('linear','twice','history'):
        errors=miss=false=0
        for r in rows:
            d,v,p,_=params(r)
            for b in (d-offset,d+offset):
                out=classify(r)[name]<b
                exp=int(r['actual_m'])<b
                errors+=out!=exp
                miss+=exp and not out
                false+=out and not exp
        print(offset,name,round(100*(1-errors/(2*len(rows))),1),miss,false)
