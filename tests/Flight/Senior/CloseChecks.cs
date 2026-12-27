using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // A real console window on a private simulation channel is closed by its cross.
    // The operator's desktop.state and the shared simulation channel stay untouched.
    static partial class SeniorProgram
    {
        [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window,uint message,IntPtr a,IntPtr b);
        static int CloseStand(string scenario,string folder)
        {
            string log=Path.Combine(folder,"stand.log");
            Action<string> note=s=>{lock(folder) File.AppendAllText(log,s+"\n");};
            using(var owner=new InputAuthority(20000,null,true)) {
                owner.Marker=note;
                var permit=new FlightPermit(owner,t=>owner.Grant("sim",1,"run",t,new Demo()),s=>{});
                var panel=new Demo();
                using(new ConsoleClose(()=>{quit=true;permit.Close();note("closed "+owner.Mode+" shift="+panel.Held(16)+" F="+panel.Held(70));})) {
                    if(scenario=="finished" || scenario=="panic-after") {owner.Grant("sim",1,"run","a",panel);owner.Pause();}
                    if(scenario=="idle-panic" || scenario=="panic-after") owner.Panic();
                    if(scenario=="granted" || scenario=="killed") owner.Grant("sim",1,"run","b",panel);
                    if(scenario=="panic-open") {owner.Grant("sim",1,"run","c",panel);owner.Panic();}
                    if(scenario=="held") {owner.Grant("sim",1,"run","d",panel);panel.Key(86,true);}
                    if(scenario=="gesture") {
                        var pilot=owner.Grant("sim",1,"run","e",panel);
                        var frame=Json.Parse(Json.Encode(pilot.Call("screenshot",new Map()))).AsMap();
                        var meta=Json.Parse((string)frame.Items("content",4)[0].AsMap()["text"]).AsMap();
                        Task.Run(()=>pilot.Call("press_key",new Map{{"sessionId",pilot.SessionId},{"sourceFrameId",meta["frameId"]},
                            {"operationId","one"},{"key","Shift+F"},{"holdMs",2000},{"waitAfterMs",0}}));
                        Require(SpinWait.SpinUntil(()=>panel.Held(70) && panel.Held(16),5000),"no key");
                    }
                    File.WriteAllText(Path.Combine(folder,"window"),GetConsoleWindow().ToInt64().ToString());
                    var time=Stopwatch.StartNew();
                    while(!quit && time.ElapsedMilliseconds<15000) Thread.Sleep(20);
                    Thread.Sleep(150);note("saved");
                }
            }
            return 0;
        }
        static void CloseChecks()
        {
            // idle, a finished order, an open grant without a gesture and an idle panic leave no marker.
            foreach(var step in new[]{"idle|0","finished|0","granted|0","idle-panic|0","panic-after|0","panic-open|1","held|1","gesture|1","killed|1","killed-idle|0"}) {
                string scenario=step.Split('|')[0];
                int expected=Int32.Parse(step.Split('|')[1]);
                string folder=Path.Combine(Path.GetTempPath(),"eveos-close-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string tmp=Environment.GetEnvironmentVariable("TMP"),temp=Environment.GetEnvironmentVariable("TEMP");
                try {
                    Environment.SetEnvironmentVariable("TMP",folder);Environment.SetEnvironmentVariable("TEMP",folder);
                    using(var child=Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
                        "--close-stand "+scenario+" \""+folder+"\"") {UseShellExecute=true,WindowStyle=ProcessWindowStyle.Hidden})) {
                        Environment.SetEnvironmentVariable("TMP",tmp);Environment.SetEnvironmentVariable("TEMP",temp);
                        string file=Path.Combine(folder,"window"),log=Path.Combine(folder,"stand.log");
                        Require(SpinWait.SpinUntil(()=>{Thread.Sleep(20);return File.Exists(file) && new FileInfo(file).Length>0;},10000),"stand "+scenario);
                        Thread.Sleep(50);
                        var time=Stopwatch.StartNew();
                        if(scenario.StartsWith("killed")) child.Kill();
                        else {
                            var window=new IntPtr(Int64.Parse(File.ReadAllText(file)));
                            Require(window!=IntPtr.Zero && PostMessage(window,0x10,IntPtr.Zero,IntPtr.Zero),"no console window "+scenario);
                        }
                        if(!child.WaitForExit(9000)) {child.Kill();Require(false,"window stayed "+scenario);}
                        string lines=File.Exists(log)?File.ReadAllText(log):"";
                        long marker=new FileInfo(Path.Combine(folder,"EveOS","Control","simulation.state")).Length;
                        Require(marker==expected,"marker "+scenario+" "+marker+" / "+lines);
                        if(!scenario.StartsWith("killed"))
                            Require(lines.Contains("closed "+(expected==0?"Paused":"Locked")) && lines.Contains("saved") && time.ElapsedMilliseconds<5000,"close "+scenario+" / "+lines);
                        if(scenario=="gesture") Require(lines.Contains("shift=False F=False") && lines.Contains("reason=input_interrupted"),"release "+lines);
                        if(scenario=="idle-panic") Require(lines.Contains("control_mark_set reason=panic order=none") &&
                            lines.Contains("control_mark_cleared reason=idle_panic_closed"),"marker cause "+lines);
                    }
                } finally {
                    Environment.SetEnvironmentVariable("TMP",tmp);Environment.SetEnvironmentVariable("TEMP",temp);
                    try { Directory.Delete(folder,true); } catch(IOException) {}
                }
            }
            Console.WriteLine("PASS / console window closed: idle, finished, open and idle-panic leave no marker; cut gesture, held key, panic during an order and a killed process keep it");
        }
    }
}
