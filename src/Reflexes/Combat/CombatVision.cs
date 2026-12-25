using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
 sealed partial class CombatVision {
    readonly HudProfile profile=HudProfile.Load();
    readonly string target,run;
    readonly Action<string> log;
    internal string Reason="unconfirmed";
    int? previousRadial, candidateRadial;
    internal int? FilterRadial(int? reading){
        // Compare consecutive readings of the selected target, never absolute speed.
        // A large step needs a second nearby reading before it can drive a maneuver.
        const int step=1000;
        if(!reading.HasValue){
            candidateRadial=null;
            return null;
        }
        int value=reading.Value;
        if(previousRadial.HasValue && Math.Abs(value-previousRadial.Value)>step &&
           (!candidateRadial.HasValue || Math.Abs(value-candidateRadial.Value)>step)){
            candidateRadial=value;
            log("combat radial_candidate="+value+" previous="+previousRadial.Value);
            return null;
        }
        candidateRadial=null;
        previousRadial=value;
        return value;
    }
    readonly int orbitRange;
    readonly bool band;
    internal string LastModeIssue {get;private set;}
    internal CombatVision(string name,string owner,Action<string> audit,bool band=false){
        target=name;run=owner;log=audit;this.band=band;orbitRange=band?30000:15000;
    }
    // Fixed 100% UI. Compare each text field independently so a different digit
    // cannot be hidden by a good match over the rest of the movement label.
    internal static void WarmAssets(){
        CombatNumbers.Warm();
        WarmPirates();
        GC.KeepAlive(MinionDetail.Value);
        GC.KeepAlive(ServantItem.Value);
    }
    internal static void WarmMovement(){
        using(var sample=new Bitmap(290,75,PixelFormat.Format32bppRgb))
            ScanText.Words(sample,4,55);
    }
    static Bitmap Reference(string file){
        return CombatAssets.Image("templates",file);
    }
    static readonly Lazy<double[]> HeraldLock=new Lazy<double[]>(()=>{
        using(var b=Reference("herald-panel.png"))return Label(b,1438,94);
    });
    static readonly Rectangle[] KeepFields={
        new Rectangle(70,15,151,20),new Rectangle(89,38,63,11),
        new Rectangle(167,38,6,11),new Rectangle(173,38,6,11),new Rectangle(185,38,15,11)
    };
    static bool[] Ink(Bitmap b,Rectangle r){
        var a=new bool[r.Width*r.Height];
        for(int i=0;i<a.Length;i++)a[i]=b.GetPixel(r.X+i%r.Width,r.Y+i/r.Width).G>=70;
        return a;
    }
    static readonly Lazy<bool[][][]> HeraldKeep=new Lazy<bool[][][]>(()=>{
        return new[]{"herald-motion.png","herald-motion-live29.png"}.Select(file=>{
            using(var b=Reference(file))return KeepFields.Select(r=>Ink(b,r)).ToArray();
        }).ToArray();
    });
    internal static bool HeraldThirty(Bitmap b){
        if(b.Width!=290 || b.Height!=75)return false;
        var fields=KeepFields.Select(r=>Ink(b,r)).ToArray();
        return HeraldKeep.Value.Any(sample=>MatchesKeep(fields,sample));
    }
    static bool MatchesKeep(bool[][] fields,bool[][] sample){
        for(int i=0;i<KeepFields.Length;i++){
            var reference=sample[i];
            var actual=fields[i];
            int changed=0;
            int limit=i==2 || i==3 ? 1 : reference.Length/25;
            for(int j=0;j<actual.Length;j++)
                if(reference[j]!=actual[j] && ++changed>limit)return false;
        }
        return true;
    }
    static string Text(Bitmap b,int x,int y,int w,int h,int bias=55,int zoom=4){
        using(var crop=b.Clone(new Rectangle(x,y,w,h),PixelFormat.Format32bppRgb))
            return String.Concat(ScanText.Words(crop,zoom,bias).OrderBy(v=>v.x).Select(v=>v.s));
    }
    static readonly Lazy<double[]> Diviner=new Lazy<double[]>(()=>{
        using(var sample=Reference("pair.png"))
            return Label(sample,637,218);
    });
    static readonly Lazy<double[][]> Upholder=new Lazy<double[][]>(()=>{
        using(var sample=Reference("upholder-clear.png"))
            return new[]{Label(sample,257,224),Label(sample,257,262)};
    });
    internal bool UpholderRow(Bitmap b,int row){
        double score=Upholder.Value.Max(t=>Match(b,1477,row-6,t));
        log("combat upholder row="+row+" score="+(int)Math.Round(score*1000));
        return score>.88;
    }
 static double[] Label(Bitmap b,int x,int y,int width=62){
  var a=new double[width*12];double sum=0;
  for(int i=0;i<a.Length;i++){a[i]=b.GetPixel(x+i%width,y+i/width).G;sum+=a[i];}
  double ss=0;
  for(int i=0;i<a.Length;i++){a[i]-=sum/a.Length;ss+=a[i]*a[i];}
  double norm=Math.Sqrt(Math.Max(1,ss));
  for(int i=0;i<a.Length;i++)a[i]/=norm;
  return a;
 }
 static double Match(Bitmap b,int x,int y,double[] label){
  double best=0;
  for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++){
   var a=Label(b,x+dx,y+dy,label.Length/12);double s=0;
   for(int i=0;i<a.Length;i++)s+=a[i]*label[i];
   best=Math.Max(best,s);
  }
  return best;
 }
    bool Name(Bitmap b,int x,int y,int w,int h,string name,int zoom,string source){
        string first=Text(b,x,y,w,h,source=="overview"?75:55);
        if(first==name)return true;
        string other=Text(b,x,y,w,h,source=="overview"?55:45,source=="overview"?4:zoom);
        log("combat name source="+source+" expected="+name+" ocr="+
            Regex.Replace(first+"|"+other,@"[^a-zA-Z0-9|]","?"));
        return other==name;
    }
    // Two measured panel positions at 120 dpi. The overview does not move with the panel.
    internal static int ItemLeft(Bitmap b){
        int edge=0;
        int best=0;
        foreach(int center in new[]{1403,1526})
        for(int x=center-2;x<=center+2;x++){
            int votes=0;
            for(int y=24;y<137;y+=3){
                int v=b.GetPixel(x,y).G;
                if(v>=13 && v<=32 && v>b.GetPixel(x+3,y).G+3)votes++;
            }
            if(votes<27)continue;
            if(edge!=0 && Math.Abs(edge-x)>4)return 0;
            if(votes>best){edge=x;best=votes;}
        }
        return edge;
    }
    // Locate the name by the first wide text band below the header. Only its
    // immediate neighbour can be the distance. Never scan down to Bounty.
    internal static int ItemNameTop(Bitmap b,int left){
        if(left==0)return 0;
        for(int y=28;y<=50;y++){
            int count=0;
            for(int i=0;i<100;i++)if(b.GetPixel(left+70+i,y).G>=70)count++;
            if(count<3)continue;
            int wide=0;
            for(int j=y;j<y+10;j++)
                for(int i=44;i<100;i++)if(b.GetPixel(left+70+i,j).G>=70)wide++;
            return wide>=12?y:0;
        }
        return 0;
    }
    // Overview clips Servant to Serva. Selected Item has room for the full label.
    // A one-pixel change of the panel edge at 125% desktop DPI also changes
    // the resampling phase of the text. Keep both full-name references.
    static readonly Lazy<double[][]> ServantItem=new Lazy<double[][]>(()=>{
        using(var b=Reference("sansha-servant.png"))return new[]{Label(b,0,12,88),Label(b,0,24,88)};
    });
    internal bool ItemName(Bitmap b,int left,int top,string name){
        if(top==0)return false;
        if(name=="Sansha'sServant")return ServantItem.Value.Any(label=>Match(b,left+70,top-2,label)>.95);
        var pixels=new byte[Patch];
        ReadPatch(b,left+70,top+4,pixels,0,NameWidth);
        int mask=Candidates(pixels,0,NameWidth,PirateLabels.Value,.88,(1<<Pirates.Length)-1);
        if(mask!=0){
            int index=Array.IndexOf(Pirates,name);
            return index>=0 && mask==(1<<index);
        }
        if(name.Contains("'"))return false; // this family requires suffix evidence
        return Name(b,left+67,top-4,125,18,name,6,"item");
    }
    internal string CheckNames(Bitmap b,int left,int row,string name,int? locatedTop=null){
        CombatFrameProfile.Mark("itemName");
        bool item=ItemName(b,left,locatedTop??ItemNameTop(b,left),name);
        CombatFrameProfile.Mark("overviewName");
        int dark=0;
        for(int x=1477;x<1550;x++)if(b.GetPixel(x,row).G<25)dark++;
        bool covered=dark>35;
        bool overview=!covered && (name=="BloodDiviner"?Match(b,1477,row-6,Diviner.Value)>.88:
            name=="BloodUpholder"?UpholderRow(b,row):
            Name(b,1473,row-9,88,19,name,5,"overview"));
        CombatFrameProfile.Mark("other");
        log("combat itemLeft="+left+" itemMatch="+item+" overviewMatch="+overview+" dark="+dark);
        if(covered)return "overview_occluded";
        if(!item)return overview?"selected_name":"both_names";
        return overview?null:"overview_name";
    }
    // Selected Item is the only measured distance. HUD range is a command setting.
    internal static int SelectedDistance(Bitmap b,int left,int? locatedTop=null,bool allowFallback=true){
        int top=locatedTop??ItemNameTop(b,left);
        if(top==0)return 0;
        int start=top+14;
        while(start<=top+21){
            int ink=0;
            for(int i=0;i<44;i++)if(b.GetPixel(left+70+i,start).G>=70)ink++;
            if(ink>=2)break;
            start++;
        }
        if(start>top+21)return 0;
        int value=CombatNumbers.Selected(b,left+70,start+4);
        if(value>0 || !allowFallback)return value;
        // Keep the complete, unit-bearing token for unrecognised fonts and
        // short metre readings. The next line begins about 15 pixels lower.
        foreach(int bias in new[]{85,75,70,30}){
            bool wide=bias>=75;
            var s=Text(b,left+(wide?67:66),start-4,wide?60:48,18,bias,wide?4:5)
                .ToLowerInvariant().Replace('\u00f8','0').Replace("krn","km");
            int meters=Distance(s);
            if(meters>0 && (meters>=10000)==s.EndsWith("km",StringComparison.Ordinal) &&
                CombatNumbers.FitsDistance(b,left+70,start+4,meters))return meters;
        }
        return 0;
    }
    internal static int Distance(string s){
        var m=Regex.Match(s,@"^([1-9][0-9]{0,2})km$");
        if(m.Success)return int.Parse(m.Groups[1].Value)*1000;
        m=Regex.Match(s,@"^([1-9][0-9]{0,3}|[1-9],[0-9]{3})m$");
        return m.Success?int.Parse(m.Groups[1].Value.Replace(",","")):0;
    }
    internal static bool Highlight(Bitmap b,int y){
        int votes=0;
        for(int x=1408;x<1890;x+=7){
            var c=b.GetPixel(x,y);
            if(c.B-c.R>12 && c.G-c.R>8)votes++;
        }
        return votes>28;
    }
 static int Markers(Bitmap b,int x,int y){
  var bins=new int[360];
  for(int dx=-42;dx<=42;dx++)for(int dy=-42;dy<=42;dy++){
   int r=dx*dx+dy*dy;
   if(r<36*36||r>42*42||y+dy<0||b.GetPixel(x+dx,y+dy).G<43)continue;
   bins[(360+(int)Math.Round(Math.Atan2(dy,dx)*180/Math.PI))%360]++;
  }
  int best=0;
  for(int a=0;a<90;a++){
   int min=999;
   for(int q=0;q<4;q++){
    int total=0;
    for(int j=-8;j<=8;j++)total+=bins[(a+90*q+j+360)%360];
    min=Math.Min(min,total);
   }
   best=Math.Max(best,min);
  }
  return best;
 }
    Map Reject(string reason){Reason=reason;log("combat blocked="+reason);return null;}
    internal Map Analyze(Map block){
        // Map.Str caps short identifiers at 96 chars. Image payloads are base64.
        string payload=block.Get("data") as string;
        if(String.IsNullOrEmpty(payload) || payload.Length>16*1024*1024 ||
           !Equals(block.Get("mimeType"),"image/png"))return Reject("image_payload");
        CombatFrameProfile.Mark("base64Decode");
        var bytes=Convert.FromBase64String(payload);
        CombatFrameProfile.Mark("pngDecode");
        using(var stream=new MemoryStream(bytes))
        using(var image=new Bitmap(stream))
        {
            if(image.Width!=1920 || image.Height!=1008)return Reject("layout");
            using(var b=image.Clone(new Rectangle(0,0,image.Width,image.Height),PixelFormat.Format32bppRgb))
                return Read(b);
        }
    }
    // Full-line OCR establishes the addressee. It cannot certify a numeric
    // setting on its own. The field reader receives neither NPC nor setpoint.
    internal static int ResolveRange(Bitmap crop,int[] pixels,int lineY,int nameEnd,string raw,int numberX,int numberY){
        if(pixels==null)return numberX<0?0:HudRange(crop,raw,numberX,numberY);
        Point at;
        int measured=CombatNumbers.HudKilometers(pixels,lineY,nameEnd,out at);
        int parsed=Distance(raw.TrimStart('-').ToLowerInvariant().Replace("krn","km"));
        if(measured==0){
            // Outside the supported two-digit layout a clear OCR reading can
            // only reject the maneuver. Never confirm a cropped two-digit tail.
            return parsed<10000 || parsed>=100000?parsed:0;
        }
        if(parsed==0 || parsed==measured)return measured;
        // A leading-digit, length or unit disagreement remains unresolved.
        // A disputed final digit needs a third reading of the isolated field.
        if(parsed/10000!=measured/10000 || parsed%1000!=0 || at.Y+15>crop.Height)return 0;
        // The unit was already verified from its pixels. Require exactly
        // two digits in the local pass, even if OCR joins the unit to them.
        string local=Text(crop,at.X-2,at.Y-3,39,18,70,5);
        var digits=Regex.Match(local,@"^([1-9][0-9])(?:[A-Za-z]+)?$");
        return digits.Success && int.Parse(digits.Groups[1].Value)*1000==measured?measured:0;
    }
    internal static int HudRange(Bitmap crop,string raw,int x,int y){
        int direct=Distance(raw.TrimStart('-').ToLowerInvariant().Replace("krn","km"));
        if(direct>0)return direct;
        if(x<3 || y<4 || x+42>crop.Width || y+14>crop.Height)return 0;
        return Distance(Text(crop,x-3,y-4,45,18,45,5).ToLowerInvariant().Replace("krn","km"));
    }
    internal string ReadMovement(Bitmap crop,string name,out int range){
        string actual;
        return ReadMovement(crop,name,out range,out actual);
    }
    // Only memoize a successful reading of an identical HUD crop in this mission.
    int[] lastMovement;
    string lastRequested,lastActual,lastMode,lastRangeOcr,rangeOcr;
    internal object HudRangeConflict {get;private set;}
    Map WrongRange(string mode,int readM,int expectedM){
        HudRangeConflict=new {mode,readM,expectedM,ocr=rangeOcr};
        log("combat rangeConflict="+Json.Encode(HudRangeConflict));
        return Reject("hud_wrong_range");
    }
    int lastRange;
    static int[] MovementPixels(Bitmap crop){
        var pixels=new int[crop.Width*crop.Height];
        var data=crop.LockBits(new Rectangle(Point.Empty,crop.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try{
            for(int y=0;y<crop.Height;y++)
                System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),pixels,y*crop.Width,crop.Width);
        }finally{crop.UnlockBits(data);}
        return pixels;
    }
    static bool SameMovement(int[] pixels,int[] reference){
        if(pixels.Length!=reference.Length)return false;
        for(int i=0;i<pixels.Length;i++)
            if(((pixels[i]^reference[i])&0xffffff)!=0)return false;
        return true;
    }
    static readonly Lazy<int[]> UpholderKeep=new Lazy<int[]>(()=>{
        using(var b=Reference("upholder-motion-live43.png"))return MovementPixels(b);
    });
    // Older fixtures can identify a heading and its addressee even when
    // text recognition fails. Read the actual setting by the same method.
    static int LabelRange(int[] pixels,int lineY){
        Point at;
        return CombatNumbers.HudKilometers(pixels,lineY,0,out at);
    }
    string ReadMovement(Bitmap crop,string name,out int range,out string actual){
        rangeOcr=null;
        if(crop.Width!=290 || crop.Height!=75)return RecognizeMovement(crop,name,out range,out actual);
        var pixels=MovementPixels(crop);
        // Fast path only for a completely black movement panel. Even a faint
        // label or a partial highlight must still go through recognition.
        if(pixels.All(p=>(p&0xffffff)==0)){range=0;actual=null;return "none";}
        if(lastMovement!=null && lastRequested==name && SameMovement(pixels,lastMovement)){
            range=lastRange;actual=lastActual;rangeOcr=lastRangeOcr;
            return lastMode;
        }
        string mode;
        if((name==null || name=="BloodUpholder") && SameMovement(pixels,UpholderKeep.Value)){
            mode="E";actual="BloodUpholder";range=LabelRange(pixels,39);
        }else mode=RecognizeMovement(crop,name,out range,out actual,pixels);
        if(mode=="Q" || ((mode=="E" || mode=="W") && range>0)){
            lastMovement=pixels;lastRequested=name;lastRange=range;lastActual=actual;lastMode=mode;lastRangeOcr=rangeOcr;
        }
        return mode;
    }
    // A space bracket may extend into either edge of this 290 px crop.
    // Keep every token overlapping the HUD line so central noise still fails closed.
    internal static string MovementHeading(ScanText.Word[] words,out ScanText.Word first){
        var center=words.Where(w=>w.right>40 && w.x<250).ToArray();
        first=center.FirstOrDefault(w=>w.s=="Orbiting" || w.s=="Approaching" || w.s=="Keeping");
        if(first==null)return null;
        double y=first.y;
        return String.Concat(center.Where(w=>Math.Abs(w.y-y)<6).OrderBy(w=>w.x).Select(w=>w.s));
    }
    // On the English HUD the apostrophe and Minion are unreliable OCR tokens.
    // Match the entire detail line, including BOTH range digits and units.
    static readonly Lazy<int[]> MinionDetail=new Lazy<int[]>(()=>{
        using(var b=Reference("sansha-minion-range.png")){
            if(b.Width!=134 || b.Height!=14)throw new InvalidDataException("combat_template_bounds");
            return MovementPixels(b);
        }
    });
    static bool MinionThirty(int[] pixels,int lineY){
        if(pixels==null)return false;
        var pattern=MinionDetail.Value;
        for(int y=Math.Max(29,lineY-4);y<=Math.Min(61,lineY);y++)
        for(int x=78;x<=82;x++){
            int error=0;
            for(int i=0;i<pattern.Length;i++){
                int delta=Math.Abs(((pixels[(y+i/134)*290+x+i%134]>>8)&255)-((pattern[i]>>8)&255));
                if(delta>60 || (error+=delta)>16000)break;
                if(i==pattern.Length-1)return true;
            }
        }
        return false;
    }
    // Only punctuation may disagree. Check the SAME word at a second contrast,
    // leaving the original name suffix, number and units untouched.
    static string HudDetail(Bitmap crop,ScanText.Word[] line){
        string detail=String.Concat(line.Select(w=>w.s));
        if(!detail.StartsWith("Sansha",StringComparison.Ordinal) || detail.Length<8 ||
            detail[7]!='s' || detail[6]=='\'')return detail;
        if(detail[6]=='\u2019' || detail[6]=='\u2022')return "Sansha'"+detail.Substring(7);
        var first=line[0];
        if(first.s.Length!=8)return detail;
        var matches=ScanText.Words(crop,4,45).Where(w=>Math.Abs(w.x-first.x)<=2 &&
            Math.Abs(w.right-first.right)<=2 && Math.Abs(w.y-first.y)<=2).ToArray();
        if(matches.Length!=1 || matches[0].s.Replace('\u2019','\'').Replace('\u2022','\'')!="Sansha's")return detail;
        return "Sansha'"+detail.Substring(7);
    }
    string UnreadableMode(string issue){
        LastModeIssue=issue;
        log("combat mode_gap="+issue);
        return "?";
    }
    string RecognizeMovement(Bitmap crop,string name,out int range,out string actual,int[] pixels=null){
        actual=null;
        range=0;
        if((name==null || name=="BloodHerald") && HeraldThirty(crop)){
            actual="BloodHerald";
            range=LabelRange(pixels,39);
            return "E";
        }
        var words=ScanText.Words(crop,4,55);
        ScanText.Word first;
        string modeText=MovementHeading(words,out first);
        if(first==null){
            // Initial selection can precede any movement command. Never treat
            // visible but unreadable text as an idle ship.
            if(words.Any())return UnreadableMode("heading");
            for(int y=12;y<55;y++)for(int x=40;x<250;x++)
                if(crop.GetPixel(x,y).G>=70)return UnreadableMode("unreadable_text");
            return "none";
        }
        var line=words.Where(w=>w.y>first.y+10 && w.y<first.y+33 && w.x>=40 && w.x<245).OrderBy(w=>w.x).ToArray();
        if((name==null || name=="Sansha'sMinion") && line.Length>0 &&
            (modeText=="Orbiting" || modeText.Equals("KeepingatRange",StringComparison.OrdinalIgnoreCase)) &&
            MinionThirty(pixels,(int)line[0].y)){
            actual="Sansha'sMinion";range=LabelRange(pixels,(int)line[0].y);
            return modeText=="Orbiting"?"W":"E";
        }
        var detail=HudDetail(crop,line);
        if(name==null)name=Pirates.FirstOrDefault(n=>detail.StartsWith(n,StringComparison.Ordinal));
        if(name==null || !detail.StartsWith(name,StringComparison.Ordinal))return UnreadableMode("target_text");
        actual=name;
        if(first.s!="Approaching"){
            var number=line.FirstOrDefault(w=>w.s.Length>0 && Char.IsDigit(w.s[0]));
            string raw=detail.Substring(name.Length);
            int length=0,end=0;
            foreach(var word in line){
                length+=word.s.Length;
                end=(int)word.right;
                if(length>=name.Length)break;
            }
            range=ResolveRange(crop,pixels,(int)line[0].y,end,raw,
                number==null?-1:(int)number.x,number==null?-1:(int)number.y);
            rangeOcr=Regex.Replace(raw.Substring(0,Math.Min(raw.Length,16)),@"[^A-Za-z0-9Øø-]","?");
            log("combat hudRange="+range+" raw="+rangeOcr);
        }
        return modeText=="Orbiting"?"W":modeText=="Approaching"?"Q":modeText.Equals("KeepingatRange",StringComparison.OrdinalIgnoreCase)?"E":UnreadableMode("heading");
    }
