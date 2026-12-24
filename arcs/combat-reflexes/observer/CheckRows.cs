using System;
using System.IO;
using System.Drawing;
using System.Linq;
namespace EveOS {
class CheckRows {
 static void Main(){
    Directory.SetCurrentDirectory("arcs/combat-reflexes");
    foreach(var p in Directory.GetDirectories("observer","field-*")){
        string expected=p.Contains("113926")?"448:4681/-105":p.Contains("113949")?"448:2902/20":p.Contains("105434")||p.Contains("105705")?"":null;
        // An interrupted recording can contain just the CSV header. Required cases must still have an image.
        if(expected==null && !File.Exists(p+"/overview.png") && File.Exists(p+"/samples.csv")){
            var lines=File.ReadLines(p+"/samples.csv").Where(s=>!String.IsNullOrWhiteSpace(s)).Take(2).ToArray();
            if(lines.Length==1 && lines[0].StartsWith("slot,utc,",StringComparison.Ordinal)){
                Console.WriteLine("Empty recording: "+p);
                continue;
            }
        }
        using(var b=new Bitmap(p+"/overview.png"))
        using(var part=EveWindow.ScaleRegion(b,515,380,new Rectangle(0,0,515,380),false))
            {
                if(expected==null){Console.WriteLine(p+" "+Overview.ScanRows(part));continue;}
                var actual=Overview.ScanRows(part);
                if(actual!=expected)throw new Exception(p+" "+actual);
                Console.WriteLine(p+" "+actual);
                using(var shifted=new Bitmap(515,380)){
                    using(var g=Graphics.FromImage(shifted))g.DrawImageUnscaled(part,0,-38);
                    if(Overview.ScanRows(shifted)!=expected.Replace("448:","410:"))throw new Exception("shift");
                }
            }
    }
    string dir="../preflight-calibration/drone-astero-317-20261221/";
    foreach(var item in Json.Parse(File.ReadAllText(dir+"calibration.json")).AsMap().Items("samples",64)){
        var m=item.AsMap();
        using(var b=new Bitmap(dir+m.Str("file"))){
            var r=DroneReading.Read(b);
            if(r.Bay!=(int)m["bay"]||r.Space!=(int)m["space"])throw new Exception(m.Str("file"));
            Console.WriteLine(m.Str("file")+" "+r.Bay+"/"+r.Space);
        }
    }
    using(var black=new Bitmap("observer/field-20261222-114427-508/drones.png")){try{var r=DroneReading.Read(black);Console.WriteLine("field "+r.Bay+"/"+r.Space);}catch(InvalidOperationException e){Console.WriteLine(e.ToString());}}
    using(var b=new Bitmap("bench/drones.jpg")){
      try{var a=DroneReading.Read(b);Console.WriteLine("JPEG "+a.Bay+"/"+a.Space);}catch(InvalidOperationException e){Console.WriteLine("JPEG: "+e.Message);}
    }
 }
}
}
