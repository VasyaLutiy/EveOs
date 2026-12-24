#if !CAPTURE_ONLY || !BELT_COMPARE
#error Passive only
#endif
using System;
using System.Drawing;
using System.IO;
namespace EveOS {
class BeltCompare {
    internal static Bitmap Native;
    static void Main(string[] args){
        var session=new Session("capture",0);
        bool probe=args.Length==0 || args[0]=="--probe";
        int id;
        if(probe){
            using(var image=CompareCapture.Transport(session,false,out id))
            using(Native){
                Console.WriteLine(Native.Size);
                using(var panel=image.Clone(CombatRegions.Panels,image.PixelFormat))panel.Save("bin/belt-panel.png");
                using(var hud=image.Clone(new Rectangle(815,742,290,75),image.PixelFormat))hud.Save("bin/belt-motion.png");
                if(args.Length==2){
                    var check=new CombatVision(args[1],"probe",Console.WriteLine);
                    int range;
                    using(var crop=image.Clone(new Rectangle(815,742,290,75),System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                        Console.WriteLine(check.ReadMovement(crop,args[1].Replace(" ",""),out range)+" "+range);
                    Console.WriteLine(check.ProbeLock(image,CombatVision.ItemLeft(image)));
                }
            }
            return;
        }
        var vision=new CombatVision(args[0],"belt",s=>{});
        CombatNumbers.Warm();
        string path="arcs/combat-reflexes/movement/belt-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".csv";
        Console.WriteLine(path);
        using(var w=new StreamWriter(path)){
            w.AutoFlush=true;
            w.WriteLine("sample,path,"+CombatFrameProfile.Header+",distance,r1,r2,r3,lockProbe,modeProbe,rangeProbe,observation");
            for(int i=-3;i<60;i++){
                using(var p=new CombatFrameProfile())
                using(var b=CompareCapture.Transport(session,false,out id))
                using(Native){
                    Record(w,p,b,vision,i,id,"full",args[0]);
                    using(var local=new CombatFrameProfile()){
                        CombatFrameProfile.Mark("scale");
                        using(var r=CombatRegions.Scale(Native))Record(w,local,r,vision,i,id,"memory",args[0]);
                    }
                }
            }
        }
    }
    static void Record(StreamWriter w,CombatFrameProfile p,Bitmap b,CombatVision v,int i,int id,string mode,string target){
        var data=v.Read(b);
        string row=p.Csv(id,data==null?v.Reason:"ok");
        int x=CombatVision.ItemLeft(b);
        int range;
        string movement;
        using(var crop=b.Clone(new Rectangle(815,742,290,75),System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            movement=v.ReadMovement(crop,target.Replace(" ",""),out range);
        if(i>=0)w.WriteLine(i+","+mode+","+row+","+(x==0?0:CombatVision.SelectedDistance(b,x))+","+
            CombatNumbers.Radial(b,230)+","+CombatNumbers.Radial(b,249)+","+CombatNumbers.Radial(b,268)+
            ","+v.ProbeLock(b,x)+","+movement+","+range+",\""+Json.Encode(data).Replace("\"","\"\"")+"\"");
    }
}
}
