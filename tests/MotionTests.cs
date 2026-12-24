using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
    sealed partial class Server {
        internal Map TestMotion(string action,bool record=false,int fps=5){
            lock(deviceGate){
                var args=new Map{{"action",action}};
                if(record){args["recordMotion"]=true;args["fps"]=fps;}
                var result=DirectCall("ship_telemetry",args,CancellationToken.None,null);
                var block=Json.Parse(Json.Encode(result)).AsMap().Items("content",16)[0].AsMap();
                return Json.Parse((string)block["text"]).AsMap();
            }
        }
        internal void TestBound(){lock(deviceGate)hudBound=true;}
        internal void TestPause(){lock(deviceGate)PauseTelemetry("test_pause");}
    }
    sealed class MotionTests {
        sealed class Replay:Device {
            readonly Bitmap frame;
            internal Replay(Bitmap b){Width=b.Width;Height=b.Height;frame=b;}
            public override int Dpi {get{return 120;}}
            public override void Check(){}
            public override void BeginFrame(){throw new Exception("no input source");}
            public override Bitmap Capture(){return (Bitmap)frame.Clone();}
            public override object Describe(){return new {active=true};}
            public override Map ReadCursor(){throw new Exception();}
            public override void VerifyPointer(int x,int y){throw new Exception();}
            public override bool Held(int code){return false;}
            public override void Move(int x,int y,Action beforeMove=null){throw new Exception();}
            public override void Button(int b,bool down){throw new Exception();}
            public override void Wheel(int ticks){throw new Exception();}
            public override void Key(int k,bool down){throw new Exception();}
        }
        static void Assert(bool ok,string name){
            if(!ok)throw new Exception(name);
            Console.WriteLine("PASS "+name);
        }
        static Map Summary(Map result){return result["shipTelemetry"].AsMap()["motion"].AsMap();}
        static void Timer(Bitmap frame){
            var server=new Server("mouse",new Session("mouse",new Replay(frame),true,RolePolicy.Keys(),true));
            Assert(server.TestMotion("start",true).Str("reason")=="screenshot_required","requires prior screenshot");
            server.TestBound();
            Assert(server.TestMotion("start",true,10).Str("reason")=="motion_requires_5fps","5 Hz only");
            Assert(!server.TestMotion("start")["shipTelemetry"].AsMap().ContainsKey("motion"),"opt in");
            server.TestMotion("stop");
            var start=Summary(server.TestMotion("start",true));
            string path=Path.Combine(LogFiles.DirectoryPath,"Motion","motion-"+start.Str("id")+".csv");
            using(var reader=new StreamReader(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite)))
                Assert(reader.ReadLine()!=null && reader.ReadLine()!=null,"initial row visible while recording");
            Thread.Sleep(750);
            var status=Summary(server.TestMotion("status"));
            Assert((int)status["rows"]>=3 && status.Str("state")=="recording","timer without LLM calls");
            var stop=Summary(server.TestMotion("stop"));
            var lines=File.ReadAllLines(path);
            Assert(stop.Str("state")=="stopped" && lines.Length==1+(int)stop["rows"],"stop closes CSV");
            Assert(lines.Skip(1).All(s=>s.Split(',').Length==16),"invariant fields");
            Assert((int)stop["speedSamples"]==0 && lines.Skip(1).All(s=>s.Split(',')[4]==""),"unknown is not zero");
            Assert(Summary(server.TestMotion("start",true)).Str("id")!=start.Str("id"),"fresh recording id");
            server.TestPause();
            Assert(Summary(server.TestMotion("status")).Str("state")=="paused","guard pause seals file");
            server.TestMotion("stop");
            Assert(File.ReadAllLines(path).Length==lines.Length,"no append after stop");
        }
        static void CheckSpeed(Bitmap b){
            var speed=new SpeedReader();
            double quality;
            Assert(!speed.Read(b,out quality).HasValue,"blank speed rejected");
            foreach(var line in File.ReadLines("tests/SpeedReadings.csv")){
                var fields=line.Split(',');
                var pixels=Convert.FromBase64String(fields[1]);
                for(int i=0;i<pixels.Length;i++)
                    b.SetPixel(939+i%47,966+i/47,Color.FromArgb(0,pixels[i],0));
                var value=speed.Read(b,out quality);
                Assert(value==double.Parse(fields[0],System.Globalization.CultureInfo.InvariantCulture),
                    "speed expected "+fields[0]+" read "+value+" quality "+quality.ToString("F2"));
            }
            using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,962,966,24,8);
            Assert(!speed.Read(b,out quality).HasValue,"missing units rejected");
        }
        static void CheckTransition(Bitmap b){
            var recorder=new MotionRecorder(0,null);
            var events=new ShipEvents();
            var profile=HudProfile.Load();
            foreach(long at in new long[]{0,200,400,400,1200}){
                var h=new ShipHud{Matched=true,Mwd=at<400?"active":"inactive"};
                events.Add(h,at,profile);
                recorder.Sample(b,h,events.MwdReading,at,DateTime.UtcNow,"combat",null);
            }
            recorder.Close("stopped");
            var summary=Json.Parse(Json.Encode(recorder.Summary())).AsMap();
            var path=Path.Combine(LogFiles.DirectoryPath,"Motion","motion-"+summary.Str("id")+".csv");
            var rows=File.ReadAllLines(path);
            Assert(rows.Length==5 && rows[3].Contains(",unknown,inactive,"),"MWD transition and raw value");
            Assert(rows[4].Contains(",1200,800,combat,") && (int)summary["maxGapMs"]==800,"gap and duplicate timestamps");
        }
        static void Main(string[] args){
            var temp=Path.Combine(Path.GetTempPath(),"Motion-"+Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("LOCALAPPDATA",temp);
            Thread.CurrentThread.CurrentCulture=new System.Globalization.CultureInfo("ru-RU");
            using(var b=new Bitmap(1920,1008)){Timer(b);CheckTransition(b);CheckSpeed(b);}
            if(args.Length>0 && args[0]!=""){
                var recorder=new MotionRecorder(0,null);
                var profile=HudProfile.Load();
                long t=0;
                foreach(var file in Directory.GetFiles(args[0],"*.jpg").OrderBy(x=>x)){
                    using(var b=new Bitmap(file)){
                        if(b.Width!=1920 || b.Height!=1008)continue;
                        var h=ShipHud.Read(b,profile,960,907,120);
                        recorder.Sample(b,h,h.Mwd,t,DateTime.UtcNow,"replay",null);
                        t+=200;
                    }
                }
                recorder.Close("stopped");
                var id=Json.Parse(Json.Encode(recorder.Summary())).AsMap().Str("id");
                var path=Path.Combine(LogFiles.DirectoryPath,"Motion","motion-"+id+".csv");
                Console.WriteLine(File.ReadAllText(path));
            }
            Console.WriteLine("Scratch "+temp);
        }
    }
}
