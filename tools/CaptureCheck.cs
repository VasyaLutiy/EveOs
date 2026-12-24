using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string, object>;

// Started explicitly by the operator on the same desktop as the client.
// Read-only test, no desktop fallback. Only numeric/timing results go to disk.
class CaptureCheck
{
    static readonly JavaScriptSerializer json=new JavaScriptSerializer {MaxJsonLength=64000000};
    static readonly string root=AppDomain.CurrentDomain.BaseDirectory;
    static Process child;
    static int next;
    static Map Rpc(string method, object fields)
    {
        var req=new Map {{"jsonrpc","2.0"},{"method",method},{"params",fields}};
        bool ack=method=="notifications/initialized";
        if(!ack) req["id"]=++next;
        child.StandardInput.WriteLine(json.Serialize(req));
        child.StandardInput.Flush();
        if(ack) return null;
        var line=child.StandardOutput.ReadLineAsync();
        if(!line.Wait(12000) || line.Result==null) throw new Exception("timeout_or_disconnect");
        var response=(Map)json.DeserializeObject(line.Result);
        if(response.ContainsKey("error") || (int)response["id"]!=next) throw new Exception("protocol_error");
        return (Map)response["result"];
    }
    static object[] Call(string name, object args, out Map info)
    {
        var result=Rpc("tools/call",new {name=name,arguments=args});
        var content=(object[])result["content"];
        info=(Map)json.DeserializeObject((string)((Map)content[0])["text"]);
        if ((bool)result["isError"]) throw new Exception((string)info["reason"]);
        if ((string)info["mode"]!="capture") throw new Exception("wrong_server_mode");
        return content;
    }
    static void VerifyImage(object value,int width,int height)
    {
        var item=(Map)value;
        if((string)item["type"]!="image") throw new Exception("image_missing");
        using(var data=new MemoryStream(Convert.FromBase64String((string)item["data"])))
        using(var bmp=new Bitmap(data))
            if(bmp.Width!=width || bmp.Height!=height) throw new Exception("invalid_image_size");
    }
    static void Run(Map report,bool diagnose)
    {
        Rpc("initialize",new {protocolVersion="2025-11-25",capabilities=new {},clientInfo=new {name="CaptureCheck",version="1"}});
        Rpc("notifications/initialized",new {});
        var tools=(object[])Rpc("tools/list",new {})["tools"];
        var names=new System.Collections.Generic.HashSet<string>();
        foreach(var tool in tools) names.Add((string)((Map)tool)["name"]);
        if (tools.Length!=3 || !names.SetEquals(new [] {"get_window","get_cursor","screenshot"}))
            throw new Exception("unexpected_tools");
        var wait=Stopwatch.StartNew();
        Map w;
        for(;;)
        {
            Map obs;
            Call("get_window",new {},out obs);
            w=(Map)obs["window"];
            if(diagnose)
            {
                report["windowFound"]=w["found"]; report["active"]=w["active"];
                if(w.ContainsKey("reason")) report["reason"]=w["reason"];
                return;
            }
            if ((bool)w["found"] && (bool)w["active"] && !(bool)w["minimized"]) break;
            if(wait.Elapsed.TotalSeconds>60) throw new Exception(w.ContainsKey("reason") ? (string)w["reason"] : "no_active_eve_window");
            Thread.Sleep(300);
        }
        int width=(int)w["width"],height=(int)w["height"];
        report["clientWidth"]=width; report["clientHeight"]=height; report["dpi"]=w["dpi"];
        Thread.Sleep(500);
        Map full;
        var timer=Stopwatch.StartNew();
        var content=Call("screenshot",new {format="jpeg"},out full);
        report["fullRoundtripMs"]=timer.ElapsedMilliseconds;
        VerifyImage(content[1],width,height);
        report["fullCaptureMs"]=full["captureMs"];
        report["fullPackMs"]=full["encodeAndPackMs"];
        int a=Math.Min(width/2,480),b=Math.Min(height/2,210);
        var regions=new [] {new {name="center",x=(width-a)/2,y=(height-b)/2,width=a,height=b},
                             new {name="lower",x=(width-a)/2,y=height-b,width=a,height=b}};
        Map crops;
        timer.Restart();
        content=Call("screenshot",new {format="png",regions=regions},out crops);
        report["pairRoundtripMs"]=timer.ElapsedMilliseconds;
        if(content.Length!=3 || (int)crops["frameId"]<=(int)full["frameId"]) throw new Exception("wrong_frame");
        VerifyImage(content[1],a,b); VerifyImage(content[2],a,b);
        report["pairCaptureMs"]=crops["captureMs"]; report["pairPackMs"]=crops["encodeAndPackMs"];
        report["cropWidth"]=a; report["cropHeight"]=b;
        report["result"]="ok";
    }
    static int Main(string[] args)
    {
        bool diagnose=args.Length>0 && args[0]=="--diagnose";
        Console.OutputEncoding=new UTF8Encoding(false);
        if(!diagnose) Console.WriteLine("EveOS | Только чтение. Переключись в EVE на 5 секунд. Ожидание до 60 с.");
        var report=new Map {{"utc",DateTime.UtcNow.ToString("O")},{"mode","capture"}};
        var start=new ProcessStartInfo(Path.Combine(root,"EveOS.exe"),"--capture"){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardOutputEncoding=new UTF8Encoding(false)};
        try
        {
            using(child=Process.Start(start))
            {
                try { Run(report,diagnose); }
                finally { child.StandardInput.Close(); if(!child.WaitForExit(1500)) child.Kill(); }
            }
        }
        catch(Exception e) { report["result"]="failed"; report["reason"]=e.Message; }
        string text=json.Serialize(report);
        Console.WriteLine(text);
        if(!diagnose)
        {
            string path=Path.Combine(root,"capture-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+".json");
            File.WriteAllText(path,text,new UTF8Encoding(false));
            Console.WriteLine("Проверка завершена. Сохранены только показатели. Можно закрыть окно.");
            Thread.Sleep(4000);
        }
        return report.ContainsKey("result") && (string)report["result"]=="failed" ? 1:0;
    }
}
