using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
    // Each contact is a measurement on this frame, never a persistent row ID.
    internal sealed class PveContact {
        internal int Row;
        internal string Name;
        internal int? Distance,Radial;
        internal bool Selected;
        internal PveContact Snapshot(){return (PveContact)MemberwiseClone();}
    }

    internal sealed class PveManeuver {
        internal const string Target="Blood NPC";
        internal const string CatalogGroup="NPC group";
        internal static bool IsGroup(string name){
            return name==Target || name==CatalogGroup || name==TargetSelector.Target;
        }
        internal readonly PveContact[] Contacts;
        internal readonly string MovingOn;
        internal readonly bool ItemMatches;
        internal PveManeuver(PveContact[] contacts,string movingOn,bool matches){
            Contacts=contacts;MovingOn=movingOn;ItemMatches=matches;
        }
        internal bool Complete {
            get{return MissingMeasurement==null;}
        }
        internal string MissingMeasurement {
            get {
                if(Contacts.Length!=3)return "await_group";
                if(!ItemMatches)return "await_item";
                if(Contacts.Any(c=>!c.Distance.HasValue || c.Distance<=0))return "await_distance";
                if(Contacts.Any(c=>!c.Radial.HasValue))return "await_radial";
                return null;
            }
        }
        internal const int ThreatM=20000, AdvantageM=2000, LookAheadMs=2000;
        internal string RangeGap {
            get {
                if(Contacts.Length!=3 || Contacts.Count(c=>c.Selected)!=1)return "await_group";
                if(!ItemMatches)return "await_item";
                if(Contacts.Any(c=>String.IsNullOrEmpty(c.Name) || !c.Distance.HasValue ||
                    c.Distance<=0 || c.Distance>500000))return "await_distance";
                if(Contacts.Any(c=>c.Radial.HasValue && (c.Radial < -10000 || c.Radial>10000)))return "await_radial";
                return null;
            }
        }
        // MOTION-06. Compare the entire group at one horizon. Missing velocity
        // switches all rows to distance-only, never extrapolate a fabricated zero.
        internal PveContact RangeChoice(bool recheck,out CombatReflex.Plan plan,out bool l1,out bool clear){
            plan=null;clear=false;l1=false;
            if(RangeGap!=null)return null;
            l1=Contacts.Any(c=>!c.Radial.HasValue);
            var current=Contacts.Single(c=>c.Selected);
            var best=current;
            int min=int.MaxValue,selected=int.MaxValue,threat=int.MaxValue;
            foreach(var c in Contacts){
                int d=c.Distance.Value;
                int score=l1?d:CombatReflex.Project(d,c.Radial.Value,LookAheadMs);
                threat=Math.Min(threat,Math.Min(d,score));
                if(c.Selected)selected=score;
                if(score<min || (score==min && c.Selected)){min=score;best=c;}
            }
            clear=threat>ThreatM;
            // After a click, the highlight has already moved. Never grant the
            // newly highlighted row the margin of the original maneuver.
            if(clear || (!recheck && min+AdvantageM>=selected)){best=current;min=selected;}
            plan=new CombatReflex.Plan("E",min);
            return best;
        }
        // Match measurements one-to-one, never by row. A pair of identically named
        // pirates can cross in Overview. This is a continuity check, not an ID.
        static readonly int[][] Orders={new[]{0,1,2},new[]{0,2,1},new[]{1,0,2},
            new[]{1,2,0},new[]{2,0,1},new[]{2,1,0}};
        internal bool Continuous(PveManeuver before,int elapsed){
            if(before==null || !before.Complete || !Complete)return true;
            // This projects the preceding frame to the current capture time only.
            var prior=before.Contacts.Select(a=>CombatReflex.Project(a.Distance.Value,a.Radial.Value,elapsed)).ToArray();
            foreach(var permutation in Orders){
                int i=0;
                for(;i<3;i++){
                    var a=before.Contacts[permutation[i]];
                    var b=Contacts[i];
                    if(a.Name!=b.Name || Math.Abs(a.Radial.Value-b.Radial.Value)>1000 ||
                       Math.Abs(prior[permutation[i]]-b.Distance.Value)>2500)break;
                }
                if(i==3)return true;
            }
            return false;
        }
        // A plausible permutation of the group does not prove which duplicate
        // was clicked. Check the original measurement, even after a resort.
        internal bool MatchesClick(PveContact from,PveContact chosen,int elapsed){
            if(from==null || elapsed<=0 || from.Name!=chosen.Name || !ItemMatches ||
                !from.Distance.HasValue || !chosen.Distance.HasValue)return false;
            if(Contacts.Count(c=>c.Name==from.Name)==1)return true;
            int predicted=from.Radial.HasValue?
                CombatReflex.Project(from.Distance.Value,from.Radial.Value,elapsed):from.Distance.Value;
            int error=Math.Abs(chosen.Distance.Value-predicted);
            if(error>2500 || (from.Radial.HasValue && chosen.Radial.HasValue &&
                Math.Abs(from.Radial.Value-chosen.Radial.Value)>1000))return false;
            // Distances may be rounded to km. A near tie cannot authorize a key.
            return !Contacts.Any(c=>c!=chosen && c.Name==from.Name &&
                (!c.Distance.HasValue || Math.Abs(c.Distance.Value-predicted)<=error+500));
        }
        const int SwitchMarginM=1000;
        internal PveContact Choose(CombatReflex.Order order,int age,string mode,bool addressed,out CombatReflex.Plan plan){
            plan=null;
            if(!Complete || Contacts.Count(c=>c.Selected)!=1)return null;
            PveContact best=null;
            int priority=int.MaxValue,cost=int.MaxValue;
            foreach(var c in Contacts){
                // Hysteresis belongs only to the currently addressed contact.
                string current=c.Selected && addressed?mode:"none";
                var candidate=order.Decide(c.Distance.Value,c.Radial.Value,age,current);
                int p=candidate.ForecastM;
                // Group exception: do not initiate an approach on projected
                // separation alone while a ship is still inside the outer band.
                if(candidate.Key=="Q" && current!="Q" && c.Distance.Value<order.Max)
                    candidate=new CombatReflex.Plan("W",p);
                // Prefer an actual E threat over an E held in its hysteresis band.
                // Selection breaks close ties only within one priority class.
                int rank=candidate.Key=="E"?(p<=order.Min?0:1):candidate.Key=="W"?2:3;
                int score=(candidate.Key=="W"?Math.Abs(p-order.Orbit):p)-(c.Selected?SwitchMarginM:0);
                if(rank>priority || (rank==priority && (score>cost || (score==cost && !c.Selected))))continue;
                best=c;plan=candidate;priority=rank;cost=score;
            }
            return best;
        }
#if CAPTURE_ONLY
        // Historical recordings without mode metadata.
        internal PveContact Choose(int age,out string key){
            var order=CombatReflex.Order.Parse(CombatReflex.Order.Astero("demo",Target,"QWE",30000,"orbit"),0);
            CombatReflex.Plan plan;
            var contact=Choose(order,age,"none",false,out plan);
            key=plan==null?null:plan.Key;
            return contact;
        }
#endif
        internal string HudTarget {
            get {
                // The address of the current maneuver is independent of other ships' motion.
                if(!ItemMatches || Contacts.Length!=3 || String.IsNullOrEmpty(MovingOn) ||
                    Contacts.Any(c=>String.IsNullOrEmpty(c.Name)) || Contacts.Count(c=>c.Selected)!=1 ||
                    !Contacts.Any(c=>c.Selected && c.Name==MovingOn && c.Distance>0))
                    return "unverified";
                return Contacts.Count(c=>c.Name==MovingOn)>1?"ambiguous":"unique";
            }
        }
    }

    sealed partial class CombatVision {
        sealed class Npc {
            internal string Display,Id;
            internal string[] Row;
            internal double[] Template(int i,int offset=0,int width=62){
                int x,y;
                if(!System.Text.RegularExpressions.Regex.IsMatch(Row[i],@"^[a-z0-9-]+\.(png|jpg)$") ||
                   !int.TryParse(Row[i+1],out x) || !int.TryParse(Row[i+2],out y))
                    throw new System.IO.InvalidDataException("combat_template_invalid");
                using(var image=Reference(Row[i])){
                    if(x<0 || y<0 || x>image.Width-offset-width || y>image.Height-12)
                        throw new System.IO.InvalidDataException("combat_template_bounds");
                    return Label(image,x+offset,y,width);
                }
            }
        }
        static readonly Lazy<Npc[]> Catalog=new Lazy<Npc[]>(()=>{
            var lines=CombatAssets.NpcRows();
            if(lines.Length<2 || lines.Length>31 || lines[0]!="name,nameImage,x,y,typeImage,x,y")
                throw new System.IO.InvalidDataException("combat_catalog_invalid");
            var list=lines.Skip(1).Select(line=>{
                var row=line.Split(',');
                if(row.Length!=7 || row[0].Length>22 ||
                    !System.Text.RegularExpressions.Regex.IsMatch(row[0],@"^[A-Za-z]+(?:'s)?( [A-Za-z]+){1,3}$") ||
                    PveManeuver.IsGroup(row[0]))throw new System.IO.InvalidDataException("combat_name_invalid");
                return new Npc{Display=row[0],Id=row[0].Replace(" ",""),Row=row};
            }).ToArray();
            if(list.Any(a=>list.Any(b=>a!=b && b.Id.StartsWith(a.Id,StringComparison.OrdinalIgnoreCase))))
                throw new System.IO.InvalidDataException("combat_name_ambiguous");
            return list;
        });
        internal static string[] Targets(){
            return Catalog.Value.Select(n=>n.Display).Concat(new[]{
                PveManeuver.Target,PveManeuver.CatalogGroup,TargetSelector.Target}).ToArray();
        }
        internal static bool Blood(string id){
            return Catalog.Value.Any(n=>n.Id==id && n.Display.StartsWith("Blood ",StringComparison.Ordinal));
        }
        static readonly Lazy<string[]> PirateNames=new Lazy<string[]>(()=>Catalog.Value.Select(n=>n.Id).ToArray());
        static string[] Pirates {get{return PirateNames.Value;}}
        static readonly Lazy<double[][]> PirateLabels=new Lazy<double[][]>(()=>Catalog.Value.Select(n=>n.Template(1)).ToArray());
        static readonly Lazy<double[][]> TypeLabels=new Lazy<double[][]>(()=>Catalog.Value.Select(n=>n.Template(4)).ToArray());
        // The 62 px Name and Type patches can both be dominated by "Sansha's".
        // Require the distinctive text after the prefix at the SAME alignment.
        const int SuffixX=47;
        static readonly Lazy<double[][]> NameSuffixes=new Lazy<double[][]>(()=>Catalog.Value.Select(n=>
            n.Display.StartsWith("Sansha's ",StringComparison.Ordinal)?n.Template(1,SuffixX,34):null).ToArray());
        static readonly Lazy<double[][]> TypeSuffixes=new Lazy<double[][]>(()=>Catalog.Value.Select(n=>
            n.Display.StartsWith("Sansha's ",StringComparison.Ordinal)?n.Template(4,SuffixX,15):null).ToArray());
        internal static void WarmPirates(){
            GC.KeepAlive(NameSuffixes.Value);
            GC.KeepAlive(TypeSuffixes.Value);
            GC.KeepAlive(HeraldLock.Value);
            GC.KeepAlive(PirateLabels.Value);
            GC.KeepAlive(TypeLabels.Value);
            GC.KeepAlive(HeraldKeep.Value);
            GC.KeepAlive(UpholderKeep.Value);
        }
        // Per mission. Only exact matches of both label patches can skip classification.
        internal sealed class PirateCache {
            internal readonly byte[][] Pixels=new byte[3][];
            internal readonly string[] Names=new string[3];
            internal string Failure;
        }
        readonly PirateCache pirateCache=new PirateCache();
        // The two recorded Type column origins are 1566 and 1570. Preserve
        // the original +/-2 px alignment tolerance around each, Name unchanged.
        const int NameWidth=85,TypeWidth=70,Patch=NameWidth*16;
        static void ReadPatch(Bitmap b,int x,int row,byte[] pixels,int offset,int width){
            var data=b.LockBits(new Rectangle(x-2,row-8,width,16),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try{
                var line=new byte[width*4];
                for(int y=0;y<16;y++){
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),line,0,line.Length);
                    for(int i=1;i<line.Length;i+=4)pixels[offset++]=line[i];
                }
            }finally{b.UnlockBits(data);}
        }
        static bool SuffixMatches(byte[] pixels,int pos,int stride,double[] template,double threshold){
            if(template==null)return true;
            double sum=0,squares=0,dot=0;
            int w=template.Length/12,k=0;
            for(int y=0;y<12;y++,pos+=stride)for(int x=0;x<w;x++){
                int v=pixels[pos+SuffixX+x];
                sum+=v;squares+=v*v;dot+=v*template[k++];
            }
            return dot>threshold*Math.Sqrt(Math.Max(1,squares-sum*sum/template.Length));
        }
        // Same centered, normalized correlation as Match. Reuse each offset for all templates.
        static int Candidates(byte[] pixels,int start,int width,double[][] templates,double threshold,int mask){
            int found=0;
            var suffixes=width==NameWidth?NameSuffixes.Value:TypeSuffixes.Value;
            for(int dx=0;dx<=(width==NameWidth?4:8);dx++)for(int dy=0;dy<5;dy++){
                int pos=start+dy*width+dx;
                double sum=0,squares=0;
                for(int y=0;y<12;y++,pos+=width)for(int x=0;x<62;x++){
                    int v=pixels[pos+x];sum+=v;squares+=v*v;
                }
                double mean=sum/744,limit=threshold*Math.Sqrt(Math.Max(1,squares-sum*mean));
                for(int t=0;t<templates.Length;t++){
                    int bit=1<<t;
                    if((mask&bit)==0 || (found&bit)!=0)continue;
                    double score=0;
                    int k=0,p=start+dy*width+dx;
                    var label=templates[t];
                    for(int y=0;y<12;y++,p+=width)for(int x=0;x<62;x++)
                        score+=(pixels[p+x]-mean)*label[k++];
                    if(score>limit && SuffixMatches(pixels,start+dy*width+dx,width,suffixes[t],threshold))found|=bit;
                }
                if(found==mask)return found;
            }
            return found;
        }
        internal static string Pirate(Bitmap b,int row,PirateCache cache=null){
            int red=0;
            for(int y=row-7;y<=row+7;y++)for(int x=1390;x<=1405;x++){
                var c=b.GetPixel(x,y);
                if(c.R>60 && c.R>c.G+35 && c.R>c.B+35)red++;
            }
            if(red<5){if(cache!=null)cache.Failure="row="+row+" field=red";return null;}
            var pixels=new byte[Patch+TypeWidth*16];
            ReadPatch(b,1477,row,pixels,0,NameWidth);
            ReadPatch(b,1566,row,pixels,Patch,TypeWidth);
            int slot=(row-226)/19;
            if(cache!=null && cache.Pixels[slot]!=null && pixels.SequenceEqual(cache.Pixels[slot]))
                return cache.Names[slot];
            int mask=Candidates(pixels,0,NameWidth,PirateLabels.Value,.88,(1<<Pirates.Length)-1);
            if(mask==0){if(cache!=null)cache.Failure="row="+row+" field=name";return null;}
            mask=Candidates(pixels,Patch,TypeWidth,TypeLabels.Value,.87,mask);
            if(mask==0 || (mask & (mask-1))!=0){
                if(cache!=null)cache.Failure="row="+row+" field=type mask="+mask;
                return null;
            }
            for(int i=0;i<Pirates.Length;i++)if((mask&(1<<i))!=0){
                if(cache!=null){cache.Pixels[slot]=pixels;cache.Names[slot]=Pirates[i];}
                return Pirates[i];
            }
            return null;
        }
        internal static PveContact[] ReadPirates(Bitmap b,PirateCache cache=null){
            return ReadLayout(b,230,cache)??ReadLayout(b,226,cache);
        }
        // Calibration reports offsets. The tactical reader only accepts
        // existing profiles and never moves a column or changes the client.
        internal static readonly Rectangle CalibrationArea=new Rectangle(1376,140,544,146);
        static int? HeadingX(Bitmap reference,byte[] strip,int refX,int width,int firstY,out int top,int field=-1){
            const int stride=544,height=11;
            var glyph=new double[height*width];
            double mean=0,norm=0;
            for(int n=0;n<glyph.Length;n++){
                glyph[n]=reference.GetPixel(refX+n%width,206+n/width).G;
                mean+=glyph[n];
            }
            mean/=glyph.Length;
            for(int n=0;n<glyph.Length;n++){glyph[n]-=mean;norm+=glyph[n]*glyph[n];}
            double peak=.76;
            int? found=null;top=-1;
            for(int x=0;x<=stride-width;x++){
                // Do not mistake the second word of "Radial Velocity" for
                // the separate Velocity column on the tall layout.
                if(field>=0 && Math.Abs(x+CalibrationArea.X-CompactHeaders[field])>1 &&
                    Math.Abs(x+CalibrationArea.X-TallHeaders[field])>1)continue;
                for(int y=0;y<=16-height;y++){
                    double sum=0,ss=0,dot=0;
                    for(int j=0,p=y*stride+x,n=0;j<height;j++,p+=stride){
                        for(int i=0;i<width;i++){
                            int z=strip[p+i];sum+=z;ss+=z*z;dot+=glyph[n++]*z;
                        }
                    }
                    double score=dot/Math.Sqrt(Math.Max(1,norm*(ss-sum*sum/glyph.Length)));
                    if(score>peak){peak=score;found=CalibrationArea.X+x;top=firstY+y;}
                }
                // Velocity is repeated inside a fully expanded Radial Velocity.
                if(found.HasValue && x+CalibrationArea.X>found.Value+3 && peak>.88)break;
            }
            return found;
        }
        static readonly int[] CompactHeaders={1414,1478,1567,1636,1705,1751,1807};
        static readonly int[] TallHeaders={1413,1477,1566,1656,1720,1766,1887};
        static int MeasureHeadings(Bitmap b,out int?[] xs,out int?[] ys,bool tactical=false){
            const int top=201;
            var strip=new byte[CalibrationArea.Width*16];
            ReadPatch(b,CalibrationArea.X+2,top+8,strip,0,CalibrationArea.Width);
            int[] refs={193,257,346,436,500,546,667},widths={40,28,22,22,38,28,19};
            xs=new int?[refs.Length];
            ys=new int?[refs.Length];
            using(var template=Reference("upholder-clear.png")){
                for(int i=0;i<refs.Length;i++){
                    int y;
                    xs[i]=HeadingX(template,strip,refs[i],widths[i],top,out y,tactical?i:-1);
                    if(xs[i].HasValue)ys[i]=y+5;
                }
            }
            return ys.Count(y=>y>=210)>ys.Count(y=>y<=208)?230:226;
        }
        internal static int TacticalLayout(Bitmap b){
            if(b.Width!=1920 || b.Height!=1008)return 0;
            int?[] xs,ys;
            int first=MeasureHeadings(b,out xs,out ys,true);
            var expected=first==226?CompactHeaders:TallHeaders;
            foreach(int i in new[]{0,3,4,5,6}){
                if(!xs[i].HasValue || Math.Abs(xs[i].Value-expected[i])>1 ||
                    Math.Abs(ys[i].Value-(first==226?206:211))>1)return 0;
            }
            return first;
        }
        internal static object CalibrateOverview(Bitmap b,int dpi){
            if(b.Width!=1920 || b.Height!=1008 || dpi!=120)return new {status="unsupported_geometry"};
            string[] fields={"Distance","Name","Type","Size","Velocity","Radial","Transversal"};
            int?[] xs,ys;
            int headerStart=MeasureHeadings(b,out xs,out ys);
            var cache=new PirateCache();
            var layouts=new[]{230,226}.Select(start=>{
                var rows=Enumerable.Range(0,3).Select(i=>{
                    int y=start+i*19;
                    string id=Pirate(b,y,cache);
                    return new {y,npc=id,failed=id==null?cache.Failure:null,
                        distanceM=OverviewMeters(b,y,id!=null),radialMps=CombatNumbers.Radial(b,y)};
                }).ToArray();
                return new {start,rows,verified=rows.Count(r=>r.npc!=null),distances=rows.Count(r=>r.distanceM.HasValue),
                    velocities=rows.Count(r=>r.radialMps.HasValue)};
            }).OrderByDescending(a=>a.verified).ThenByDescending(a=>a.verified<3 && a.start==headerStart).ToArray();
            var picked=layouts[0];
            bool useTall=picked.start==230;
            var targets=useTall?TallHeaders:CompactHeaders;
            var headers=new Map();
            for(int i=0;i<fields.Length;i++)
                headers[fields[i]]=new {x=xs[i],target=targets[i],dx=targets[i]-xs[i],y=ys[i]};
            return new {status="measured",headers,picked.start,picked.rows,picked.verified,picked.distances,picked.velocities};
        }
        static int? OverviewMeters(Bitmap b,int y,bool allowFallback){
            int? distance=CombatNumbers.OverviewDistance(b,y);
            if(!distance.HasValue && allowFallback){
                CombatFrameProfile.Mark("distanceFallback");
                int fallback=Distance(Text(b,1408,y-9,61,19,70).ToLowerInvariant().Replace("krn","km"));
                if(fallback>0)distance=fallback;
            }
            return distance;
        }
        static PveContact[] ReadLayout(Bitmap b,int first,PirateCache cache){
            var contacts=new PveContact[3];
            for(int i=0;i<3;i++){
                int y=first+i*19;
                CombatFrameProfile.Mark("overviewName");
                string name=Pirate(b,y,cache);
                if(name==null)return null;
                CombatFrameProfile.Mark("overviewDistance");
                int? distance=OverviewMeters(b,y,true);
                CombatFrameProfile.Mark("radial");
                var radial=CombatNumbers.Radial(b,y);
                CombatFrameProfile.Mark("highlight");
                contacts[i]=new PveContact{Row=y,Name=name,Distance=distance,Radial=radial,Selected=Highlight(b,y)};
            }
            return contacts;
        }
        Map ReadGroup(Bitmap b,int selected,string gap,string mwd,int? cap){
            var contacts=ReadPirates(b,pirateCache);
            CombatFrameProfile.Mark("other");
            if(contacts==null){
                log("pve unverified final_layout "+pirateCache.Failure);
                return Reject("pve_unverified_row");
            }
            if(target==PveManeuver.Target && contacts.Any(c=>!Blood(c.Name)))return Reject("pve_outside_group");
            var current=contacts.Single(c=>c.Row==selected || c.Row==selected-4);
            selected=current.Row;
            if(!current.Selected || contacts.Count(c=>c.Selected)!=1)return Reject("highlight");
            int left=ItemLeft(b);
            if(left==0)return Reject("selected_layout");
            CombatFrameProfile.Mark("itemName");
            int top=ItemNameTop(b,left);
            bool matches=ItemName(b,left,top,current.Name);
            CombatFrameProfile.Mark("selectedDistance");
            int item=SelectedDistance(b,left,top);
            if(item<=0 || !current.Distance.HasValue || Math.Abs(item-current.Distance.Value)>1000)matches=false;
            if(matches)current.Distance=item;
            int range;
            string mode,movingOn;
            CombatFrameProfile.Mark("movement");
            using(var crop=b.Clone(new Rectangle(815,742,290,75),PixelFormat.Format32bppRgb))
                mode=ReadMovement(crop,null,out range,out movingOn);
            if(mode=="?" && gap==null)return Reject("mode");
            if(mode!="none" && gap==null && !contacts.Any(c=>c.Name==movingOn))return Reject("hud_other_target");
            // Only the controller knows whether W is an inherited orbit or a
            // requested maneuver. Forward its actual reading, including null.
            if(range>0 && mode=="E" && range!=30000)return WrongRange(mode,range,30000);
            CombatFrameProfile.Mark("other");
            var group=new PveManeuver(contacts,movingOn,matches);
            log("pve selected="+selected+" item="+item+" matches="+matches+" mode="+mode+" on="+movingOn+
                " contacts="+String.Join(" ",contacts.Select(c=>c.Row+"/"+c.Name+"/"+c.Distance+"/"+c.Radial)));
            var frame=new Map{{"op","frame"},{"run",run},{"ship","317"},{"selection",1},{"revision",1},
                {"target",target},{"validation","shadow_match"},{"mode",mode},{"modeTarget",target},
                {"modeRange",range==0?(int?)null:range}};
            return new Map{{"frame",frame},{"row",selected},{"group",group},{"mwd",mwd},{"cap",cap},{"hudGap",gap}};
        }
    }
}
