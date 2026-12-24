"""Manually transcribed Overview. No access to EVE."""
from pathlib import Path
root=Path(__file__).parent
def predict(d, radial, horizon=5):
    return d+radial*horizon
if __name__=='__main__':
    rows=[(8127,250),(5350,-44)]
    brief=' '.join(f'{d} м, {v:+} м/с → {predict(d,v)} м через 5 с.' for d,v in rows)
    (root/'brief.txt').write_text(brief+' При постоянной радиальной скорости.',encoding='utf8')
    print([predict(*r) for r in rows])
