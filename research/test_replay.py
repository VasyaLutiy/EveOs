import unittest
from replay import START, dt, decide, match, rectangles, replay

def series(times):
    rows = [dict(index=i,tool='screenshot',status='observed',runId='run',format='jpeg',
                 clientWidth=1920,clientHeight=1111,dpi=120,next='screenshot' if i+1<len(times) else None,
                 time=START+dt.timedelta(seconds=t)) for i,t in enumerate(times)]
    frames = [dict(id=i,log=row,rect=(0,0,100,100),user=1,afterInput=False,pixels=10000)
              for i,row in enumerate(rows)]
    return frames,rows

def identical(b,x):
    return 0,0,0,0,0

class ReplayTests(unittest.TestCase):
    def test_group(self):
        group=[dict(bytes=n,pixels=n*10,log=None) for n in (5,8,2)]
        row=dict(regionCount=2,imageBytes=13,pixels=130)
        match(group,[row])
        self.assertEqual([x['log'] for x in group],[row,row,None])

    def test_ambiguity(self):
        group=[dict(bytes=5,pixels=20,log=None) for _ in range(2)]
        match(group,[dict(regionCount=1,imageBytes=5,pixels=20)])
        self.assertFalse(any(x['log'] for x in group))

    def test_rect(self):
        d={}
        self.assertEqual(rectangles("store('a',[[1,2,3,4]])",d),{(1,2,3,4)})
        self.assertEqual(rectangles("store('a',load('other'))",d),set())

    def test_expiry(self):
        pairs=replay(*series([0,1,10,11]),identical,'exact')
        self.assertEqual([p[0]['id'] for p in pairs],[0,2])

    def test_limit(self):
        pairs=replay(*series(range(8)),identical,'exact')
        self.assertEqual([p[0]['id'] for p in pairs],[0]*5+[6])

    def test_drift(self):
        def drift(b,x):
            return 0,(x['id']-b['id'])*15,0,0,0
        pairs=replay(*series(range(5)),drift,'structure')
        self.assertEqual([p[-1] for p in pairs],[True,True,False,True])

    def test_reset(self):
        for key in ('dpi','runId','clientHeight','format'):
            f,r=series([0,1])
            r[1][key]=None
            self.assertFalse(replay(f,r,identical,'exact'))
        f,r=series([0,1,2])
        r[1]['status']='rejected'
        self.assertFalse(replay(f[::2],r,identical,'exact'))

    def test_context(self):
        f,r=series([0,1,2,3])
        f[1]['afterInput']=True
        self.assertEqual([p[-1] for p in replay(f,r,identical,'context')],[False,True,False])

    def test_digit(self):
        values=(35,225,29,396,0)
        self.assertTrue(decide('pixel',values,450*265))
        self.assertFalse(decide('structure',values,450*265))

if __name__=='__main__':
    unittest.main()
