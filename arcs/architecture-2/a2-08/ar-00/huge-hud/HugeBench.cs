using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Tesseract;
using Header=EveOS.HugeOverview.Header;

namespace EveOS {
    static partial class HugePanelReader {
        const string Cache="bin/motion-ocr/";
        static void Main(string[] args){
            System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
            Root=args[0];
            var lib=Assembly.LoadFrom(Path.GetFullPath(Cache+"package/lib/net48/Tesseract.dll"));
            AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>e.Name==lib.FullName?lib:null;
            try{
                if(args.Length==4){Prepare();ShadowPanel(args[3]);}
                else Run(int.Parse(args[1]),args[2]=="1");
            }
            catch(InvalidDataException error){Console.Error.WriteLine(error.Message);Environment.ExitCode=1;}
        }
        static TesseractEngine engine;
        static string OCR(Raster b,int x,int y,int w,int h,string chars,int floor=0,int zoom=4){
            if(x<0 || x+w>b.w || y<0 || y+h>b.h)return "";
            using(var img=new Bitmap(w,h))
            using(var high=new Bitmap(w*zoom+32,h*zoom+32)){
                int hits=0;
                for(int j=0;j<h;j++){
                    int bg=floor>0?floor:b.G(x,y+j);
                    for(int i=0;i<w;i++){
                        int d=Math.Max(0,b.G(x+i,y+j)-bg);
                        if(d>55)hits++;
                        int v=255-Math.Min(255,2*d);
                        img.SetPixel(i,j,Color.FromArgb(v,v,v));
                    }
                }
                if(hits<80)return "";
                using(var g=Graphics.FromImage(high)){
                    g.Clear(Color.White);g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode=PixelOffsetMode.Half;
                    g.DrawImage(img,new Rectangle(16,16,w*zoom,h*zoom),0,0,w,h,GraphicsUnit.Pixel);
                }
                engine.SetVariable("tessedit_char_whitelist",chars);
                using(var pix=PixConverter.ToPix(high))
                using(var page=engine.Process(pix,PageSegMode.SingleLine))return page.GetText().Trim();
            }
        }
        static string ShipSpeed(Raster b,Point c){
            // The black speed plate expands to the left when the rendered string gets longer.
            if(c.X<145)return "";
            int left=c.X-101;
            while(left>c.X-145 && b.G(left,c.Y+54)<32)left--;
            if(c.X-left<129 || c.X-left>=145)return "";
            return Number(Split(b,left+2,c.Y+55,c.X-99-left,14,10,49),false,true);
        }
        static string Mode(Raster b,Point c){
            // The caption moves vertically when a second status icon appears.
            foreach(int dy in new[]{-230,-212}){
                string caption=OCR(b,c.X-121,c.Y+dy-12,242,24,"",92,3);
                if(caption=="Keeping at Range" || caption=="Orbiting")return caption;
            }
            return "";
        }
        static string[] Ship(Bitmap hud){
            if(hud==null)return new[]{"","","",""};
            var b=new Raster(hud);
            var c=Ring(b);
            if(c.IsEmpty)return new[]{"","","",""};
            string mode=Mode(b,c);
            string[] ranges=mode==""?new string[0]:new[]{-206,-188}.Select(dy=>Setpoint(b,c,dy)).Where(s=>s!="").ToArray();
            return new[]{c.X+"/"+c.Y,ShipSpeed(b,c),mode,ranges.Length==1?ranges[0]:""};
        }
        static string Starts(Raster b,Header a){
            var cols=new[]{34,99,189,257,326,374,429,a.Name=="G"?466:479,520};
            var starts=new List<string>();
            for(int i=1;i<cols.Length;i++){
                int left=a.Left+cols[i-1],right=a.Left+cols[i];
                while(left<right && !Enumerable.Range(a.Row-24,11).Any(y=>b.G(left,y)>65))left++;
                starts.Add(left==right?"?":left.ToString());
            }
            return string.Join("/",starts);
        }
        static List<string> Survey(string id,Bitmap panel,Bitmap hud,bool details){
            var b=new Raster(panel);var a=Locate(b);
            var rows=new List<string>();
            if(a==null)return rows;
            int x=a.Left,y=a.Row;
            string selected=Selected(b,x,y);
            string[] ship=Ship(hud);
            if(details)Console.WriteLine("{0} ref={1} score={2:F3} columns={3}",id,a.Name,a.Score,Starts(b,a));
            for(int row=y;row+8<b.h;row+=19){
                if(!Red(b,x,row))continue;
                string values=string.Join(",",id,x,row,Distance(b,x,row),Velocity(b,x,row,false),Velocity(b,x,row,true),selected,string.Join(",",ship));
                rows.Add(values);
                if(details)Console.WriteLine(values);
            }
            return rows;
        }
        static void CheckShadowShapes(){
            using(var b=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(b)){
                    g.DrawRectangle(Pens.Red,1391,223,14,14);
                    foreach(var brush in new[]{Brushes.Black,Brushes.Red,Brushes.White}){
                        g.FillRectangle(brush,1394,227,9,7);
                        Require(ShadowShape(b,230)==NpcIcon.Unknown,"box");
                    }
                    g.FillRectangle(Brushes.Black,1394,227,9,7);
                    g.DrawPolygon(Pens.Red,new[]{new Point(1398,227),new Point(1394,232),new Point(1402,232)});
                    Require(ShadowShape(b,230)==NpcIcon.Unknown,"outline");
                    using(var players=new Bitmap("arcs/combat-reflexes/observer/field-20261222-132555-700/ov-000.png"))
                        for(int i=0;i<14;i++){
                            g.DrawImage(players,new Rectangle(1393,225,11,11),24,103+24*i,14,14,GraphicsUnit.Pixel);
                            Require(ShadowShape(b,230)==NpcIcon.Unknown,"player "+i);
                        }
                }
            }
        }
        internal static void PrepareShadow(string root){
            Root=root;
            Prepare();
        }
        // Independent observation. Never infer continuous tracking from isolated screenshots.
        static TargetSelector.Decision ShadowPanel(string path){
            using(var panel=new Bitmap(path)){
                int? selectedKm;
                var contacts=ShadowRows(panel,out selectedKm);
                var decision=new TargetSelector().Observe(contacts,0);
                Console.WriteLine(Json.Encode(new {panel=Path.GetFileName(path),selectedKm,
                    shadow=decision.Report(contacts)}));
                return decision;
            }
        }
        static void Production(Bitmap panel,Bitmap hud){
            // Only these two ROIs have pixels. All measurements here are local to these ROIs.
            using(var frame=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(frame)){
                    g.DrawImage(panel,1376,0,panel.Width,panel.Height);
                    g.DrawImage(hud,620,602,hud.Width,hud.Height);
                }
                var profile=HudProfile.Load();
                var h=ShipHud.Read(frame,profile,frame.Width/2+profile.Offset,frame.Height-profile.Bottom,120);
                var c=Ring(new Raster(hud));
                Console.WriteLine("Monitor at new center {0}",ShipHud.Read(frame,profile,620+c.X,602+c.Y,120).Reason);
                double confidence;
                Console.WriteLine("Monitor HUD {0}, legacy speed [{1}]",h.Reason,new SpeedReader().Read(frame,out confidence));
                foreach(int y in new[]{226,245,229,248})
                    Console.WriteLine("Legacy y={0} d=[{1}] v=[{2}] r=[{3}]",y,CombatNumbers.OverviewDistance(frame,y,true),
                                      CombatNumbers.OverviewSpeed(frame,y,true,false),CombatNumbers.OverviewSpeed(frame,y,true,true));
            }
        }
        static void CheckArchive(){
            // Remove all digit templates from the image under test, including its other rows.
            var all=bank;
            int exact=0,wrong=0,missing=0,originalExact=0,originalWrong=0;
            foreach(string line in File.ReadLines(Path.Combine(Root,"../radial-ocr/rows.csv")).Skip(1)){
                var fields=line.Split(',');
                bank=all.Where(g=>g.source!=fields[1]).ToList();
                using(var im=new Bitmap(fields[1])){
                    var b=new Raster(im);
                    int left=1746-int.Parse(fields[2]);
                    for(int i=0;i<3;i++){
                        int row=226+19*i-int.Parse(fields[3]);
                        string expected=fields[4+i];
                        string original=Number(Split(b,left,row-7,52,15),true);
                        string result=Cell(b,left,row,52,true);
                        if(result=="")missing++;
                        else if(result==expected)exact++;
                        else {
                            wrong++;
                            Console.WriteLine("Archive mismatch {0} row={1}: {2} vs {3}",Path.GetFileName(fields[1]),i+1,result,expected);
                        }
                        if(original==expected)originalExact++;
                        else if(original!="")originalWrong++;
                    }
                }
            }
            bank=all;
            Console.WriteLine("Archive radial cells, source image excluded: single exact={0} wrong={1}, consensus exact={2} wrong={3} missing={4}",
                              originalExact,originalWrong,exact,wrong,missing);
            Require(wrong==0 && exact>=originalExact && exact>0,"archive regression");
        }
        static void CheckAnonymousRows(string[] expected){
            // Reread the moving series without the new header reference, Name or Type.
            var all=refs;
            refs=all.Where(r=>r.Name!="P00").ToArray();
            try{
                int count=0;
                foreach(var group in expected.Where(line=>line.StartsWith("P")).GroupBy(line=>line.Split(',')[0])){
                    using(var panel=new Bitmap(FileName(group.Key,"panel"))){
                        using(var g=Graphics.FromImage(panel))
                            g.FillRectangle(Brushes.Black,96,panel.Height-71,155,71);
                        var actual=Survey(group.Key,panel,null,false);
                        Func<string,string> numbers=row=>string.Join(",",row.Split(',').Skip(3).Take(3));
                        Require(group.Select(numbers).SequenceEqual(actual.Select(numbers)),"anonymous rows "+group.Key);
                        count+=actual.Count;
                    }
                }
                Console.WriteLine("PvE without Name/Type or new heading reference: {0} rows matched.",count);
            }finally{refs=all;}
        }
        static void Controls(){
            CheckShadowShapes();
            foreach(bool after in new[]{false,true}){
                var decision=ShadowPanel(Path.Combine(Root,"direct",after?"after.png":"before.png"));
                var rows=decision.Candidates.Select(c=>c.Contact).OrderBy(c=>c.Row).ToArray();
                Require(rows.Length==2 && rows.All(c=>c.Velocity==219 &&
                    c.Bracket==IncomingAggression.NoneObserved) && !rows[0].Selected &&
                    rows[1].Selected==after && rows[0].Distance==(after?111000:125000) &&
                    rows[1].Distance==(after?116000:127000) && rows[0].Radial==(after?-641:-83) &&
                    rows[1].Radial==(after?-531:-217),"DirectPilot observations");
                Require(!decision.Stable && decision.Reason=="watch" && decision.BandSignal==null &&
                    decision.Choice!=null && decision.Choice.Contact==rows[0],"isolated observation only");
            }
            using(var empty=new Bitmap(544,286)){
                var b=new Raster(empty);
                Require(Locate(b)==null && Ring(b).IsEmpty,"blank geometry");
                Require(Velocity(b,0,229,true)=="" && Velocity(b,0,229,false)=="" && Distance(b,0,229)=="","blank cells");
            }
            using(var old=new Bitmap(Path.Combine(Root,"../motion-15/before-panel.png"))){
                Require(Distance(new Raster(old),0,226)=="","metres misread as km");
            }
            using(var panel=new Bitmap(FileName("U2","panel"))){
                var b=new Raster(panel);
                Require(!Red(b,0,237),"empty row");
                for(int j=211;j<=225;j++)Array.Clear(b.p,b.w*j+74,18);
                Require(Distance(b,0,218)=="","missing unit");
                for(int j=211;j<=225;j++)Array.Clear(b.p,b.w*j+370,52);
                Require(Velocity(b,0,218,true)=="" && Velocity(b,0,218,false)=="213","missing radial must not use velocity");
            }
            using(var hud=new Bitmap(FileName("U2","hud"))){
                var b=new Raster(hud);
                var c=Ring(b);
                Require(!c.IsEmpty,"HUD anchor");
                // Counterfactual test. Duplicate the tens glyph in the units place, then remove km.
                for(int j=72;j<87;j++)Array.Copy(b.p,j*b.w+266,b.p,j*b.w+274,8);
                Require(Setpoint(b,c,-206)=="33","setpoint change");
                for(int j=72;j<87;j++)Array.Clear(b.p,j*b.w+287,22);
                Require(Setpoint(b,c,-206)=="","missing HUD unit");
                for(int j=335;j<360;j++)Array.Clear(b.p,j*b.w+86,46);
                Require(ShipSpeed(b,c)=="","blank speed");
            }
            Console.WriteLine("Negative and changed-value controls passed.");
        }
        static void Compare(string[] expected,List<string> actual){
            if(expected.SequenceEqual(actual))return;
            foreach(string row in expected.Except(actual))Console.Error.WriteLine("Expected "+row);
            foreach(string row in actual.Except(expected))Console.Error.WriteLine("Observed "+row);
            throw new InvalidDataException("OCR regression");
        }
        static void Replay(string[] expected){
            var gold=expected.Where(s=>s.StartsWith("G,")).ToArray();
            for(int i=1;i<=10;i++){
                string prefix="bin/huge-hud/live-"+i;
                using(var panel=new Bitmap(prefix+".png"))
                using(var hud=new Bitmap(prefix+"-1.png"))
                    Compare(gold,Survey("G",panel,hud,false));
            }
            Console.WriteLine("All 10 archived pairs match the stationary scene.");
        }
        static void Run(int repeat,bool archive){
            Prepare();
            TesseractEnviornment.CustomSearchPath=Path.GetFullPath(Cache+"package");
            string[] expected=File.ReadAllLines(Path.Combine(Root,"expected.csv")).Skip(1).ToArray();
            using(engine=new TesseractEngine(Path.GetFullPath(Cache+"best"),"eng",EngineMode.LstmOnly)){
                engine.SetVariable("debug_file","NUL");
                Controls();
                CheckArchive();
                CheckAnonymousRows(expected);
                var times=new List<double>();
                for(int i=0;i<repeat;i++){
                    var actual=new List<string>();
                    foreach(var f in Directory.GetFiles(Path.Combine(Root,"samples"),"*-panel.png").OrderBy(f=>f)){
                        string id=Path.GetFileName(f).Split('-')[0];
                        string h=FileName(id,"hud");
                        using(var panel=new Bitmap(f))
                        using(var hud=File.Exists(h)?new Bitmap(h):null){
                            var timer=Stopwatch.StartNew();
                            actual.AddRange(Survey(id,panel,hud,i==0));
                            timer.Stop();
                            if(i>0 && hud!=null)times.Add(timer.Elapsed.TotalMilliseconds);
                            if(i==0 && (id=="G" || id=="P09"))Production(panel,hud);
                        }
                    }
                    Compare(expected,actual);
                }
                if(archive)Replay(expected);
                times.Sort();
                if(times.Count>0)Console.WriteLine("Warm panel+HUD pairs n={0} p50={1:F1} ms p95={2:F1} ms",
                     times.Count,times[(times.Count-1)/2],times[(int)Math.Ceiling(.95*times.Count)-1]);
                Console.WriteLine("OK: {0} rows x {1} runs.",expected.Length,repeat);
            }
        }
    }
}
