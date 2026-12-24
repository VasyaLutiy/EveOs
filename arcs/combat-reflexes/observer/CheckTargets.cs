using System;
using System.Drawing;
using System.IO;
namespace EveOS {
class CheckTargets {
 static void Main(){
    Directory.SetCurrentDirectory("arcs/combat-reflexes");
    foreach(var folder in new[]{"field-20261222-124353-934","field-20261222-131747-160","field-20261222-131836-727"})
    foreach(var path in Directory.GetFiles("observer/"+folder,folder.EndsWith("727")?"ov-*.png":"ov-000.png")){
        using(var raw=new Bitmap(path))
        using(var area=raw.Clone(new Rectangle(0,70,644,475),System.Drawing.Imaging.PixelFormat.Format32bppRgb))
        using(var part=EveWindow.ScaleRegion(area,515,380,new Rectangle(0,0,515,380),false))
        {
            var result=Overview.Targets(part);
            if((result=="layout_unknown")==folder.EndsWith("727"))throw new Exception(folder);
            Console.WriteLine(folder+" "+Path.GetFileName(path)+" "+result);
        }
    }
 }
}
}
