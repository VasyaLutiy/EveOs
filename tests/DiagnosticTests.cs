using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using EveOS;
using Map=System.Collections.Generic.Dictionary<string,object>;

// A fake device lets the tests interrupt individual input events without touching the desktop.
static class DiagnosticTests
{
    const string Marker="TEST_PRIVATE_0568";
    static Map[] Rows(string root)
    {
        return Directory.GetFiles(root,"*.jsonl").OrderBy(x=>x).SelectMany(path=>File.ReadAllLines(path))
            .Select(line=>Json.Parse(line).AsMap()).ToArray();
    }
    static Map RunCall(Session s,DebugLog log,string name,Map args,bool error=false,
        CancellationToken token=default(CancellationToken))
    {
        var trace=log.Begin(name,args,Stopwatch.GetTimestamp());
        var response=Json.Parse(Json.Encode(s.Call(name,args,token,trace))).AsMap();
        if (trace!=null) { trace.Delivery="written"; trace.Finish(); }
        var r=Json.Parse((string)response.Items("content",9)[0].AsMap()["text"]).AsMap();
        if ((bool)response["isError"]!=error) throw new Exception("unexpected diagnostic test result "+r.Get("reason"));
        return r;
    }
    static Map Prepare(Session s,DebugLog log)
    {
        var a=new Map {{"regions",new object[]{new Map {
            {"name",Marker},{"x",900},{"y",200},{"width",120},{"height",100}
        }}}};
        var image=RunCall(s,log,"screenshot",a);
        a["sessionId"]=s.Id; a["sourceFrameId"]=image["frameId"]; a["operationId"]=Marker+image["frameId"];
        a["kind"]="left"; a["modifier"]="Ctrl"; a["x"]=927; a["y"]=259; a["waitAfterMs"]=0;
        return a;
    }
    static Session Create(PointerTests.Fake device)
    {
        return new Session("mouse",device,true,new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"}));
    }
    internal static void Run(Action<bool,string> verify)
    {
        string root=Path.Combine(Path.GetTempPath(),"EveOS-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var f=new PointerTests.Fake {AllowKeys=true,AllowButtons=true};
            var s=Create(f);
            using (var log=new DebugLog(s,root))
            {
                var args=Prepare(s,log);
                f.X+=16; f.Y+=2;
                RunCall(s,log,"click",args,true);
                f.X-=16; f.Y-=2;
                args=Prepare(s,log);
                f.Focus=false;
                RunCall(s,log,"click",args,true);
                f.Focus=true;
                args=Prepare(s,log);
                args["x"]=935; f.Obstructed=true;
                RunCall(s,log,"click",args,true);
                f.Obstructed=false;
                var dpi=log.Begin("screenshot",null,Stopwatch.GetTimestamp());
                dpi.DpiChange(120,96);
                dpi.Fail("focus_or_geometry_changed",null,false,false);
                dpi.Delivery="written"; dpi.Finish();
                verify(f.Keys=="" && f.Buttons=="" && f.Moves==0,"guard diagnostics do not cause input");
                args=Prepare(s,log);
                using (var cts=new CancellationTokenSource())
                {
                    f.OnKey=delegate(int code,bool down) { if (down) cts.Cancel(); };
                    RunCall(s,log,"click",args,true,cts.Token);
                    f.OnKey=null;
                }
                verify(f.Keys=="+17-17" && f.Buttons=="","diagnostics preserve cancellation between Ctrl and button");
                args=Prepare(s,log);
                f.FailCapture=true;
                RunCall(s,log,"click",args,true);
                f.FailCapture=false;
                RunCall(s,log,"click",args,true);
                verify(f.Buttons=="+1-1" && f.OwnedModifier==0,"no retry after capture failure");
                args=Prepare(s,log);
                f.OnButton=delegate(bool down) { if (!down) throw new Win32Exception(6,Marker); };
                f.OnKey=delegate(int code,bool down) { if (!down) throw new Win32Exception(87,Marker); };
                RunCall(s,log,"click",args,true);
                verify(s.Halted && s.ReleaseFailed && f.Trace==null,"both failed releases halt and detach trace");
            }
            var rows=Rows(root);
            var guards=rows.Where(r=>r.Str("event")=="guard.failed").ToArray();
            var finishes=rows.Where(r=>r.Str("event")=="call.finish").ToArray();
            var errors=File.ReadAllLines(Path.Combine(root,ErrorLog.FileName)).Select(line=>Json.Parse(line).AsMap()).ToArray();
            verify(errors.Length==guards.Length && errors.All(e=>e.Get("reason")!=null) &&
                errors.Any(e=>Equals(e.Get("detail"),"focus_lost")) &&
                errors.Any(e=>Equals(e.Get("inputEvents"),2) && Equals(e.Get("releaseSucceeded"),false)) &&
                !Json.Encode(errors).Contains(Marker),"error.log contains one sanitized row per failure with effects");
            var pos=guards.Single(r=>Equals(r.Get("detail"),"cursor_changed"));
            verify(Json.Encode(pos["expected"])=="[927,259]" && Json.Encode(pos["actual"])=="[943,261]" &&
                guards.Any(r=>Equals(r.Get("detail"),"focus_lost")) && guards.Any(r=>r.Str("reason")=="point_obstructed") &&
                guards.Any(r=>Equals(r.Get("detail"),"dpi_changed") && (int)r["expected"]==120 && (int)r["actual"]==96),
                "cursor delta, focus, obstruction and DPI are distinguishable");
            var cancelled=finishes.Single(r=>Equals(r["reason"],"cancelled"));
            verify((int)cancelled["keyEvents"]==2 && (int)cancelled["buttonEvents"]==0 &&
                cancelled.Str("cleanup")=="released","cancelled command records only owned releases");
            var failed=finishes.Single(r=>Equals(r["reason"],"empty_or_failed_capture"));
            var duplicate=finishes.Single(r=>Equals(r["reason"],"operation_already_seen"));
            verify(failed.Str("status")=="unconfirmed" && failed.Str("stage")=="capture" &&
                (int)failed["inputEvents"]==4 && (int)duplicate["inputEvents"]==0 &&
                Equals(duplicate["operationCallId"],failed["callId"]),"duplicate links to unconfirmed call without logging client IDs");
            var last=finishes.Last();
            var events=rows.Where(r=>r.Str("event")=="input" && Equals(r["callId"],last["callId"])).ToArray();
            verify(String.Join(",",events.Select(r=>r.Str("action")))=="key.down,button.down,button.up,key.up" &&
                (int)events[2]["win32"]==6 && (int)events[3]["win32"]==87 && !(bool)events[2]["sent"] && !(bool)events[3]["sent"] &&
                (bool)last["halted"] && last.Str("cleanup")=="failed" && (int)last["inputAttempts"]==4 &&
                (int)last["inputEvents"]==2,"failed button and key releases retain order and both Win32 codes");
            string all=Json.Encode(rows);
            verify(!all.Contains(Marker) && !all.Contains(s.Id) && !all.Contains("image/jpeg") &&
                !all.Contains("base64,"),"no secret, session ID, image or exception text in debug file");
            var quiet=Path.Combine(root,"quiet");
            s=Create(new PointerTests.Fake {AllowKeys=true,AllowButtons=true});
            using(var log=new DebugLog(s,quiet,errorsOnly:true)){
                RunCall(s,log,"get_window",new Map());
                var request=Prepare(s,log);
                request.Remove("kind");request.Remove("modifier");
                RunCall(s,log,"hover",request,true);
            }
            string rejection=File.ReadAllLines(Path.Combine(quiet,ErrorLog.FileName)).Single();
            var hover=Json.Parse(rejection).AsMap();
            verify(Rows(quiet).Length==0 && hover.Str("tool")=="hover" &&
                hover.Str("unexpectedField")=="operationId" && Equals(hover["inputEvents"],0) &&
                !rejection.Contains(Marker) && !rejection.Contains(s.Id),"error-only mode omits successes and private values");
            Loading(root,verify);
        }
        finally { Directory.Delete(root,true); }
    }
    static void Loading(string root,Action<bool,string> verify)
    {
        var f=new PointerTests.Fake {AllowKeys=true,AllowButtons=true};
        var s=Create(f);
        var dir=Path.Combine(root,"slow");
        using (var paused=new ManualResetEvent(false))
        using (var resume=new ManualResetEvent(false))
        using (var log=new DebugLog(s,dir,capacity:4,beforeWrite:delegate { paused.Set(); resume.WaitOne(5000); }))
        {
            try
            {
                var args=Prepare(s,log);
                verify(paused.WaitOne(2000),"test writer paused");
                for (int i=0;i<20;i++) RunCall(s,log,"get_window",new Map());
                RunCall(s,log,"click",args);
                verify(log.Dropped>0 && f.Buttons=="+1-1" && f.Keys=="+17-17" && f.Owned==0 &&
                    f.OwnedModifier==0,"saturated queue never blocks normal input or cleanup");
                args=Prepare(s,log);
                f.OnButton=delegate(bool down) { if (!down) throw new Win32Exception(6,Marker); };
                RunCall(s,log,"click",args,true);
                verify(f.OwnedModifier==0 && s.Halted,"Ctrl released even with stuck button and blocked writer");
            }
            finally { resume.Set(); }
        }
        var rows=Rows(dir);
        verify((int)rows.Last()["droppedBatches"]>0 && rows.Any(r=>Equals(r.Get("cleanup"),"failed")),
            "reserve keeps failure and records dropped batches");
        var bad=Path.Combine(root,"blocked");
        File.WriteAllText(bad,Marker);
        var stderr=Console.Error;
        var output=new StringWriter();
        s=Create(new PointerTests.Fake {AllowKeys=true,AllowButtons=true});
        try
        {
            Console.SetError(output);
            using (var log=new DebugLog(s,bad))
            {
                verify(SpinWait.SpinUntil(()=>log.Disabled,2000),"unavailable directory disables logging");
                var args=Prepare(s,log);
                verify((int)RunCall(s,log,"click",args)["completedClicks"]==1,"input still works after writer failure");
            }
        }
        finally { Console.SetError(stderr); }
        verify(output.ToString().Trim().Split('\n').Length==1 && output.ToString().Contains("disabled") &&
            !output.ToString().Contains(bad),"single sanitized stderr warning");
        dir=Path.Combine(root,"rotate");
        using (var log=new DebugLog(s,dir,segmentBytes:750))
            for (int i=0;i<12;i++) RunCall(s,log,"get_window",new Map());
        var segments=Directory.GetFiles(dir);
        verify(segments.Length>3 && Rows(dir).Select((r,i)=>(int)r["seq"]==i+1).All(x=>x),
            "multiple segments, intact lines, monotonic sequence");
        using (var log=new DebugLog(s,dir,closedBytes:2100)) { }
        verify(Directory.GetFiles(dir).Sum(path=>new FileInfo(path).Length)<=2100,"closed byte budget enforced");
        foreach (var path in Directory.GetFiles(dir)) File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-8));
        var sentinel=Path.Combine(dir,"eveos-20260101T000000000Z-"+Guid.NewGuid().ToString("N")+"-000001.jsonl");
        File.WriteAllText(sentinel,Marker+"\n");
        File.SetLastWriteTimeUtc(sentinel,DateTime.UtcNow.AddDays(-8));
        // Wait for startup pruning to finish before inspecting the directory.
        // A file can vanish between enumeration and FileInfo.Length.
        using (var ready=new ManualResetEvent(false))
        using (var log=new DebugLog(s,dir,beforeWrite:delegate { ready.Set(); }))
        {
            RunCall(s,log,"get_window",new Map());
            verify(ready.WaitOne(3000) && Directory.GetFiles(dir).Length==2 &&
                Directory.GetFiles(dir).Any(x=>x!=sentinel && new FileInfo(x).Length>0),
                "old logs removed and unrelated file retained");
            using (var second=new DebugLog(s,dir,closedBytes:0)) { }
            verify(Directory.GetFiles(dir).Length==2 && File.ReadAllText(sentinel)==Marker+"\n",
                "parallel pruning skips active log and foreign file");
        }
    }
}