#if CAPTURE_ONLY
    internal bool ProbeLock(Bitmap b,int left){
        return left>0 && ActiveLock(b,left,target.Replace(" ",""));
    }
#endif
    bool ActiveLock(Bitmap b,int left,string name){
        if(Markers(b,left-58,51)<14)return false;
        if(name=="BloodHerald" && Match(b,left-88,94,HeraldLock.Value)>.93)return true;
        return Name(b,left-113,90,110,17,name,7,"lock");
    }
    internal HugePanelReader.Measurement HugeSample {get;private set;}
    internal HugeOverview.Header HugeLayout {get{return HugeSample==null?null:HugeSample.Layout;}}
    internal Map Read(Bitmap b){
        HugeSample=null;
        HudRangeConflict=null;
        if(target==TargetSelector.Target)return Reject("shadow_only");
        if(b.Width!=1920 || b.Height!=1008)return Reject("layout");
        CombatFrameProfile.Mark("hud");
        var hud=CombatFrameProfile.HudFor(b)??ShipHud.Read(b,profile,960+profile.Offset,1008-profile.Bottom,120);
        if(hud.Huge!=null){
            HugeSample=HugePanelReader.ReadFull(b);
            log(HugeLayout==null?"combat huge_layout=unknown":
                "combat huge_row="+HugeLayout.Row+" velocity_dx="+HugeLayout.Left);
            return Reject(ShipHud.HugeReason);
        }
#if ASYNC_COMBAT_TESTS
        if(AsyncCombatTests.Synthetic!=null)return AsyncCombatTests.Synthetic(run,target)??Reject("highlight");
#endif
        string gap=!hud.Matched?"layout":!hud.Cap.HasValue?"capacitor":
            hud.Mwd=="unknown"?"mwd":null;
        if(gap!=null)log("combat hud_missing="+gap);
        CombatFrameProfile.Mark("highlight");
        var rows=new[]{230,249,268};
        var selected=rows.Where(y=>Highlight(b,y)).ToArray();
        if(selected.Length!=1)return Reject("highlight");
        int row=selected[0];
        if(PveManeuver.IsGroup(target))return ReadGroup(b,row,gap,hud.Mwd,hud.Cap);
        string name=target.Replace(" ","");
        if(Pirate(b,row,pirateCache)!=name){
            if(Pirate(b,row-4,pirateCache)!=name || !Highlight(b,row-4))return Reject("overview_name_or_type");
            row-=4;
            rows=new[]{226,245,264};
        }

        int range;
        string mode,actual;
        CombatFrameProfile.Mark("movement");
        using(var crop=b.Clone(new Rectangle(815,742,290,75),PixelFormat.Format32bppRgb))
            mode=ReadMovement(crop,band?null:name,out range,out actual);
        if(actual!=null && actual!=name)return Reject("hud_other_target");
        if(mode=="?" && gap==null && !band)return Reject("mode");
        CombatFrameProfile.Mark("selectedDistance");
        int left=ItemLeft(b);
        if(left==0)return Reject("selected_layout");
        int top=ItemNameTop(b,left);
        int distance=SelectedDistance(b,left,top);
        CombatFrameProfile.Mark("other");
        log("combat row="+row+" selectedM="+distance+" mode="+mode+" mwd="+hud.Mwd+" cap="+hud.Cap);
        var problem=row==226 || row==245 || row==264
            ? (ItemName(b,left,top,name)?null:"selected_name")
            : CheckNames(b,left,row,name,top);
        if(problem!=null)return Reject(problem);


        if(range>0 && (mode=="W" && range!=orbitRange || mode=="E" && range!=30000))
            return WrongRange(mode,range,mode=="W"?orbitRange:30000);
        // Movement is addressed to Selected Item, not the active weapons lock.
        // Compare name glyphs after removing the selection background.
        // 62 px can be identical for two different Sansha names. Include
        // the complete name, keeping the duplicate guard independent of Type.
        var label=Label(b,1477,row-6,name.StartsWith("Sansha's",StringComparison.Ordinal)?81:62);
        foreach(int other in rows)
            if(other!=row && Match(b,1477,other-6,label)>.88)return Reject("ambiguous_target");
        CombatFrameProfile.Mark("radial");
        int? speed=FilterRadial(CombatNumbers.Radial(b,row));
        CombatFrameProfile.Mark("other");
        log("combat radial="+(speed.HasValue?speed.Value.ToString():"unknown"));
        var frame=new Map{{"op","frame"},{"run",run},{"ship","317"},{"selection",1},{"revision",1},
            {"target",target},{"validation","shadow_match"},
            {"distance",distance>0?(int?)distance:null},{"radial",speed},{"mode",mode},{"modeTarget",target},{"modeRange",range==0?(int?)null:range}};
        return new Map{{"frame",frame},{"row",row},{"mwd",hud.Mwd},{"cap",hud.Cap},{"hudGap",gap}};
    }
 }
}
