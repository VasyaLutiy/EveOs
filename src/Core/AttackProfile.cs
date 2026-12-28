#if DSCAN
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
    // What the client paints a row of pilots with. Every colour is an entry of
    // telemetry/overview-colours.json, this code knows none of them by name.
    internal sealed class RowColour {
        // Lowest and highest red, green and blue of the fill.
        internal sealed class Limits {
            internal readonly int[] Min,Max;
            internal Limits(int[] min,int[] max){Min=min;Max=max;}
            internal bool Has(Color c){return Has(0,c.R) && Has(1,c.G) && Has(2,c.B);}
            bool Has(int i,int v){return v>=Min[i] && v<=Max[i];}
            internal bool Meets(Limits o){return Enumerable.Range(0,3).All(i=>Min[i]<=o.Max[i] && o.Min[i]<=Max[i]);}
        }
        internal string Name,Told;
        // Selected: the row the pilot has chosen is lighter. Null when nobody
        // has seen that yet.
        internal Limits Plain,Selected;
    }
    internal sealed class RowColours {
        internal const string FileName="overview-colours.json";
        const string Where="telemetry/"+FileName+": ";
        internal readonly RowColour[] All;
        RowColours(RowColour[] all){All=all;}
        internal static Exception No(string text){return new InvalidDataException(text);}
        internal RowColour Named(string name){return All.FirstOrDefault(c=>c.Name==name);}
        // Null when no entry fits. Nobody guesses then.
        internal RowColour Find(Color fill,out bool selected){
            foreach(var c in All){
                selected=c.Selected!=null && c.Selected.Has(fill);
                if(selected || c.Plain.Has(fill))return c;
            }
            selected=false;
            return null;
        }
        internal static RowColours Parse(string json){
            try{
                var file=Json.Parse(json).AsMap();
                file.Only("version colours");
                file.Num("version",1,1);
                var all=file.Items("colours",32).Select((v,i)=>{
                    var m=v.AsMap();
                    m.Only("name told plain selected note");
                    string name=m.Str("name"),told=m.Str("told");
                    if(!Regex.IsMatch(name,@"\A"+AttackProfile.Id+@"\z") || told.Trim()=="" || told.Length>40)throw No(Where+"запись "+(i+1)+", нужны name латиницей и told до 40 знаков.");
                    return new RowColour{Name=name,Told=told,Plain=Read(name,m.Get("plain")),Selected=m.Get("selected")==null?null:Read(name,m["selected"])};
                }).ToArray();
                if(all.Length==0)throw No(Where+"нет ни одного цвета.");
                var twice=all.GroupBy(c=>c.Name).FirstOrDefault(g=>g.Count()>1);
                if(twice!=null)throw No(Where+"цвет «"+twice.Key+"» записан дважды.");
                var boxes=all.SelectMany(c=>new[]{new{c.Name,Box=c.Plain},new{c.Name,Box=c.Selected}}).Where(b=>b.Box!=null).ToArray();
                for(int i=0;i<boxes.Length;i++)for(int j=i+1;j<boxes.Length;j++)
                    if(boxes[i].Box.Meets(boxes[j].Box))throw No(Where+"границы «"+boxes[i].Name+"» и «"+boxes[j].Name+"» пересекаются.");
                return new RowColours(all);
            }catch(ArgumentException e){
                // The parser repeats the whole file after the place of the error.
                int rest=e.Message.IndexOf("): ",StringComparison.Ordinal);
                throw No(Where+"не читается, "+(rest<0?e.Message:e.Message.Substring(0,rest+1))+".");
            }
        }
        static RowColour.Limits Read(string name,object value){
            var m=value as Map;
            Func<string,int[]> three=key=>{
                var list=m==null?null:m.Get(key) as object[];
                return list!=null && list.Length==3 && list.All(x=>x is int && (int)x>=0 && (int)x<=255)?list.Cast<int>().ToArray():null;
            };
            int[] min=three("min"),max=three("max");
            if(min==null || max==null || m.Count!=2 || Enumerable.Range(0,3).Any(i=>min[i]>max[i]))
                throw No(Where+"цвет «"+name+"», в min и max нужны по три числа от 0 до 255, min не больше max.");
            return new RowColour.Limits(min,max);
        }
    }
    // Whom to attack: the colours the operator has listed under the active name
    // in pilot.yaml. Everybody else is left alone, and so is a fill that no
    // entry of the data file describes.
    internal sealed class AttackProfile {
        internal const string Id="[A-Za-z][A-Za-z0-9_-]*",Active="attackProfile",Section="attackProfiles";
        const string Where="pilot.yaml, ";
        // Null when pilot.yaml names none. Then nobody is an enemy by his colour.
        internal readonly string Name;
        internal readonly RowColour[] Colours;
        internal readonly RowColours Known;
        AttackProfile(string name,RowColour[] attack,RowColours known){Name=name;Colours=attack;Known=known;}
        internal bool Attacks(RowColour c){return c!=null && Colours.Contains(c);}
        internal string Told {get{return Tell(Colours);}}
        internal static string Tell(IEnumerable<RowColour> some){return String.Join(", ",some.Select(c=>c.Told));}
        internal object Report(){return new {name=Name,colours=Colours.Select(c=>c.Name).ToArray()};}

        // The two keys of pilot.yaml. PilotProfile checks the rest of the file.
        internal static AttackProfile Read(string yaml,RowColours known){
            string active=null;
            var lists=new Dictionary<string,string>();
            bool section=false,any=false;
            foreach(string raw in yaml.Replace("\r\n","\n").Split('\n')){
                int comment=raw.IndexOf('#');
                string s=(comment<0?raw:raw.Substring(0,comment)).TrimEnd(' ');
                int colon=s.IndexOf(':');
                if(colon<0)continue;
                string key=s.Substring(0,colon).Trim(' '),value=s.Substring(colon+1).Trim(' ');
                if(s[0]!=' '){
                    section=key==Section;
                    any|=section || key==Active;
                    if(key==Active)active=value;
                }else if(section){
                    if(lists.ContainsKey(key))throw RowColours.No(Where+Section+": профиль «"+key+"» записан дважды.");
                    lists.Add(key,value);
                }
            }
            if(!any)return new AttackProfile(null,new RowColour[0],known);
            var profiles=lists.ToDictionary(p=>p.Key,p=>Colour(p.Key,p.Value,known));
            if(String.IsNullOrEmpty(active))throw RowColours.No(Where+"не указан "+Active+". Есть: "+String.Join(", ",lists.Keys)+".");
            if(!profiles.ContainsKey(active))throw RowColours.No(Where+Active+": профиля «"+active+"» нет. Есть: "+String.Join(", ",lists.Keys)+".");
            return new AttackProfile(active,profiles[active],known);
        }
        static RowColour[] Colour(string profile,string value,RowColours known){
            string at=Where+Section+", «"+profile+"»: ";
            if(!value.StartsWith("[") || !value.EndsWith("]") || value.Length<2)throw RowColours.No(at+"нужен список цветов в квадратных скобках.");
            string inside=value.Substring(1,value.Length-2).Trim(' ');
            if(inside=="")throw RowColours.No(at+"список цветов пуст.");
            var names=inside.Split(',').Select(n=>n.Trim(' ')).ToArray();
            string odd=names.FirstOrDefault(n=>known.Named(n)==null);
            if(odd!=null)throw RowColours.No(at+"цвета «"+odd+"» нет в telemetry/"+RowColours.FileName+". Есть: "+String.Join(", ",known.All.Select(c=>c.Name))+".");
            if(names.Distinct().Count()!=names.Length)throw RowColours.No(at+"цвет повторяется.");
            return names.Select(known.Named).ToArray();
        }

        static string Folder(string name){
            var dir=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            if(dir.Name.StartsWith("mouse-",StringComparison.OrdinalIgnoreCase))dir=dir.Parent;
            return Path.Combine(dir.Parent.FullName,name);
        }
        internal static RowColours FromFile(){
            string file=Path.Combine(Folder("telemetry"),RowColours.FileName);
            if(!File.Exists(file))throw RowColours.No("Нет файла цветов telemetry/"+RowColours.FileName+".");
            return RowColours.Parse(File.ReadAllText(file,new UTF8Encoding(false,true)));
        }
        static readonly Lazy<AttackProfile> loaded=new Lazy<AttackProfile>(()=>
            Read(File.ReadAllText(Path.Combine(Folder("pilot-control"),"pilot.yaml"),new UTF8Encoding(false,true)),FromFile()));
        static volatile AttackProfile used;
        // Fixed at the start of a session, later edits of the file wait for the next.
        internal static void Use(AttackProfile p){used=p;}
        internal static AttackProfile Current {get{return used??loaded.Value;}}
    }
}
#endif
