using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The test executable doubles as a stdio fixture. There is no EVE session or desktop access.
    static class HudRecorderTests
    {
        const string Sample="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/P00-hud.png";
        static readonly JavaScriptSerializer Json=new JavaScriptSerializer{MaxJsonLength=4000000};
        static void Check(bool ok,string name){
            if(!ok)throw new InvalidDataException(name);
        }
        static int Fixture(){
            string test=Environment.GetEnvironmentVariable("HUD_RECORDER_FIXTURE");
            int queries=0,n=0;
            byte[] png=File.ReadAllBytes(Sample);
            string data=Convert.ToBase64String(png);
            string line;
            while((line=Console.ReadLine())!=null){
                Map r=(Map)Json.DeserializeObject(line);
                object result;
                switch((string)r["method"]){
                    case "initialize":result=new {};break;
                    case "notifications/initialized":continue;
                    case "tools/list":
                        result=new {tools=new[]{new {name="get_window"},new {name=test=="input"?"click":"get_cursor"},new {name="screenshot"}}};
                        break;
                    case "tools/call":
                        var call=(Map)r["params"];
                        if((string)call["name"]=="get_window"){
                            queries++;
                            bool active=queries>1 && !(test=="focus" && n>0);
                            var w=new {found=true,active,minimized=false,pid=100,x=test=="move" && n>0?7:4,y=-1057,
                                width=1920,height=1008,dpi=test=="dpi"?96:120};
                            var text=Json.Serialize(new {mode="capture",sessionId="test",window=w});
                            result=new {isError=false,content=new[]{new {type="text",text}}};
                        }else{
                            Check((string)call["name"]=="screenshot","unexpected tool");
                            var a=(Map)call["arguments"];
                            var regions=(object[])a["regions"];
                            var rect=(Map)regions.Single();
                            Check((string)a["format"]=="png" && (string)rect["name"]=="Ship" &&
                                (int)rect["x"]==620 && (int)rect["y"]==602 && (int)rect["width"]==640 &&
                                (int)rect["height"]==406,"unexpected ROI");
                            n++;
                            if(test=="slow" && n==1)Thread.Sleep(650);
                            rect["bytes"]=png.Length;
                            var meta=new {mode="capture",status="observed",sessionId="test",inputEvents=test=="effect"?1:0,
                                clientWidth=1920,clientHeight=1008,dpi=120,frameId=test=="stale"?1:n,
                                receivedMonotonicMs=123+(n-1)*500+(test=="slow" && n>1?500:0),receivedUtc=DateTime.UtcNow.ToString("O"),
                                captureMs=200,encodeAndPackMs=30,regions};
                            result=new {isError=false,content=new object[]{new {type="text",text=Json.Serialize(meta)},
                                new {type="image",mimeType="image/png",data=test=="bad"?"AQID":data}}};
                        }
                        break;
                    default:return 3;
                }
                Console.WriteLine(Json.Serialize(new {jsonrpc="2.0",id=r["id"],result}));
            }
            return 0;
        }
        static void Test(string root,string name,int code,string reason,int frames){
            Environment.SetEnvironmentVariable("HUD_RECORDER_FIXTURE",name);
            string path=Path.Combine(root,name);
            int rc=new HudRecorder().Run(typeof(HudRecorderTests).Assembly.Location,path,name=="slow"?2:1);
            Check(rc==code,name+" exit code");
            if(reason==null){Check(!Directory.Exists(path),name+" should not save");return;}
            string dir=Directory.GetDirectories(path).Single();
            var report=(Map)Json.DeserializeObject(File.ReadAllText(Path.Combine(dir,"summary.json")));
            Check((string)report["reason"]==reason && (int)report["frames"]==frames,name+" summary");
            Check((int)report["inputEvents"]==(name=="effect"?1:0),name+" input events");
            var files=Directory.GetFiles(dir,"*.png");
            Check(files.Length==frames && files.All(f=>File.ReadAllBytes(f).SequenceEqual(File.ReadAllBytes(Sample))),name+" PNG");
            var rows=File.ReadAllLines(Path.Combine(dir,"frames.csv")).Skip(1).Select(r=>r.Split(',')).ToArray();
            Check(rows.Length==frames && rows.All(row=>row.Length==15 && row[14]=="0" && File.Exists(Path.Combine(dir,row[0]))),name+" CSV");
            if(name=="slow")Check((int)report["missedSlots"]==1 && (int)report["maxGapMs"]==1000 && rows[1][6]=="2","skip scheduling");
            if(name=="normal")Check((int)report["missedSlots"]==0 && rows[1][5]=="500","regular cadence");
        }
        static int Main(string[] args){
            try{
                if(args.Length==1 && args[0]=="--capture")return Fixture();
                string root=Path.Combine("bin","hud-recorder-tests",Guid.NewGuid().ToString("N"));
                Test(root,"normal",0,"duration",2);
                Test(root,"slow",0,"duration",3);
                Test(root,"focus",0,"focus_lost",1);
                Test(root,"move",1,"window_changed",1);
                Test(root,"stale",1,"stale_frame",1);
                Test(root,"bad",1,"image_size",0);
                Test(root,"effect",1,"unexpected_capture",0);
                Test(root,"input",1,null,0);
                Test(root,"dpi",1,null,0);
                Console.WriteLine("OK: 9 offline HUD recorder tests.");
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
