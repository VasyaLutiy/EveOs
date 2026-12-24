using System;
using System.Drawing;
using EveOS;
static class DScanAngle
{
    static void Main(string[] args)
    {
        using(var panel=new Bitmap(480,240))
        using(var font=new Font("Segoe UI",14,GraphicsUnit.Pixel))
        {
            using(var g=Graphics.FromImage(panel)) {
                g.Clear(Color.Black);
                g.DrawString("Directional Scanner",font,Brushes.White,12,5);
            }
            var reference=ScanText.Read(panel,false,null,true).Reference;
            if(reference==null) throw new Exception("Missing preview reference");
            for(int y=0;y<23;y++) for(int x=0;x<160;x++) {
                var c=panel.GetPixel(x,y); int intensity=130+(c.R+2*c.G+c.B)/12;
                panel.SetPixel(x,y,Color.FromArgb(intensity,intensity,intensity));
            }
            if(ScanText.Read(panel,false,reference).HeaderMethod!="preview_match")
                throw new Exception("Expected visual fallback");
            foreach(string replacement in new[]{"","Probe Scanner","Directional","Scanner","Local"}) {
                using(var g=Graphics.FromImage(panel)) {
                    g.Clear(Color.Black);
                    g.DrawString(replacement,font,Brushes.White,12,5);
                }
                try { ScanText.Read(panel,false,reference); throw new Exception("Wrong title accepted"); }
                catch(InvalidOperationException e) { if(e.Message!="dscan_header_missing") throw; }
            }
            Console.WriteLine("PASS preview contrast fallback, missing and wrong titles rejected");
        }
        var single=ScanText.Parse(new[]{"Sabre","Astero"});
        var doubled=ScanText.Parse(new[]{"Astero","Sabre","Sabre"});
        var extra=doubled.AddedSince(single);
        if(extra.Length!=1 || extra[0]!="Sabre" || doubled.Signature==single.Signature ||
            single.Signature!=ScanText.Parse(new[]{"Astero","Sabre"}).Signature ||
            ScanText.Match("Binding Damavü")!="Blinding Damavik" ||
            ScanText.Match("Unknown")!="Unknown" || ScanText.Match("Sabre")!="Sabre")
            throw new Exception("Type normalization or duplicate count");
        Console.WriteLine("PASS reorder, duplicate, unknown and OCR spelling");
        using(var panel=new Bitmap(559,305))
        using(var g=Graphics.FromImage(panel))
        using(var f=new Font("Segoe UI",13,GraphicsUnit.Pixel))
        {
            ScanText prior=null;
            for(int i=0;i<3;i++) {
                g.Clear(Color.Black);
                g.DrawString("Directional Scanner",f,Brushes.White,12,5);
                g.DrawString("Name",f,Brushes.White,32,53);
                g.DrawString("Type",f,Brushes.White,160,53);
                g.DrawString("Distance",f,Brushes.White,380,53);
                g.DrawString(i==0?"Sabre":"Traveler",f,Brushes.White,32,74);
                g.DrawString(i==2?"Sabre":"Astero",f,Brushes.White,160,74);
                g.DrawString(i+" km",f,Brushes.White,380,74);
                g.Flush();
                var sample=ScanText.Read(panel);
                if(!sample.HeaderExcluded || sample.Basis!="type" || sample.Rows.Length!=1 ||
                    sample.Hits.Length!=(i==2?1:0) || (prior!=null && (sample.Signature!=prior.Signature)!=(i==2)))
                    throw new Exception("Type column test "+i+" "+sample.Basis+" "+sample.Signature);
                prior=sample;
            }
            Console.WriteLine("PASS header, name-only Sabre, distance noise and ship replacement");
        }
        if(args.Length==1)
        using(var window=new Bitmap(args[0]))
        using(var crop=window.Clone(new Rectangle(38,715,560,310),window.PixelFormat))
        {
            if(!ScanText.Read(crop).Angle360) throw new Exception("360 not detected in reference");
            Console.WriteLine("PASS reference 360");
        }
        foreach(string value in new[]{"360","180","90","60","30","15","5",""})
        using(var panel=new Bitmap(480,240))
        using(var g=Graphics.FromImage(panel))
        using(var font=new Font("Segoe UI",14,GraphicsUnit.Pixel))
        {
            g.Clear(Color.Black);
            g.DrawString("Directional Scanner",font,Brushes.White,12,5);
            g.DrawString("Angle "+value+"°",font,Brushes.White,270,201);
            g.Flush();
            if(ScanText.Read(panel).Angle360!=(value=="360")) throw new Exception("Incorrect angle "+value);
            Console.WriteLine("PASS angle "+value);
        }
    }
}
