import csv,sys
from pathlib import Path
sys.path.insert(0,str(Path.cwd()))
from forecast import cases
import audit
with open('vision/labels.csv','w',newline='') as f:
 w=csv.writer(f)
 for belt,n,p,d,v,r,u in cases:
  w.writerow([str(p)+'.jpg',d,v,r,u])
 for row in [(524,8127,250,5350,-44),(529,8630,243,5152,-184),(536,9363,236,4784,-186),(541,9956,231,4244,-173)]:
  w.writerow(['exam/'+str(row[0])+'.jpg',*row[1:]])
with open('vision/capture.csv','w',newline='') as f:
 w=csv.writer(f);w.writerow(['file','ordinal','action','path','captureMs','lastPrintMs','lastHudScaleMs','samples','printRegionSamples'])
 for pat in ['*7843-ada3*','*adf2*']:
  path=next(audit.root.glob(pat))
  for e in audit.read(path):
   i=e['payload'].get('item',{})
   if i.get('server')=='eveos_mouse' and i.get('result') and i['tool']=='ship_telemetry':
    for b in audit.unpack(i['result']['content']):
     h=b.get('shipTelemetry',{})
     if h.get('capturePath')=='printRegion':
      w.writerow([path.name,e['ordinal'],i['arguments']['action']]+[h.get(k) for k in ['capturePath','captureMs','lastPrintMs','lastHudScaleMs','samples','printRegionSamples']])
