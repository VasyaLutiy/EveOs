from pathlib import Path
import os,subprocess,tempfile
here=Path(__file__).resolve().parent
root=here.parents[3]
senior=root/'pilot-control/senior'
os.chdir(here)
with tempfile.TemporaryDirectory() as tmp:
    tmp=Path(tmp)
    bus=tmp/'EventBus.cs'
    text=(senior/'EventBus.cs').read_text(encoding='utf-8-sig')
    text=text.replace('Topics={','Topics={"overview.attention",',1).replace('internal string Begin(','''
        internal void TestEmit(string generation,object x){
            lock(gate)if(run!=null && run==generation && !stopped)
                Publish("overview.attention","archive",x,"normal");
        }
        internal string Begin(''',1)
    bus.write_text(text,encoding='utf-8-sig')
    line=next(x for x in (root/'cmd_runners/flight/Run-Flight.cmd').read_text().splitlines() if 'csc.exe' in x)
    args=[s.replace('"','').replace('%WINDIR%',os.environ['WINDIR']) for s in line.split() if not s.startswith(('/main:','/out:','pilot-control/senior','pilot-control\\senior'))]
    exe=tmp/'Replay.exe'
    # csc must see /out and /main before any sources, regardless of Flight's file count.
    sources=[here/'AttentionCheck.cs',bus]+[p for p in senior.glob('*.cs') if p.name!='EventBus.cs']
    subprocess.run([args[0],'/main:EveOS.AttentionCheck','/out:'+str(exe)]+args[1:]+sources,cwd=root,check=True)
    subprocess.run([exe],check=True)
