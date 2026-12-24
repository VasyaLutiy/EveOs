using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Smoke
{
    static string baseline;
    static void CheckTransport()
    {
        MouseDemoChecks();
        string schema=json.Serialize(Read(Send("tools/list",new {})));
        if (baseline==null) baseline=schema;
        else Verify(baseline==schema,"identical tool schemas with and without --debug");
        string marker="PRIVATE_STDIO_MARKER";
        Call("screenshot",new {regions=new[]{new {name=marker,x=800,y=400,width=110,height=90}}});
        int source=frame;
        var cursor=Call("get_cursor",new {});
        var stale=Call("click",new {sessionId=session,operationId=marker,sourceFrameId=source,
            kind="left",x=850,y=430},true);
        Verify((string)stale["reason"]=="stale_frame","replaced source refused");
        Call("move_cursor",new {sessionId=session,cursorId=cursor["cursorId"],x=845,y=420});
        Call("screenshot",new {regions=regions});
        int request=Start("press_key",new {sessionId=session,sourceFrameId=frame,operationId=marker,
            key="F12",holdMs=2000,waitAfterMs=0,regions=regions});
        var busy=Call("get_window",new {},true);
        Notify("notifications/cancelled",new {requestId=request});
        var cancel=Result(request,true);
        Verify((string)busy["reason"]=="busy" && (string)cancel["reason"]=="cancelled" &&
            (int)State()["heldCount"]==0,"busy and cancelled over MCP, no lingering keys");
        Call("screenshot",new {regions=regions});
        Call("hover",new {sessionId=session,sourceFrameId=frame,x=865,y=440,waitAfterMs=0,regions=regions});
        Call("screenshot",new {regions=regions});
        Call("drag",new {sessionId=session,sourceFrameId=frame,x=865,y=440,toX=900,toY=440,
            operationId="diag-drag",waitAfterMs=0,regions=regions});
        Call("screenshot",new {regions=regions});
        Call("scroll",new {sessionId=session,sourceFrameId=frame,x=900,y=440,ticks=-2,
            operationId="diag-wheel",waitAfterMs=0,regions=regions});
        Call("screenshot",new {regions=regions});
        var key=Call("press_key",new {sessionId=session,sourceFrameId=frame,operationId="diag-combo",
            key="Alt+C",holdMs=35,waitAfterMs=0,regions=regions});
        Verify((bool)key["releaseSucceeded"] && (int)State()["heldCount"]==0,"all ten tools work with virtual input");
        int probe=Send("resources/list",new {});
        var unsupported=(Map)json.DeserializeObject(p.StandardOutput.ReadLine());
        Verify((int)unsupported["id"]==probe && unsupported.ContainsKey("error"),"unsupported discovery preserves protocol response");
        p.StandardInput.WriteLine(json.Serialize(new {jsonrpc="2.0",id=marker,method="tools/call",
            @params=new {name=marker,arguments=new {key=marker}}}));
        p.StandardInput.Flush();
        var rejected=(Map)json.DeserializeObject(p.StandardOutput.ReadLine());
        Verify((string)rejected["id"]==marker && rejected.ContainsKey("error"),"invalid tool rejected as JSON-RPC");
    }

    static void CheckLog(string root)
    {
        var lines=File.ReadAllLines(Directory.GetFiles(Path.Combine(root,"EveOS","Logs"),"*.jsonl").Single());
        var rows=lines.Select(l=>(Map)json.DeserializeObject(l)).ToArray();
        Verify(rows.Select((r,i)=>(int)r["seq"]==i+1 && (int)r["schema"]==1 && Equals(r["runId"],rows[0]["runId"])).All(x=>x) &&
            (string)rows[0]["backend"]=="simulation" && (string)rows[0]["version"]==EveOS.ServerVersion.Mouse &&
            (string)rows.Last()["event"]=="run.stop" && (int)rows.Last()["droppedBatches"]==0,"one simulator run, no dropped batches");
        var done=rows.Where(r=>(string)r["event"]=="call.finish").ToArray();
        Verify(rows.Count(r=>(string)r["event"]=="call.start")==done.Length && done.Length==(int)rows.Last()["calls"] &&
            done.All(r=>(string)r["delivery"]=="written" && (int)r["replyBytes"]>0 &&
                r.ContainsKey("serializeMs") && r.ContainsKey("writeMs") && r.ContainsKey("serverMs")),
            "one finish per call including reply size, delivery and timings");
        var click=done.First(r=>(string)r["tool"]=="click");
        var stamps=rows.Where(r=>Equals(r["event"],"input") && Equals(r["callId"],click["callId"]))
            .Select(r=>Convert.ToDouble(r["offsetMs"])).ToArray();
        Verify(stamps.Length==4 && (int)click["modifierLeadMs"]==120 && (int)click["modifierTailMs"]==100 &&
            stamps[1]-stamps[0]>=119.99 && stamps[3]-stamps[2]>=99.99 &&
            Math.Abs(stamps[1]-stamps[0]-Convert.ToDouble(click["modifierLeadActualMs"]))<20 &&
            Math.Abs(stamps[3]-stamps[2]-Convert.ToDouble(click["modifierTailActualMs"]))<20,
            "MCP modifier timing matches all four input stamps");
        Verify((string)click["modifier"]=="Ctrl" && (int)click["inputEvents"]==5 && (int)click["completedMoves"]==1 &&
            (int)click["imageBytes"]>0 && (int)click["regionCount"]==2 &&
            new[]{"latestFrameId","latestSourceAgeMs","moveMs","captureMs","cropMs","encodeMs","base64Ms","waitedMs"}.All(click.ContainsKey),
            "Ctrl click timings include source, input, capture, two crops and encoding");
        var stale=done.Single(r=>Equals(r["reason"],"stale_frame"));
        var move=done.Single(r=>Equals(r["tool"],"move_cursor"));
        Verify(Equals(stale["lastSourceChange"],"get_cursor") && Equals(stale["lastChangeCallId"],move["latestSourceCallId"]) &&
            new[]{"busy","cancelled","unknown_tool"}.All(reason=>done.Any(r=>Equals(r["reason"],reason))),
            "replaced source, cursor, concurrency and pre-dispatch errors linked");
        var key=done.Single(r=>Equals(r["tool"],"press_key") && r["reason"]==null);
        Verify((int)key["keyEvents"]==4 && (int)key["holdMs"]==35 && (bool)key["holdCompleted"] &&
            (int)key["heldMs"]>=35 && Equals(key["key"],"Alt+C") &&
            done.Any(r=>Equals(r["tool"],"drag") && (int)r["buttonEvents"]==2 && (int)r["completedMoves"]>0) &&
            done.Any(r=>Equals(r["tool"],"scroll") && (int)r["wheelEvents"]==2) &&
            done.Any(r=>Equals(r["tool"],"hover") && (int)r["buttonEvents"]==0),
            "hold, drag, scroll and hover telemetry");
        Verify(rows.Count(r=>Equals(r["event"],"rpc.unsupported"))==1 &&
            (int)rows.Last()["failedCalls"]==done.Count(r=>r["reason"]!=null),"discovery probes excluded from failed tool counts");
        Verify(lines.All(l=>!l.Contains("PRIVATE_STDIO_MARKER") && !l.Contains(session) && !l.Contains("image/png") &&
            !l.Contains("iVBORw0KGgo") && !l.Contains("/9j/") && !l.Contains("leftPressed")),"no raw IDs, region name, image or human button state");
    }

    static void Measure(List<double>[] series)
    {
        Read(Send("initialize",new {protocolVersion="2025-11-25"}));
        Notify("notifications/initialized",new {});
        if ((int)State()["heldCount"]!=0) throw new Exception("expected idle simulation");
        for (int i=-10;i<50;i++)
        {
            var watch=Stopwatch.StartNew();
            Call("get_cursor",new {});
            if (i>=0) series[0].Add(watch.Elapsed.TotalMilliseconds);
            watch.Restart();
            Call("screenshot",new {regions=regions});
            if (i>=0) series[1].Add(watch.Elapsed.TotalMilliseconds);
            watch.Restart();
            Call("click",new {sessionId=session,sourceFrameId=frame,operationId="bench-"+i,kind="left",
                modifier="Ctrl",x=850,y=430,regions=regions,waitAfterMs=0});
            if (i>=0) series[2].Add(watch.Elapsed.TotalMilliseconds);
        }
    }
    static int DebugCheck(bool benchmark)
    {
        var root=Path.Combine(Path.GetTempPath(),"EveOS-stdio-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string file="EveOS.MouseDemo.exe";
            if (!benchmark)
            {
                if (RunServer(file,"--simulate",CheckTransport,root)!=0) return 1;
                Verify(!Directory.Exists(Path.Combine(root,"EveOS","Logs")),"no log directory without --debug");
                if (RunServer(file,"--simulate --debug",CheckTransport,root)!=0) return 1;
                CheckLog(root);
                CombatFailures();
                string combatRoot=Path.Combine(root,"combat");
                if (RunServer(file,"--simulate --combat --debug",CombatTransport,combatRoot)!=0) return 1;
                CombatLog(combatRoot);
                return 0;
            }
            var times=Enumerable.Range(0,2).Select(x=>Enumerable.Range(0,3).Select(y=>new List<double>()).ToArray()).ToArray();
            foreach (int mode in new[]{0,1,1,0})
                if (RunServer(file,mode==0?"--simulate":"--simulate --debug",()=>Measure(times[mode]),root)!=0) return 1;
            string[] labels={"get_cursor","two crops","Ctrl+click"};
            for (int tool=0;tool<3;tool++)
                for (int mode=0;mode<2;mode++)
                {
                    var a=times[mode][tool];
                    a.Sort();
                    Console.WriteLine("{0} debug={1} n={2} p50={3:F3} ms p95={4:F3} ms",labels[tool],mode,a.Count,
                        (a[49]+a[50])/2,a[94]);
                }
            var ends=Directory.GetFiles(Path.Combine(root,"EveOS","Logs")).Select(path=>(Map)json.DeserializeObject(File.ReadLines(path).Last())).ToArray();
            Verify(ends.Length==2 && ends.All(r=>(int)r["droppedBatches"]==0 && (int)r["failedCalls"]==0),"benchmark runs without lost events or failed calls");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAIL "+ex.Message); return 1; }
        finally { Directory.Delete(root,true); }
    }
}
