#if !CAPTURE_ONLY || !COMBAT_REFLEX
#error Offline only
#endif
using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace EveOS {
class CompareCapture {
    sealed class Replay:Device {
        readonly Bitmap source;
        public Replay(Bitmap b){source=b;Width=1920;Height=1008;}
        public override int Dpi{get{return 120;}}
        public override object Describe(){return new{};}
        public override Map ReadCursor(){return CursorSample(960,500,0,0,Width,Height,Dpi);}
        public override void BeginFrame(){}
        public override void Check(){}
        public override bool Held(int code){return false;}
        public override Bitmap Capture(){
            CombatFrameProfile.Mark("scale");
            return EveWindow.ScaleClient(source,Width,Height);
        }
        public override void Move(int x,int y,Action beforeMove=null){throw new NotSupportedException();}
        public override void Button(int button,bool down){throw new NotSupportedException();}
        public override void Key(int code,bool down){throw new NotSupportedException();}
        public override void Wheel(int ticks){throw new NotSupportedException();}
        public override void VerifyPointer(int x,int y){throw new NotSupportedException();}
    }
    static readonly Rectangle[] zones={CombatRegions.Panels,CombatRegions.Hud};
    static Map Area(string name,Rectangle r){
        return new Map{{"name",name},{"x",r.X},{"y",r.Y},{"width",r.Width},{"height",r.Height}};
    }
    internal static Bitmap Transport(Session session,bool split,out int id){
        var args=new Map{{"format","png"}};
#if BELT_COMPARE
        if(BeltCompare.Native==null)args.Add("waitForActiveMs",30000);
#endif
        if(split)args.Add("regions",new object[]{Area("panels",zones[0]),Area("hud",zones[1])});
        CombatFrameProfile.Mark("channel");
        var reply=session.Call("screenshot",args,CancellationToken.None);
        CombatFrameProfile.Mark("jsonEncode");
        var json=Json.Encode(reply);
        CombatFrameProfile.Mark("jsonParse");
        var blocks=Json.Parse(json).AsMap().Items("content",64);
        CombatFrameProfile.Mark("metaParse");
        var meta=Json.Parse((string)blocks[0].AsMap()["text"]).AsMap();
#if BELT_COMPARE
        if(!meta.ContainsKey("frameId"))throw new InvalidOperationException(Json.Encode(meta));
#endif
        id=meta.Num("frameId",1,int.MaxValue);
#if BELT_COMPARE
        if(!split){
            CombatFrameProfile.Mark("base64Decode");
            var payload=Convert.FromBase64String((string)blocks[1].AsMap()["data"]);
            CombatFrameProfile.Mark("pngDecode");
            using(var stream=new MemoryStream(payload))
            using(var image=new Bitmap(stream))
                return image.Clone(new Rectangle(0,0,image.Width,image.Height),PixelFormat.Format32bppRgb);
        }
#endif
        var result=new Bitmap(1920,1008,PixelFormat.Format32bppRgb);
        try{
            using(var g=Graphics.FromImage(result)){
                for(int i=0;i<(split?2:1);i++){
                    CombatFrameProfile.Mark("base64Decode");
                    var bytes=Convert.FromBase64String((string)blocks[i+1].AsMap()["data"]);
                    CombatFrameProfile.Mark("pngDecode");
                    using(var stream=new MemoryStream(bytes))
                    using(var part=new Bitmap(stream))
                        g.DrawImageUnscaled(part,split?zones[i].Location:Point.Empty);
                }
            }
            return result;
        }catch{result.Dispose();throw;}
    }
    static Bitmap Local(Bitmap source){
        CombatFrameProfile.Mark("scale");
        return CombatRegions.Scale(source);
    }
    static void Main(){
        string[] names={"full","regions","memory"};
        using(var scene=new Bitmap("bin/dscan-field/18-full.jpg"))
        using(var source=new Bitmap(scene,2400,1261))
        using(var reference=EveWindow.ScaleClient(source,1920,1008))
        using(var writer=new StreamWriter("arcs/combat-reflexes/movement/capture-paths.csv")){
            var session=new Session("mouse",new Replay(source),true,PilotChannel.AstraKeys(),true);
            writer.WriteLine("sample,path,"+CombatFrameProfile.Header);
            for(int i=-3;i<30;i++)for(int j=0;j<3;j++){
                int k=(i+j+3)%3,id=0;
                using(var profile=new CombatFrameProfile())
                using(var frame=k==2?Local(source):Transport(session,k==1,out id)){
                    var row=profile.Csv(id,"replay");
                    foreach(var r in zones)
                    for(int y=r.Top+5;y<r.Bottom-5;y+=17)
                    for(int x=r.Left+5;x<r.Right-5;x+=17){
                        var a=frame.GetPixel(x,y);var b=reference.GetPixel(x,y);
                        int limit=k==2?1:0;
                        if(Math.Abs(a.R-b.R)>limit||Math.Abs(a.G-b.G)>limit||Math.Abs(a.B-b.B)>limit)
                            throw new Exception(names[k]+" mismatch "+x+","+y);
                    }
                    if(i>=0)writer.WriteLine(i+","+names[k]+","+row);
                }
            }
        }
    }
}
}
