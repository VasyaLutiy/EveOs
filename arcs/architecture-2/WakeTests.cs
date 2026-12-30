#if !WAKE_TESTS || !DIRECT_GUARD_TESTS
#error Only for the offline builds.
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Signals to the pilot, #133. Without the game, without a model and without
    // Codex: its side is played by StandIn. tests\wake_window.py runs the same
    // code with the real Codex.
    static class WakeTests
    {
        static int failed;
        static string Temp;
        static void Run(string name,Func<string> test){
            var t=Stopwatch.StartNew();
            string wrong;
            try{wrong=test();}catch(Exception e){wrong=e.ToString();}
            if(wrong!=null)failed++;
            Console.WriteLine((wrong==null?"PASS ":"FAIL ")+name+" ("+t.ElapsedMilliseconds+" ms)"+(wrong==null?"":"\r\n  "+wrong));
        }

        // Pictures by numbers: one look a step.
        sealed class Story {
            internal readonly WakeRule Rule=new WakeRule();
            internal readonly List<string> Said=new List<string>(),Notes=new List<string>();
            internal readonly List<WakeRule.Event> Events=new List<WakeRule.Event>();
            internal long At;
            internal string Tab="A";
            internal bool Shows=true;
            internal double? Mps=150;
            internal WarpSpeed.Scale Unit=WarpSpeed.Scale.Metres;
            internal bool HudGone;
            // The table is whole and has no pilots. Only together with -1.
            internal bool Blank;
            // The table of pilots. Any other tab knows only the icons of NPCs.
            internal bool Players=true;
            // enemies: -1 when the list cannot be read.
            internal Story Look(int enemies,int times=1,int stepMs=1000,int nearestM=106000,int unread=0){
                for(int i=0;i<times;i++){
                    At+=stepMs;
                    Step(enemies,nearestM,unread);
                }
                return this;
            }
            void Step(int enemies,int nearestM,int unread){
                var e=Rule.Observe(new WakeRule.Look{At=At,Blank=Blank && enemies<0,Pilots=Players && enemies>=0?new PilotRow[0]:null,Tab=enemies<0?null:Tab,TabShows=Shows,
                    Enemies=enemies<0?null:new ChaseRule.Presence{Seen=enemies,NearestM=enemies>0 && unread<enemies?nearestM:(int?)null,DistanceUnread=unread},
                    Speed=HudGone?new WarpSpeed():new WarpSpeed{Unit=Unit,Mps=Mps}});
                Notes.AddRange(Rule.Notes);
                if(e!=null){Events.Add(e);Said.Add(WakeWords.Say(e,0));}
            }
            // Falls like a real one: by the same share a second. rate is the ship.
            internal Story Warp(double rate,Func<double,int> enemies,double until=20,int stepMs=350){
                Unit=WarpSpeed.Scale.Au;Mps=null;Look(enemies(5e9),4,stepMs);
                for(double v=5e9;v>until;v*=Math.Exp(-rate*stepMs/1000.0)){
                    Unit=v>=1e10?WarpSpeed.Scale.Au:v>=10000?WarpSpeed.Scale.Kilometres:WarpSpeed.Scale.Metres;Mps=v;
                    Look(enemies(v),1,stepMs);
                }
                return this;
            }
        }
        static string Expect(Story s,params string[] said){
            return s.Said.SequenceEqual(said)?null:"said ["+String.Join(" | ",s.Said)+"] notes "+String.Join(",",s.Notes);
        }
        const string Enemy1="[EveOS] В Overview враг: 1 строка, ближайший 106 км.",Free="[EveOS] Корабль вышел из варпа. В Overview врагов нет.";

        static string Appears(){
            return Expect(new Story().Look(0,5).Look(1,30),Enemy1)??
                // One picture is not enough, and what was there from the start is no news.
                Expect(new Story().Look(0,5).Look(1).Look(0,5))??Expect(new Story().Look(3,30))??
                // More of them, fewer of them: still the same arrival.
                Expect(new Story().Look(0,5).Look(1,5).Look(4,5).Look(2,5),Enemy1);
        }
        // One pilot after another: speed, the end of a cut one, the sign of Radial.
        sealed class Contact {
            internal readonly WakeRule Rule=new WakeRule();
            internal readonly List<string> Said=new List<string>();
            internal long At;
            static double[] Name(int who){var r=new Random(who);return Enumerable.Range(0,72*14).Select(i=>r.Next(3)==0?200.0:0).ToArray();}
            internal static PilotRow Row(int m,int? speed,bool? closer=null,int who=1,string colour="red"){
                bool whole=speed<10000;
                var painted=AttackProfile.Current.Known.Named(colour??"");
                bool enemy=AttackProfile.Current.Attacks(painted);
                return new PilotRow{Colour=painted,Enemy=enemy,Name=Name(who),Closer=closer,SpeedAtLeast=whole?null:speed,
                    Contact=new OverviewContact{Distance=m<0?(int?)null:m,Velocity=whole?speed:null,Hostile=enemy}};
            }
            internal Contact Look(int stepMs,params PilotRow[] rows){
                At+=stepMs;
                var o=new WakeRule.Look{At=At,Tab="A",TabShows=true,Pilots=rows,Speed=new WarpSpeed{Unit=WarpSpeed.Scale.Metres,Mps=0}};
                WakeWatch.Count(o);
                var e=Rule.Observe(o);
                if(e!=null)Said.Add(WakeWords.Say(e,0).Substring(WakeWords.Mark.Length));
                return this;
            }
            // Another tab, where only the icons of NPCs count. -1: one without Militia, for the gates.
            internal Contact Other(int npc,int times){
                for(int i=0;i<times;i++){
                    At+=1000;
                    var e=Rule.Observe(new WakeRule.Look{At=At,Tab=npc<0?null:"B",TabShows=true,Blank=npc<0,Speed=new WarpSpeed{Unit=WarpSpeed.Scale.Metres,Mps=0},
                        Enemies=npc<0?null:new ChaseRule.Presence{Seen=npc,NearestM=npc>0?20000:(int?)null}});
                    if(e!=null)Said.Add(WakeWords.Say(e,0).Substring(WakeWords.Mark.Length));
                }
                return this;
            }
            // hidden: the names of so many cannot be read.
            internal Contact Camp(int from,int many,int times,int hidden=0){
                for(int i=0;i<times;i++)Look(1000,Enumerable.Range(from,many).Select(w=>{var r=Row(15000+w*1000,0,null,w);if(w<from+hidden)r.Name=null;return r;}).ToArray());
                return this;
            }
            internal Contact Empty(int times=1){for(int i=0;i<times;i++)Look(1000);return this;}
            internal string Expect(params string[] said){return Said.SequenceEqual(said)?null:"said ["+String.Join(" | ",Said)+"]";}
        }
        const string Comes="Вражеский пилот (красный) в варпе, приближается: 653 км.",Lands="Вражеский пилот (красный) вышел из варпа: 12 км, скорость 98 м/с.";
        static string Pilots(){
            Func<int,int?,bool?,PilotRow> r=(m,v,c)=>Contact.Row(m,v,c);
            Func<Contact> comes=()=>new Contact().Empty(3).Look(1000,r(900000,1000000,true)).Look(120,r(653000,1000000,true));
            // Comes, lands, flies, leaves. Also when the second picture shows no sign.
            string wrong=comes().Look(120,r(13000,6699,true)).Look(120,r(12000,98,false)).Look(120,r(14000,224,false)).Look(120,r(14000,299,false))
                .Look(120,r(22000,51000,false)).Look(120,r(-1,1000000,false)).Look(120,r(-1,1000000,null)).Empty(9).Expect(Comes,Lands);
            if(wrong!=null)return wrong;
            // The speed stays unread for a moment, the row is hidden for one.
            wrong=comes().Look(120,r(40000,null,null)).Look(120).Look(120,r(12000,98,null)).Expect(Comes,Lands);
            if(wrong!=null)return "gap: "+wrong;
            // The picture at 100 m/s was missed: faster again, or no slower a repaint later.
            wrong=comes().Look(120,r(13000,400,true)).Look(120,r(13000,430,true)).Look(120,r(13000,900,true)).Expect(Comes,"Вражеский пилот (красный) вышел из варпа: 13 км, скорость 430 м/с.")??
                comes().Look(120,r(13000,400,true)).Look(120,r(13000,400,true)).Look(120,r(13000,400,true)).Expect(Comes)??
                comes().Look(120,r(13000,400,true)).Look(350,r(14000,400,true)).Look(350,r(14000,400,true)).Expect(Comes,"Вражеский пилот (красный) вышел из варпа: 14 км, скорость 400 м/с.")??
                // A list that is not repainted.
                comes().Look(120,r(13000,6699,true)).Empty(4).Look(120,r(13000,6699,true)).Look(1000,r(13000,6699,true)).Look(1000,r(13000,6699,true)).Expect(Comes);
            if(wrong!=null)return "missed: "+wrong;
            // Was here when we came, warps off, and one who only passes by.
            wrong=new Contact().Look(1000,r(12000,300,false)).Look(1000,r(12000,300,false)).Look(350,r(30000,51000,false)).Look(120,r(-1,1000000,false)).Look(120,r(-1,90,false)).Empty(9).Expect()??
                comes().Look(120,r(-1,1000000,false)).Look(120,r(-1,98,false)).Empty(9).Expect(Comes);
            if(wrong!=null)return "leaves: "+wrong;
            // One picture alone, a fast drive, and a warp to nowhere in particular.
            wrong=new Contact().Empty(3).Look(1000,r(653000,1000000,true)).Empty(9).Expect()??
                new Contact().Empty(3).Look(1000,r(21000,9000,true)).Look(120,r(19000,11000,true)).Look(120,r(17000,90,true)).Expect("В Overview враг (красный): 1 строка, ближайший 19 км.");
            if(wrong!=null)return "no warp: "+wrong;
            // Comes a second time.
            wrong=comes().Look(120,r(12000,98,null)).Look(120,r(22000,51000,false)).Empty(9).Look(1000,r(653000,1000000,true)).Look(120,r(653000,1000000,true)).Look(120,r(12000,98,null)).Expect(Comes,Lands,Comes,Lands);
            return wrong==null?null:"again: "+wrong;
        }
        static string Sides(){
            Func<int,int,int?,bool?,string,PilotRow> r=(who,m,v,c,colour)=>Contact.Row(m,v,c,who,colour);
            // Ours and strangers of a known colour come and go without a word.
            foreach(string side in new[]{"blue","grey"}){
                string no=new Contact().Empty(3).Look(1000,r(1,653000,1000000,true,side)).Look(120,r(1,600000,1000000,true,side)).Look(120,r(1,12000,98,null,side)).Look(1000,r(1,12000,98,null,side)).Expect();
                if(no!=null)return side+": "+no;
            }
            string u=null,e="red";
            string wrong=new Contact().Empty(3).Look(1000,r(1,653000,1000000,true,u)).Look(120,r(1,653000,1000000,true,u)).Look(120,r(1,12000,98,null,u))
                .Expect("Пилот, сторона не распознана, в варпе, приближается: 653 км.","Пилот, сторона не распознана, вышел из варпа: 12 км, скорость 98 м/с.")??
                // Not in warp. An enemy beside him is news.
                new Contact().Empty(3).Look(1000,r(1,30000,200,null,u)).Look(350,r(1,30000,200,null,u)).Look(1000,r(1,30000,200,null,u),r(2,40000,200,null,e)).Look(350,r(1,30000,200,null,u),r(2,40000,200,null,e))
                .Expect("В Overview пилот, сторона не распознана: 1 строка, ближайший 30 км.","В Overview враг (красный): 1 строка, ближайший 40 км.");
            if(wrong!=null)return wrong;
            // Two enemies and an ally between them. The rows change places.
            return new Contact().Empty(3).Look(1000,r(1,653000,1000000,true,e),r(2,700000,1000000,true,e)).Look(120,r(1,653000,1000000,true,e),r(3,660000,1000000,true,"blue"),r(2,700000,1000000,true,e))
                .Look(120,r(3,9000,50,null,"blue"),r(2,12000,98,null,e),r(1,13000,1400,true,e)).Look(120,r(3,9000,50,null,"blue"),r(1,12000,98,null,e),r(2,12000,150,null,e))
                .Expect("Вражеские пилоты (красный) в варпе, приближаются: 2, ближайший 653 км.",Lands,Lands)??
                (WakeWords.Say(new WakeRule.Event{Kind=WakeRule.Kind.Landed,Rows=2,Unread=1,NearestM=9870,SpeedMps=1200,Colours="красный, оранжевый"},0)=="[EveOS] Вражеские пилоты (красный, оранжевый) вышли из варпа: 2, ближайший из прочитанных 9,9 км, его скорость 1 200 м/с."?null:"words of two");
        }
        static string Repo(string file){return File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",file));}
        static string Colours(){
            var known=AttackProfile.FromFile();
            Func<int,int,int,string> name=(red,green,blue)=>{bool chosen;var c=known.Find(Color.FromArgb(red,green,blue),out chosen);return c==null?null:c.Name+(chosen?" chosen":"");};
            // As the client painted them on 28 December.
            string seen=String.Join(",",name(102,6,5),name(109,18,19),name(109,22,22),name(129,50,3),name(132,50,5),name(135,60,16),name(141,67,26),name(31,69,132),name(95,97,96));
            if(seen!="red,red chosen,red chosen,orange,orange,orange chosen,orange chosen,blue,grey")return seen;
            // Background, a chosen row, brown, green, violet, a red one fading out.
            return new[]{name(10,11,13),name(26,40,46),name(110,55,5),name(20,100,30),name(90,30,120),name(32,11,10)}.All(x=>x==null)?null:"a colour nobody described";
        }
        const string Violet="{\"name\":\"violet\",\"told\":\"фиолетовый\",\"plain\":{\"min\":[80,20,110],\"max\":[100,40,130]},\"selected\":null}",OneColour="{\"version\":1,\"colours\":["+Violet+"]}";
        // Colours and profiles are data: what is added there works, what is wrong is refused.
        static string Profiles(){
            var known=AttackProfile.FromFile();
            Func<string,string> no=yaml=>{try{AttackProfile.Read(yaml,known);return null;}catch(InvalidDataException e){return e.Message;}};
            Func<string,string> bad=json=>{try{RowColours.Parse(json);return null;}catch(InvalidDataException e){return e.Message;}};
            var shipped=AttackProfile.Read(Repo("pilot-control\\pilot.yaml"),known);
            if(shipped.Name!="fw" || shipped.Told!="красный, оранжевый")return "shipped "+shipped.Name+" "+shipped.Told;
            foreach(string line in Repo("pilot-control\\pilot.yaml").Split('\n').SkipWhile(x=>!x.StartsWith("attackProfiles:")).Skip(1).TakeWhile(x=>x.StartsWith("  ")))
                if(line.Contains("blue"))return "blue is attacked by "+line;
            if(AttackProfile.Read("version: 1",known).Colours.Length!=0)return "a file without profiles attacks";
            string two="attackProfile: a\nattackProfiles:\n  a: [red]\n  b: ";
            foreach(var x in new Dictionary<string,string>{
                {"attackProfile: x\nattackProfiles:\n  a: [red]","профиля «x» нет. Есть: a."},{"attackProfiles:\n  a: [red]","не указан attackProfile"},{"attackProfile: a","профиля «a» нет"},
                {two+"[]","список цветов пуст"},{two+"red","в квадратных скобках"},{two+"[pink]","цвета «pink» нет"},{two+"[red, red]","повторяется"},{two+"[red]\n  b: [red]","записан дважды"}}){
                string said=no(x.Key);
                if(said==null || !said.Contains(x.Value))return x.Key+" → "+said;
            }
            if(bad(OneColour)!=null)return bad(OneColour);
            foreach(var x in new Dictionary<string,string>{
                {OneColour.Replace(Violet,Violet+","+Violet),"записан дважды"},{OneColour.Replace("\"selected\":null","\"selected\":{\"min\":[100,40,130],\"max\":[120,60,150]}"),"пересекаются"},
                {OneColour.Replace("[80,20,110]","[180,20,110]"),"min не больше max"},{OneColour.Replace("[80,20,110]","[80,20]"),"по три числа"},{OneColour.Replace("130]","300]"),"по три числа"},
                {OneColour.Replace("violet","1"),"name латиницей"},{"{}","не читается"},{"x","не читается"}}){
                string said=bad(x.Key);
                if(said==null || !said.Contains(x.Value))return x.Key+" → "+said;
            }
            // A new colour, only by the two files. Then it is gone again.
            bool chosen;
            var own=AttackProfile.Read("attackProfile: mine\nattackProfiles:\n  mine: [violet]\n",RowColours.Parse(OneColour));
            if(!own.Attacks(own.Known.Find(Color.FromArgb(90,30,120),out chosen)) || own.Known.Find(Color.FromArgb(102,6,5),out chosen)!=null)return "the new colour";
            // The same grey pilot: a stranger in one profile, an enemy in the other.
            Func<string,Contact> comes=colour=>new Contact().Empty(3).Look(1000,Contact.Row(653000,1000000,true,1,colour)).Look(120,Contact.Row(653000,1000000,true,1,colour)).Look(120,Contact.Row(12000,98,null,1,colour));
            try{
                string wrong=comes("grey").Expect();
                if(wrong!=null)return "fw: "+wrong;
                AttackProfile.Use(AttackProfile.Read(Repo("pilot-control\\pilot.yaml").Replace("attackProfile: fw","attackProfile: nullsec"),known));
                wrong=comes("grey").Expect("Вражеский пилот (серый) в варпе, приближается: 653 км.","Вражеский пилот (серый) вышел из варпа: 12 км, скорость 98 м/с.")??comes("blue").Expect()??
                    comes("orange").Expect("Вражеский пилот (оранжевый) в варпе, приближается: 653 км.","Вражеский пилот (оранжевый) вышел из варпа: 12 км, скорость 98 м/с.");
                return wrong==null?null:"nullsec: "+wrong;
            }finally{AttackProfile.Use(null);}
        }
        // What was told on one tab does not silence the other one (#172).
        static string Turned(){
            const string Npc="В Overview враг: 1 строка, ближайший 20 км.",Seven="В Overview враг (красный): 7 строк, ближайший 16 км.",Others="В Overview враг (красный): 7 строк, ближайший 36 км.";
            Func<Contact> camp=()=>new Contact().Other(0,3).Other(1,5).Camp(1,7,5);
            string wrong=camp().Expect(Npc,Seven);
            if(wrong!=null)return "an NPC before: "+wrong;
            // To and fro, short and long, over all three kinds of tabs.
            var c=camp();
            for(int i=0;i<4;i++)c.Other(1,1+4*i).Camp(1,7,1+3*i).Other(0,1+3*i).Camp(1,7,2).Other(-1,1+3*i).Camp(1,7,2);
            wrong=c.Expect(Npc,Seven);
            if(wrong!=null)return "to and fro: "+wrong;
            // Nobody on the tab before: as ever.
            wrong=new Contact().Other(0,5).Camp(1,7,5).Expect(Seven)??new Contact().Empty(3).Camp(1,7,5).Expect(Seven)??new Contact().Camp(1,7,5).Other(0,9).Camp(1,7,5).Expect();
            if(wrong!=null)return "no NPC: "+wrong;
            // A jump while another tab is open, and others stand on the far side.
            foreach(int tab in new[]{0,1,-1}){
                wrong=camp().Other(tab,4).Camp(21,7,5).Other(tab,2).Camp(21,7,5).Expect(Npc,Seven,Others);
                if(wrong!=null)return "others, tab "+tab+": "+wrong;
            }
            // Somebody else on one picture alone.
            wrong=camp().Other(1,3).Camp(21,7,1).Camp(1,7,5).Expect(Npc,Seven);
            if(wrong!=null)return "one picture: "+wrong;
            // Other icons were there from the start, before anything was told.
            wrong=new Contact().Other(1,5).Camp(1,7,5).Other(1,5).Camp(1,7,5).Expect(Seven);
            if(wrong!=null)return "icons from the start: "+wrong;
            // Nobody can say who it is, so it is told again, once for each change of the tab.
            foreach(int hidden in new[]{1,7}){
                wrong=camp().Other(1,3).Camp(1,7,20,hidden).Expect(Npc,Seven,Seven)??new Contact().Other(0,3).Camp(1,7,20,hidden).Expect(Seven);
                if(wrong!=null)return hidden+" without a name: "+wrong;
            }
            // Hidden for one picture alone.
            wrong=camp().Other(1,3).Camp(1,7,1,2).Camp(1,7,9).Expect(Npc,Seven);
            if(wrong!=null)return "hidden once: "+wrong;
            // They were gone, and the same ones come again.
            return camp().Empty(8).Other(1,2).Camp(1,7,5).Expect(Npc,Seven,Seven);
        }
        static string Hidden(){
            // Short gaps, an unread list and a tab that never shows enemies.
            var s=new Story().Look(0,3).Look(1,5);
            for(int i=0;i<10;i++)s.Look(0,3).Look(-1,4).Look(1,2);
            s.Tab="B";s.Shows=false;s.Look(0,60);
            s.Tab="A";s.Shows=true;s.Look(1,5);
            string wrong=Expect(s,Enemy1);
            if(wrong!=null)return wrong;
            // Really gone, then another one.
            return Expect(s.Look(0,8).Look(1,5),Enemy1,Enemy1);
        }
        static string WarpOut(){
            // Three ships that brake differently. No number of theirs is in the rule.
            foreach(double rate in new[]{.6,1.0,2.0}){
                foreach(double seen in new[]{2e5,4000.0}){
                    var s=new Story().Look(0,4).Warp(rate,v=>v<=seen?3:0);
                    if(s.Events.Count!=1 || s.Events[0].Kind!=WakeRule.Kind.Enemy || !s.Events[0].InWarp)return rate+" "+seen+": "+Expect(s);
                    double v0=5e9;
                    long first=s.At;
                    for(double v=v0;v>20;v*=Math.Exp(-rate*.35))first-=350;
                    double truth=(Math.Log(v0/WakeRule.ExitMps)/rate)-(s.Events[0].At-first-350)/1000.0;
                    if(!s.Events[0].ExitS.HasValue || Math.Abs(s.Events[0].ExitS.Value-truth)>.3)return "exit in "+s.Events[0].ExitS+", truth "+truth+" at rate "+rate;
                    if(s.Look(3,30).Events.Count!=1)return "said twice";
                    // Seen just after the brake began: the cruise is not part of the line.
                    var c=new Story().Look(0,4);
                    c.Unit=WarpSpeed.Scale.Kilometres;c.Mps=5e9;c.Look(0,8,350);
                    for(int i=1;i<=3;i++){c.Mps=5e9*Math.Exp(-rate*.35*i);c.Look(i>1?3:0,1,350);}
                    if(c.Events.Count!=1 || c.Events[0].ExitS.HasValue && Math.Abs(c.Events[0].ExitS.Value-(Math.Log(5e9/WakeRule.ExitMps)/rate-1.05))>2)
                        return "cruise "+rate+": "+(c.Events.Count==1?c.Events[0].ExitS:null);
                }
            }
            return Expect(new Story().Look(0,4).Warp(1,v=>0).Look(0,30),Free);
        }
        static string WarpWords(){
            var unknown=new Story{Shows=false}.Look(0,4).Warp(1,v=>0).Look(0,9);
            var unread=new Story().Look(0,4).Warp(1,v=>-1).Look(-1,9);
            // A tab where players are not told never says that there is no enemy.
            foreach(bool shows in new[]{true,false}){
                string wrong=Expect(new Story{Players=false,Shows=shows}.Look(0,4).Warp(1,v=>0).Look(0,9),shows?NpcOnly:NpcOnly.Replace("не видно.","не видно, но она ещё ни разу их не показывала."));
                if(wrong!=null)return "players: "+wrong;
            }
            return Expect(unknown,"[EveOS] Корабль вышел из варпа. В открытой вкладке Overview врагов не видно, но она ещё ни разу их не показывала.")??
                Expect(unread,"[EveOS] Корабль вышел из варпа. Открытая вкладка Overview не читается, есть ли враги, неизвестно.");
        }
        const string Left="[EveOS] Корабль вышел из варпа.",Covered=Left+" Открытая вкладка Overview не читается, есть ли враги, неизвестно.",
            Told=Left+" На открытой вкладке Overview нет колонки Militia, врагов по ней EveOS не распознаёт. Пока открыта такая вкладка, буду сообщать только о выходе из варпа.";
        const string NpcOnly=Left+" На открытой вкладке Overview враждебных NPC не видно. Игроков по ней EveOS не распознаёт, есть ли враги среди них, неизвестно.";
        // Four warps along the gates: explained once, then only the end of the warp.
        static string NoPilots(){
            Func<Story,Story> jump=x=>{x.Unit=WarpSpeed.Scale.Metres;x.Mps=0;return x.Look(-1,9).Warp(1,v=>-1).Look(-1,9);};
            var s=new Story{Blank=true};
            string wrong=Expect(jump(jump(jump(jump(s)))),Told,Left,Left,Left);
            if(wrong!=null)return wrong;
            // Something over the headings is another matter, and no reason to explain again.
            s.Blank=false;jump(s);s.Blank=true;jump(s);
            wrong=Expect(s,Told,Left,Left,Left,Covered,Left);
            if(wrong!=null)return "covered: "+wrong;
            // A tab with pilots was open in between.
            s.Look(0,9);
            wrong=Expect(jump(s),Told,Left,Left,Left,Covered,Left,Told);
            if(wrong!=null)return "after another tab: "+wrong;
            // An enemy was on the list, then the tab for the gates was opened and the ship
            // left. The end of the warp still wakes, and whoever waits there is news.
            var e=new Story{Blank=true}.Look(0,4).Look(1,5);
            wrong=Expect(jump(e).Look(2,3),Enemy1,Told,"[EveOS] В Overview враг: 2 строки, ближайший 106 км.");
            if(wrong!=null)return "left behind: "+wrong;
            // The moment after a click: the new table under the name of the old tab. Only
            // a table that stays there tells what the tab is.
            var tabs=new WakeTabs(Path.Combine(Temp,"no-tabs.json"));
            foreach(int at in new[]{0,9000}){tabs.Read("gates",at);tabs.Read(null,at+1000);}
            tabs.Read("pilots",20000);tabs.Read("pilots",21000);
            if(tabs.WasRead("gates") || tabs.WasRead("pilots"))return "a moment counts as read";
            tabs.Read("pilots",22000);
            return tabs.WasRead("pilots") && !tabs.WasRead("gates")?null:"a tab that stays is not remembered";
        }
        static string WarpMisses(){
            // The numbers cannot be read: no time in the message.
            var s=new Story().Look(0,4);
            s.Unit=WarpSpeed.Scale.Au;s.Mps=null;s.Look(0,6);
            string wrong=Expect(s.Look(2,3),"[EveOS] В Overview враг: 2 строки, ближайший 106 км. Корабль ещё в варпе.");
            if(wrong!=null)return wrong;
            // Leaves the warp under its own drive and never shows less than 100 m/s.
            var fast=new Story().Look(0,4).Warp(1,v=>0,900);
            fast.Unit=WarpSpeed.Scale.Metres;fast.Mps=900;fast.Look(0,3);fast.Mps=1400;
            wrong=Expect(fast.Look(0,9),Free);
            if(wrong!=null)return "own drive: "+wrong;
            // The number at the end is never read. The end is told late, and not twice.
            var mute=new Story().Look(0,4).Warp(1,v=>0,900);
            mute.Unit=WarpSpeed.Scale.Metres;mute.Mps=null;
            wrong=Expect(mute.Look(0,6));
            if(wrong!=null)return "unread number, too early: "+wrong;
            wrong=Expect(mute.Look(0,30),Free);
            if(wrong!=null || mute.Rule.Warping)return "unread number: "+wrong;
            // EVE was behind another window when it ended.
            var away=new Story().Look(0,4);
            away.Unit=WarpSpeed.Scale.Au;away.Mps=null;away.Look(0,4);
            away.At+=60000;away.Unit=WarpSpeed.Scale.Metres;away.Mps=0;
            wrong=Expect(away.Look(0,9));
            if(wrong!=null)return "unseen end: "+wrong;
            // Plain flight, also with a very fast drive, is no warp.
            var drive=new Story{Unit=WarpSpeed.Scale.Kilometres,Mps=14000};
            wrong=Expect(drive.Look(0,20));
            if(wrong!=null)return "drive: "+wrong;
            // The enemies stay behind, others wait at the end.
            var next=new Story().Look(0,3).Look(1,5).Warp(1,v=>v<4000?1:0).Look(1,9);
            return next.Said.Count==2 && next.Said[0]==Enemy1 && next.Said[1].StartsWith(Enemy1,StringComparison.Ordinal)?null:"second place: "+Expect(next);
        }
        static string Gone(){
            // Docked: neither the list nor the HUD. Not a word, and no old count after it.
            var s=new Story().Look(0,3).Look(2,3);
            s.HudGone=true;s.Look(-1,30);s.HudGone=false;
            if(s.Look(0,3).Look(1,3).Said.Count!=2)return Expect(s);
            // The reflex had the ship. Whoever is there afterwards is no news.
            var r=new Story().Look(0,5);
            r.Rule.Forget();
            return Expect(r.Look(2,20));
        }
        // No flight thread or device. Read the same observation through the tool
        // and in a delayed notification, even after a new target has appeared.
        static string CombatBrief(){
            var plan=Blueprint.Parse(Repo(@"docs\blueprints\astero.json"));
            var ship=ShipPassport.Parse(Repo(@"docs\blueprints\astero.ship.json"));
            var run=new BlueprintRun(new Map{{"blueprint","test"},{"requestId","one"}},60,plan,ship,null);
            var flight=new BlueprintFlight(plan,ship,null,null,null,null,null,null);
            run.Attach(flight,null);
            Func<Map> status=()=>Json.Parse((string)Json.Parse(Json.Encode(run.Read(0))).AsMap().Items("content",1)[0].AsMap()["text"]).AsMap();
            var empty=status();
            foreach(string key in new[]{"capturedUtc","target","distanceM","closingMps","ageMs","shieldPct","shieldMaxPct","shieldLeftSec","modules"})
                if(empty[key]!=null)return "before any picture: "+key;
            var utc=new DateTime(2026,12,30,12,30,0,DateTimeKind.Utc);
            var values=new Dictionary<string,double?>{
                {Blueprint.Distance.Name,8543},{Blueprint.Closing.Name,219},{Blueprint.Shield.Name,45.5},{Blueprint.ShieldLeft.Name,7.25},
                {Blueprint.Ordered.Name,1},{Blueprint.WebOn.Name,0},{Blueprint.WeaponOn.Name,1}};
            var frame=new BlueprintFlight.Moment{At=100,Utc=utc,View=new BlueprintSight.View{
                DistanceFrom="overview",Order="W",OrderOn="target",OrderRangeM=3500,Readings=new RuleTable.Readings{Subject=3,Values=values}}};
            flight.Latest=frame;
            var s=status();
            var modules=s["modules"].AsMap();
            if(!Equals(s["capturedUtc"],ChaseWriter.Stamp(utc)) || !Equals(s["orderOnTarget"],"yes") ||
                !Equals(modules["weapon"],"on") || !Equals(modules["web"],"off") || !Equals(modules["scrambler"],"unread") ||
                Convert.ToDouble(s["closingMps"])!=219 || Convert.ToDouble(s["shieldPct"])!=45.5 ||
                s["shieldMaxPct"]!=null || Convert.ToDouble(s["shieldLeftSec"])!=7.25)return Json.Encode(s);
            var next=new BlueprintFlight.Moment{At=850,Utc=utc.AddMilliseconds(750),View=new BlueprintSight.View{
                DistanceFrom="overview",OrderAssumed=true,Readings=new RuleTable.Readings{Subject=4,Values=new Dictionary<string,double?>{
                    {Blueprint.Closing.Name,-197},{Blueprint.Distance.Name,9321},{Blueprint.Ordered.Name,0},{Blueprint.Shield.Name,Blueprint.Shield.Floor}}}}};
            next.View.AtMost.Add(Blueprint.Shield.Name);
            flight.Latest=next;
            string delayed=frame.Brief(run.Name,2100);
            foreach(string part in new[]{"capturedUtc="+ChaseWriter.Stamp(utc)+" ageMs=2000 ","blueprint=test target=3 distanceM=8543 closingMps=219 ",
                "order="+s["order"]+" orderOnTarget=yes ","shieldPct=45.5 shieldMaxPct=? shieldLeftSec=7.25 ","weapon:on","web:off","scrambler:unread"})
                if(!delayed.Contains(part))return delayed;
            s=status();
            string low=next.Brief(run.Name,900);
            if(Convert.ToDouble(s["closingMps"])!=-197 || !Equals(s["orderOnTarget"],"unread") || s["shieldLeftSec"]!=null ||
                Convert.ToDouble(s["shieldPct"])!=Blueprint.Shield.Floor || !Equals(s["shieldMaxPct"],s["shieldPct"]) ||
                !low.Contains("target=4 distanceM=9321 closingMps=-197 ") || !low.Contains("shieldMaxPct="+Blueprint.Shield.Floor+" shieldLeftSec=? ") ||
                !low.Contains("shieldPct=? ") || !low.Contains("weapon:unread"))return low+" "+Json.Encode(s);
            next.View.DistanceFrom="card";
            next.View.AtMost.Clear();
            next.View.Readings.Values[Blueprint.Shield.Name]=0;
            s=status();
            if(s["closingMps"]!=null || s["shieldPct"]==null || Convert.ToDouble(s["shieldPct"])!=0 || s["shieldMaxPct"]!=null ||
                !next.Brief(run.Name,950).Contains("shieldPct=0 shieldMaxPct=? "))return Json.Encode(s);
            next.View.Issue="target_unproven";
            next.View.OrderAssumed=false;
            string uncertain=next.Brief(run.Name,1000);
            if(!uncertain.Contains("target=? ") || !uncertain.Contains("closingMps=? ") || !uncertain.Contains("orderOnTarget=unread "))return uncertain;
            if(BlueprintFlight.Last(flight,run.Name,"capsule").Contains("shieldPct="))return "ship readings attributed to capsule";
            flight.Latest=new BlueprintFlight.Moment{Utc=utc.AddSeconds(1),At=1100,View=new BlueprintSight.View{Readings=new RuleTable.Readings()}};
            run.Finish("pilot_stop",null);
            s=status();
            if(!Equals(s["state"],"stopped") || s["ageMs"]!=null || Convert.ToInt32(s["through"])!=0 || Convert.ToInt32(s["gestures"])!=0)
                return "status after stop "+Json.Encode(s);
            string last=flight.Latest.Brief(run.Name,1500,true);
            return last.Contains("Последний кадр") && last.Contains("target=? distanceM=? closingMps=? ") &&
                last.Contains("orderOnTarget=unread shieldPct=? shieldMaxPct=? shieldLeftSec=? ")?null:last;
        }
        static string Words(){
            Func<int,int?,int,string> say=(n,m,unread)=>WakeWords.Say(new WakeRule.Event{Rows=n,NearestM=m,Unread=unread},0);
            string all=String.Join("\n",say(1,900,0),say(3,9870,1),say(5,12000,0),say(11,null,11),say(21,1234000,0),say(12,40000,0),
                WakeWords.Say(new WakeRule.Event{Rows=3,NearestM=106000,InWarp=true,ExitS=4.4},1300),WakeWords.Say(new WakeRule.Event{Rows=3,NearestM=106000,InWarp=true,ExitS=1},900));
            string good="[EveOS] В Overview враг: 1 строка, ближайший 0,9 км.\n[EveOS] В Overview враг: 3 строки, ближайший из прочитанных 9,9 км.\n"+
                "[EveOS] В Overview враг: 5 строк, ближайший 12 км.\n[EveOS] В Overview враг: 11 строк, дистанция не прочитана.\n[EveOS] В Overview враг: 21 строка, ближайший 1 234 км.\n"+
                "[EveOS] В Overview враг: 12 строк, ближайший 40 км.\n[EveOS] В Overview враг: 3 строки, ближайший 106 км. Корабль ещё в варпе, до выхода около 3 с.\n"+
                "[EveOS] В Overview враг: 3 строки, ближайший 106 км. Корабль выходит из варпа.";
            return all==good?null:all;
        }

        // The other end of the socket: threads and turns as Codex 0.180.0 was seen
        // to answer. What goes wrong is told by Trouble.
        sealed class StandIn : IDisposable {
            readonly HttpListener listener=new HttpListener();
            internal readonly int Port;
            internal readonly string Token=Guid.NewGuid().ToString("N");
            internal readonly List<Map> Taken=new List<Map>();
            internal readonly List<string> Methods=new List<string>();
            internal string Turn="turn-1",Own="t";
            internal bool Active;
            // Other loaded threads: id and when it was last spoken to. Own is at 100.
            internal readonly Dictionary<string,long> Others=new Dictionary<string,long>();
            // Told the method before it is answered. "close": the line breaks, "late": it breaks after the message was taken.
            internal Func<string,string> Trouble=m=>null;
            internal StandIn(){
                var free=new TcpListener(IPAddress.Loopback,0);free.Start();Port=((IPEndPoint)free.LocalEndpoint).Port;free.Stop();
                listener.Prefixes.Add("http://127.0.0.1:"+Port+"/");
                listener.Start();
                new Thread(()=>{try{while(true){var c=listener.GetContext();ThreadPool.QueueUserWorkItem(x=>{try{Serve(c);}catch(Exception){}});}}catch(Exception){}}){IsBackground=true}.Start();
            }
            void Serve(HttpListenerContext c){
                if(c.Request.Headers["Authorization"]!="Bearer "+Token){c.Response.StatusCode=401;c.Response.Close();return;}
                using(var s=c.AcceptWebSocketAsync(null).Result.WebSocket){
                    var buffer=new byte[65536];
                    Action<object> send=o=>s.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(Json.Encode(o))),WebSocketMessageType.Text,true,CancellationToken.None).Wait();
                    while(true){
                        var part=s.ReceiveAsync(new ArraySegment<byte>(buffer),CancellationToken.None).Result;
                        if(part.MessageType==WebSocketMessageType.Close)return;
                        var m=Json.Parse(Encoding.UTF8.GetString(buffer,0,part.Count)).AsMap();
                        if(!m.ContainsKey("id"))continue;
                        // Chatter that belongs to the window.
                        send(new {method="thread/status/changed",@params=new {}});
                        string method=m.Str("method");
                        var p=m.Get("params") as Map;
                        lock(Methods)Methods.Add(method);
                        string trouble=Trouble(method);
                        if(trouble=="close"){s.Abort();return;}
                        object result=new {};
                        string error=null;
                        lock(Taken){
                            if(method=="thread/turns/list"){
                                var turns=new List<object>();
                                if(Turn!=null)turns.Add(new {id=Turn,status=Active?"inProgress":"completed",
                                    items=p.Str("itemsView")=="full"?Taken.Select(x=>(object)new {type="userMessage",clientId=x.Str("clientUserMessageId")}).ToArray():new object[0]});
                                result=new {data=turns.ToArray()};
                            }else if(method=="thread/loaded/list"){
                                result=new {data=new[]{Own}.Concat(Others.Keys).ToArray()};
                            }else if(method=="thread/read"){
                                string id=p.Str("threadId");
                                result=new {thread=new {id,threadSource=id.StartsWith("helper",StringComparison.Ordinal)?"subagent":"user",ephemeral=id.StartsWith("title",StringComparison.Ordinal),recencyAt=Others.ContainsKey(id)?Others[id]:100}};
                            }else if(method=="turn/steer"){
                                if(!Active)error="no active turn to steer";
                                else if(p.Str("expectedTurnId")!=Turn)error="expected active turn id `"+p.Str("expectedTurnId")+"` but found `"+Turn+"`";
                                else Taken.Add(p);
                            }else if(method=="turn/start"){
                                if(!Active){Turn="turn-"+Guid.NewGuid().ToString("N");Active=true;}
                                Taken.Add(p);
                                result=new {turn=new {id=Turn}};
                            }
                        }
                        if(trouble=="late"){s.Abort();return;}
                        if(error!=null)send(new {id=m["id"],error=new {code=-32600,message=error}});
                        else send(new {id=m["id"],result});
                    }
                }
            }
            public void Dispose(){listener.Abort();}
        }
        // Even when all modules in its rules are off, the ship can have a
        // weapon running. Carry that distinction through the actual Wake queue.
        static string CombatLetter(){
            var plan=Blueprint.Parse(Repo(@"docs\blueprints\astero.json"));
            var ship=ShipPassport.Parse(Repo(@"docs\blueprints\astero.ship.json"));
            var signals=new Dictionary<string,double?>{{Blueprint.PropulsionOn.Name,0},{Blueprint.WebOn.Name,0},
                {Blueprint.ScramblerOn.Name,0},{Blueprint.WeaponOn.Name,1}};
            var frame=new BlueprintFlight.Moment{Utc=DateTime.UtcNow,View=new BlueprintSight.View{
                Readings=new RuleTable.Readings{Values=signals}}};
            string text=DutyWords.Back("nobody_left","бой окончен",frame.View,plan,ship,null,false)+frame.Brief("test",100,true);
            if(!text.Contains("Все модули из правил чертежа выключены.") || !text.Contains("weapon:on"))return text;
            int looks=0;
            using(var s=new StandIn())
            using(var watch=new WakeWatch(new WakeLink(s.Port,s.Token),()=>{Interlocked.Increment(ref looks);return null;},
                ()=>true,Path.Combine(Temp,"combat-tabs.json"))){
                s.Own=Guid.NewGuid().ToString();
                watch.Bind(Meta(s.Own));
                watch.Say(text);
                if(!Until(()=>{lock(s.Taken)return s.Taken.Count>0;},8000))return "combat message not delivered";
                lock(s.Taken){
                    var message=s.Taken.Single();
                    var said=(string)message.Items("input",1)[0].AsMap()["text"];
                    return looks==0 && message.Str("threadId")==s.Own && said==WakeWords.Mark+text?null:"looks="+looks+" "+said;
                }
            }
        }
        static string Sending(){
            using(var s=new StandIn()){
                var link=new WakeLink(s.Port,s.Token){PatienceMs=4000};
                Func<string,WakeLink.Outcome> send=id=>link.Deliver("t","text "+id,id,CancellationToken.None);
                var o=send("1");
                if(!o.Delivered || o.How!="start" || o.Attempts!=1)return "idle "+Json.Encode(o.How)+o.Reason;
                o=send("2");
                if(!o.Delivered || o.How!="steer")return "active "+o.How+" "+o.Reason;
                // The turn ends between the question and the message.
                bool once=true;
                s.Trouble=m=>{if(m=="turn/steer" && once){once=false;s.Active=false;}return null;};
                o=send("3");
                if(!o.Delivered || o.How!="start" || o.Attempts!=2)return "ended "+o.How+" "+o.Attempts;
                // Another turn begins there.
                once=true;
                s.Trouble=m=>{if(m=="turn/steer" && once){once=false;s.Turn="other";}return null;};
                o=send("4");
                if(!o.Delivered || o.How!="steer")return "changed "+o.How;
                // The line breaks before the message was taken, then after it.
                once=true;
                s.Trouble=m=>{if(m=="turn/steer" && once){once=false;return "close";}return null;};
                o=send("5");
                if(!o.Delivered)return "before "+o.Reason;
                once=true;
                s.Trouble=m=>{if(m=="turn/steer" && once){once=false;return "late";}return null;};
                o=send("6");
                if(!o.Delivered)return "after "+o.Reason;
                var ids=s.Taken.Select(x=>x.Str("clientUserMessageId")).ToArray();
                if(!ids.SequenceEqual(new[]{"1","2","3","4","5","6"}))return "taken "+String.Join(",",ids);
                if(s.Methods.Any(m=>m!="initialize" && !m.StartsWith("turn/") && m!="thread/turns/list" && m!="thread/loaded/list" && m!="thread/read"))return "asked for more: "+String.Join(",",s.Methods.Distinct());
                // The window has gone on to another session, /new. Not so with an
                // older one, a helper or a title.
                s.Others["old"]=90;s.Others["helper"]=200;s.Others["title"]=200;
                o=send("6a");
                if(!o.Delivered)return "older sessions "+o.Reason;
                s.Taken.RemoveAt(6);
                s.Others["new"]=101;
                o=send("6b");
                if(o.Delivered || o.Reason!="another_session" || o.Attempts!=1)return "wakes a session behind the window "+o.Reason;
                s.Others.Clear();
                // Nothing helps: it gives up in time and says why.
                s.Trouble=m=>m=="initialize"?"close":null;
                var t=Stopwatch.StartNew();
                o=send("7");
                if(o.Delivered || String.IsNullOrEmpty(o.Reason) || t.ElapsedMilliseconds>8500)return "dead "+o.Reason+" "+t.ElapsedMilliseconds;
                s.Trouble=m=>null;
                var stranger=new WakeLink(s.Port,"wrong"){PatienceMs=300}.Deliver("t","x","8",CancellationToken.None);
                if(stranger.Delivered || s.Taken.Count!=6)return "a wrong token went through";
            }
            var none=new WakeLink(1,"x"){PatienceMs=300}.Deliver("t","x","9",CancellationToken.None);
            return none.Delivered || none.Reason!="server_unreachable"?"no server: "+none.Reason:null;
        }

        static string[] Log(){return Directory.GetFiles(WakeLog.Folder,"wake-*.jsonl").OrderBy(x=>x).SelectMany(File.ReadAllLines).ToArray();}
        static int Count(string step){return Log().Count(x=>Json.Parse(x).AsMap().Str("step")==step);}
        static bool Until(Func<bool> seen,int ms){
            for(var t=Stopwatch.StartNew();t.ElapsedMilliseconds<ms;Thread.Sleep(20))if(seen())return true;
            return seen();
        }
        static Map Meta(string id,string source="user",string inner=null){
            return new Map{{"threadId",id},{"x-codex-turn-metadata",new Map{{"thread_id",inner??id},{"thread_source",source}}}};
        }
        // Real pictures, the real loop and the line to the stand-in.
        static string Watching(string record){
            var files=ChaseSight.Recording(record).Where(Whole).ToArray();
            // Quiet space, then the end of the first warp of this recording.
            var quiet=files.First(f=>f.N==20);
            var play=files.Where(f=>f.N>=20 && f.N<=30).ToArray();
            // Other tests write to the same log.
            int sent=Count("accepted"),known=Count("bound");
            using(var s=new StandIn()){
                long? from=null;
                bool reflex=false;
                int looks=0,next=0;
                var t=Stopwatch.StartNew();
                Func<WakeWatch.Shot> eyes=()=>{
                    Interlocked.Increment(ref looks);
                    if(!from.HasValue)return Shot(quiet);
                    // Each picture once, not before its time.
                    var f=play[Math.Min(next++,play.Length-1)];
                    while(t.ElapsedMilliseconds-from.Value<f.At-play[0].At)Thread.Sleep(5);
                    return Shot(f);
                };
                string tabs=Path.Combine(Temp,"tabs.json");
                using(var w=new WakeWatch(new WakeLink(s.Port,s.Token),eyes,()=>reflex,tabs)){
                    // Not the pilot: no names, a helper of hers, a mismatch.
                    var other=Guid.NewGuid().ToString();
                    w.Bind(null);w.Bind(new Map{{"threadId",other}});w.Bind(Meta(other,"subagent"));w.Bind(Meta(other,"user","x"));
                    Thread.Sleep(300);
                    if(looks!=0)return "looks without a thread";
                    string own=Guid.NewGuid().ToString();
                    s.Own=own;
                    w.Bind(Meta(own));w.Bind(Meta(own));w.Bind(Meta(other,"subagent"));
                    if(!Until(()=>looks>=3,8000))return "does not look";
                    from=t.ElapsedMilliseconds;
                    if(!Until(()=>s.Taken.Count>0,12000))return "no message, log "+String.Join("\n",Log());
                    Thread.Sleep(2500);
                    if(s.Taken.Count!=1 || s.Taken[0].Str("threadId")!=own)return "messages "+s.Taken.Count;
                    var said=s.Taken[0].Items("input",9)[0].AsMap().Str("text");
                    Console.WriteLine("  "+said);
                    if(!said.Contains("до выхода около "))return "no time: "+String.Join("\n",Log());
                    if(!said.StartsWith("[EveOS] В Overview враг: ",StringComparison.Ordinal))return said;
                    if(!File.Exists(tabs))return "the tab was not learnt";
                    // The reflex has the ship: not one picture, and no news after it.
                    reflex=true;
                    Thread.Sleep(1200);
                    int before=looks;
                    from=null;
                    Thread.Sleep(1500);
                    if(looks!=before)return "looks beside the reflex";
                    from=t.ElapsedMilliseconds-60000;reflex=false;
                    if(!Until(()=>looks>=before+4,8000))return "does not look again";
                    if(s.Taken.Count!=1)return "news from the time of the reflex";
                }
                int end=looks;
                Thread.Sleep(1300);
                if(looks!=end)return "still looks";
                string log=String.Join("\n",Log());
                if(log.Contains(s.Token))return "the token is in the log";
                foreach(string step in new[]{"bound","detected","sending","accepted","thread_ignored","reflex_has_the_ship","awake"})
                    if(!log.Contains("\""+step+"\""))return "not in the log: "+step;
                return Count("accepted")==sent+1 && Count("bound")==known+1?null:"accepted "+Count("accepted")+" bound "+Count("bound");
            }
        }
        static bool Whole(ChaseSight.Entry f){
            using(var p=new Bitmap(f.Files+"-2.png"))using(var s=new Bitmap(f.Files+"-3.png"))
                return p.Width==WakeWatch.PanelArea.Width && s.Width==HugePanelReader.ShipArea.Width;
        }
        static Bitmap Open(string file){using(var b=new Bitmap(file))return new Bitmap(b);}
        internal static WakeWatch.Shot Shot(ChaseSight.Entry f){return new WakeWatch.Shot{Panel=Open(f.Files+"-2.png"),Ship=Open(f.Files+"-3.png")};}

        // What the whole recording would have made it say, after a tab was proven.
        static string Replay(string record,int expected){
            var rule=new WakeRule();
            var tabs=new WakeTabs(Path.Combine(Temp,Guid.NewGuid().ToString("N")+".json"));
            foreach(var f in ChaseSight.Recording(record).Where(Whole))using(var s=Shot(f)){
                var o=WakeWatch.Read(s,f.At,tabs);
                if(o.Enemies!=null && o.Enemies.Seen>0)tabs.Learn(o.Tab);
            }
            int frames=0,said=0;
            var clock=new Stopwatch();
            foreach(var f in ChaseSight.Recording(record).Where(Whole))using(var s=Shot(f)){
                clock.Start();
                var o=WakeWatch.Read(s,f.At,tabs);
                var e=rule.Observe(o);
                clock.Stop();
                frames++;
                if(e==null)continue;
                said++;
                Console.WriteLine("  frame "+f.N+": "+WakeWords.Say(e,0)+(e.ExitS.HasValue?" ("+e.ExitS.Value.ToString("0.00")+" s)":""));
            }
            Console.WriteLine("  "+frames+" frames, reading "+(clock.ElapsedMilliseconds/Math.Max(1,frames))+" ms each");
            return expected<0 || said==expected?null:said+" messages, expected "+expected;
        }

        // The only enemy player of the first flight, 28 December, from the pictures
        // the pilot saw in her chat. That is weak evidence: JPEG crops, one single
        // picture every few seconds, put back to their place on the screen. The
        // files are private. Here: seconds, file, place, and what a person reads.
        sealed class Crop {
            internal readonly int AtMs,X,Y;
            internal readonly string File;
            internal readonly string Colour;
            internal readonly int? Metres,Mps;
            // -1: a cut number, too fast for any drive.
            internal Crop(int s,string file,int x,int y,string colour=null,int? m=null,int? mps=null){AtMs=s*1000;File=file;X=x;Y=y;Colour=colour;Metres=m;Mps=mps;}
        }
        static readonly Crop[] contact={
            new Crop(0,"121138-669",1382,12),new Crop(4,"121142-673",1382,205,"red",653000,-1),new Crop(7,"121145-676",1382,12,"red",13000,6699),
            new Crop(9,"121147-678",1382,12,"red",12000,98),new Crop(12,"121151-681",1382,12,"red",14000,224),new Crop(13,"121151-684",1382,12,"red",14000,299),
            // The distance of the last one is cut as well and has lost its unit.
            new Crop(16,"121154-686",1170,0,"red",22000,-1),new Crop(18,"121156-688",1382,12,"red",null,-1),new Crop(23,"121201-691",1382,12)};
        static readonly Crop[] others={
            new Crop(0,"115835-329",1382,12,"blue",15000,359),new Crop(0,"120442-555",1382,12,"red",3354,75),
            new Crop(0,"120858-567",1382,12,"red",21000,0)};
        // A crop without the heading lies over the picture before it.
        static Bitmap Paste(string folder,params Crop[] crops){
            var panel=new Bitmap(WakeWatch.PanelArea.Width,WakeWatch.PanelArea.Height,PixelFormat.Format32bppRgb);
            using(var g=Graphics.FromImage(panel)){
                g.Clear(Color.FromArgb(10,11,12));
                foreach(var c in crops)using(var b=new Bitmap(Path.Combine(folder,c.File+".jpg")))
                    g.DrawImage(b,new Rectangle(c.X-WakeWatch.PanelArea.X,c.Y,b.Width,b.Height),0,0,b.Width,b.Height,GraphicsUnit.Pixel);
                Edges(g,141,0);
            }
            return panel;
        }
        // The line of the client around a window. Those cuts begin inside it. end: where
        // the window ends, 0 when it goes on below the panel.
        static void Edges(Graphics g,int top,int end){
            int high=(end==0?WakeWatch.PanelArea.Height:end)-top;
            using(var ground=new SolidBrush(Color.FromArgb(10,11,12)))using(var line=new SolidBrush(Color.FromArgb(20,20,20)))using(var soft=new SolidBrush(Color.FromArgb(15,15,15))){
                // Beside the rows the client paints nothing, a JPEG does.
                g.FillRectangle(ground,1,top+2,11,high-2);g.FillRectangle(ground,532,top+2,10,high-2);
                g.FillRectangle(line,0,top,1,high);g.FillRectangle(line,543,top,1,high);g.FillRectangle(soft,542,top,1,high);
                g.FillRectangle(soft,0,top,544,1);g.FillRectangle(line,0,top+1,544,1);
                if(end>0){g.FillRectangle(line,0,end-2,544,1);g.FillRectangle(soft,0,end-1,544,1);}
            }
        }
        // A second window under the first, at every height (#184). It is the same picture
        // without the heading Militia, so the same pilot stands in both.
        static string Two(string folder){
            int read=0,wrong=0;
            string first=null;
            using(var one=Paste(folder,contact[3]))using(var ship=new Bitmap(HugePanelReader.ShipArea.Width,HugePanelReader.ShipArea.Height)){
                HugeOverview.Header h;
                int row=HugePanelReader.PilotRows(one,out h)[0].Contact.Row;
                for(int gap=0;gap<2;gap++)for(int at=row+20;at<=WakeWatch.PanelArea.Height+4;at++)using(var p=new Bitmap(one)){
                    int start=at+gap*40;
                    using(var g=Graphics.FromImage(p)){
                        g.FillRectangle(Brushes.Black,0,at,544,610-Math.Min(610,at));
                        Edges(g,141,at);
                        g.DrawImage(one,new Rectangle(0,start,544,300),0,row-84,544,300,GraphicsUnit.Pixel);
                        using(var ground=new SolidBrush(Color.FromArgb(10,11,12)))g.FillRectangle(ground,226,start+84-28,70,18);
                        Edges(g,start,0);
                    }
                    var o=WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},0,new WakeTabs(Path.Combine(Temp,"no-tabs.json")));
                    read++;
                    if(o.Pilots!=null && o.Pilots.Length==1 && o.Pilots[0].Contact.Distance==12000 && o.Pilots[0].Contact.Velocity==98 && !o.More)continue;
                    wrong++;
                    first=first??"second window at "+start+": "+(o.Pilots==null?"unread, "+o.Lost:o.Pilots.Length+" rows")+(o.More?", longer":"");
                }
                // The headings of the first are hidden: the second is not taken for it.
                using(var p=new Bitmap(one)){
                    using(var g=Graphics.FromImage(p)){
                        g.FillRectangle(Brushes.Black,0,400,544,210);Edges(g,141,400);
                        g.DrawImage(one,new Rectangle(0,400,544,300),0,row-84,544,300,GraphicsUnit.Pixel);
                        using(var ground=new SolidBrush(Color.FromArgb(10,11,12))){
                            g.FillRectangle(ground,226,400+84-28,70,18);
                            // Above and below its headings the client paints nothing.
                            g.FillRectangle(ground,2,400+84-30,540,4);g.FillRectangle(ground,2,400+84-14,540,4);
                        }
                        Edges(g,400,0);
                        using(var ground=new SolidBrush(Color.FromArgb(10,11,12)))g.FillRectangle(ground,20,row-30,300,20);
                    }
                    var o=WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},0,new WakeTabs(Path.Combine(Temp,"no-tabs.json")));
                    if(o.Pilots!=null || o.Enemies!=null || o.Blank || !(o.Lost??"").StartsWith("distance",StringComparison.Ordinal))return "hidden headings, "+(o.Pilots==null?o.Lost:o.Pilots.Length+" rows");
                }
                // The same with the tab of NPCs, which is read when it stands alone.
                using(var npc=Paste(folder,new Crop(0,"120043-383",1382,12)))using(var p=new Bitmap(one)){
                    Rectangle? table;PilotRow[] none;string lost;
                    if(HugePanelReader.WakeRows(npc,out table,out none,out lost)==null)return "the tab of NPCs alone, "+lost;
                    int top=table.Value.Y-84;
                    using(var g=Graphics.FromImage(p)){
                        g.FillRectangle(Brushes.Black,0,400,544,210);Edges(g,141,400);
                        g.DrawImage(npc,new Rectangle(0,400,544,210),0,top,544,210,GraphicsUnit.Pixel);
                        Edges(g,400,0);
                    }
                    var o=WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},0,new WakeTabs(Path.Combine(Temp,"no-tabs.json")));
                    if(o.Pilots==null || o.Pilots.Length!=1)return "NPCs in the second window, "+o.Lost;
                    using(var g=Graphics.FromImage(p))g.FillRectangle(Brushes.DimGray,20,row-30,300,20);
                    if(HugePanelReader.WakeRows(p,out table,out none,out lost)!=null || none!=null)return "NPCs of the second window are read as those of the first";
                }
                // Something hides both margins beside a chosen row. It is no edge.
                foreach(int below in new[]{10,29})using(var p=new Bitmap(one)){
                    using(var g=Graphics.FromImage(p))using(var chosen=new SolidBrush(Color.FromArgb(25,41,47))){
                        g.FillRectangle(chosen,13,row+below,518,19);
                        g.FillRectangle(Brushes.DimGray,0,row+below,12,30);g.FillRectangle(Brushes.DimGray,532,row+below,12,30);
                    }
                    var o=WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},0,new WakeTabs(Path.Combine(Temp,"no-tabs.json")));
                    if(o.Pilots!=null || o.Lost!=HugePanelReader.NoEdge)return "hidden margins "+below+" below, "+(o.Pilots==null?o.Lost:o.Pilots.Length+" rows");
                }
                // Nothing stands under the window, only the sky. The client mixes its line with
                // it: 20 and 79 on a ground of 10 before a sky of 134, at another fraction of a
                // pixel 13, 63 and 156. Measured at the upper edge on 29 December.
                foreach(int sky in new[]{0,10,16,20,27,40,51,80,134,200,255})for(int part=0;part<(sky==134?6:4);part++)for(int end=row+15;end<=605;end+=59)using(var p=new Bitmap(one)){
                    using(var g=Graphics.FromImage(p)){
                        Edges(g,141,0);
                        for(int y=end;y<610;y++){
                            // The line is a pixel and a half wide and half as bright as white on black.
                            double low=y-part*.25,line=Math.Max(0,Math.Min(1,1.5-(low-end))-Math.Max(0,Math.Min(1,-(low-end)))),far=Math.Max(0,Math.Min(1,low-end-.5));
                            int v=(int)(10*(1-line-far)+(20+sky*.1)*line+(sky+(y*7+part)%5-2)*far);
                            // The two measured ones as they are.
                            if(part>3)v=y-end>2?v:(part==4?new[]{20,79,134}:new[]{13,63,156})[y-end];
                            using(var c=new SolidBrush(Color.FromArgb(Math.Max(0,Math.Min(255,v)),Math.Max(0,Math.Min(255,v)),Math.Max(0,Math.Min(255,v)))))g.FillRectangle(c,0,y,544,1);
                        }
                    }
                    var o=WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},0,new WakeTabs(Path.Combine(Temp,"no-tabs.json")));
                    if(o.Pilots==null || o.Pilots.Length!=1 || o.Pilots[0].Contact.Distance!=12000 || o.More)return "the window ends at "+end+" over a sky of "+sky+", part "+part+": "+(o.Pilots==null?"unread, "+o.Lost:o.Pilots.Length+" rows"+(o.More?", longer":""));
                }
                // The edge under the tooltip of a tab, under a menu, and a list with a bar.
                foreach(int wide in new[]{280,400,544})using(var p=new Bitmap(one)){
                    using(var g=Graphics.FromImage(p)){g.FillRectangle(Brushes.Black,0,400,544,210);Edges(g,141,400);g.FillRectangle(Brushes.DimGray,0,390,wide,14);}
                    var o=WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},0,new WakeTabs(Path.Combine(Temp,"no-tabs.json")));
                    if(wide==280 && o.Pilots!=null && o.Pilots.Length==1)continue;
                    if(wide==280 || o.Pilots!=null || o.Lost!=HugePanelReader.NoEdge || o.Blank)return "a covered edge, "+wide+" wide: "+o.Lost;
                }
                using(var p=new Bitmap(one)){
                    using(var g=Graphics.FromImage(p))using(var bar=new SolidBrush(Color.FromArgb(84,126,139)))g.FillRectangle(bar,526,row-9,2,60);
                    var o=WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},0,new WakeTabs(Path.Combine(Temp,"no-tabs.json")));
                    if(o.Pilots==null || !o.More)return "the bar";
                }
            }
            Console.WriteLine("  "+read+" places of the second window, "+wrong+" wrong");
            return first;
        }
        // Pictures of the client with two windows, 29 December. Read by a person.
        static string Recorded(string record){
            foreach(var x in new[]{new{N=4250,Rows=1,M=(int?)15000},new{N=4686,Rows=0,M=(int?)null}}){
                using(var p=Open(Path.Combine(record,x.N.ToString("0000")+"-2.png"))){
                    Rectangle? table;PilotRow[] rows;string lost;bool more;
                    var others=HugePanelReader.WakeRows(p,out table,out rows,out lost,out more);
                    if(others!=null || rows==null || rows.Length!=x.Rows || rows.Any(r=>!r.Enemy || r.Contact.Distance!=x.M) || more)return x.N+": "+(rows==null?"unread, "+lost:rows.Length+" rows")+(more?", longer":"");
                }
                string full=Path.Combine(record,x.N.ToString("0000")+"-full.jpg");
                if(File.Exists(full))using(var f=new Bitmap(full)){
                    // The recorder keeps the whole client as a JPEG. The ground of a window
                    // is one shade again, as the client paints it.
                    for(int y=0;y<f.Height;y++)for(int c=WakeWatch.PanelArea.X;c<f.Width;c++){int v=f.GetPixel(c,y).G;if(v>=7 && v<=15)f.SetPixel(c,y,Color.FromArgb(10,11,12));}
                    string why;
                    var at=HugePanelReader.TabsWindow(f,out why);
                    Console.WriteLine("  "+x.N+": her window "+(at.HasValue?at.Value.ToString():why));
                    if(!at.HasValue)return x.N+": her window, "+why;
                    // The same before a bright sky, which mixes with the line at the right. 13, 63
                    // and 156 were measured there.
                    if(at.Value.Right<1900){
                        int line=at.Value.Right-2;
                        for(int y=at.Value.Y;y<at.Value.Bottom;y++)for(int c=line-1;c<f.Width;c++){int v=c<line?13:c==line?63:156;f.SetPixel(c,y,Color.FromArgb(v,v,v));}
                        var sky=HugePanelReader.TabsWindow(f,out why);
                        if(!sky.HasValue || Math.Abs(sky.Value.Right-at.Value.Right)>2 || sky.Value.Y!=at.Value.Y)return x.N+": her window before the sky, "+(sky.HasValue?sky.Value.ToString():why);
                    }
                }
            }
            return null;
        }
        static Bitmap Panel(string folder,Crop c){return c.Y>150?Paste(folder,contact[0],c):Paste(folder,c);}
        static string Read(string folder){
            foreach(var c in contact.Concat(others))using(var p=Panel(folder,c)){
                Rectangle? table;
                PilotRow[] rows;
                if(HugePanelReader.WakeRows(p,out table,out rows)!=null || rows==null || !table.HasValue)return c.File+" not read";
                if(rows.Length!=(c.Colour!=null?1:0))return c.File+" rows "+rows.Length;
                if(c.Colour==null)continue;
                var r=rows[0];
                bool speed=c.Mps==-1?!r.Contact.Velocity.HasValue && r.SpeedAtLeast>=20000:r.Contact.Velocity==c.Mps;
                if(r.Colour==null || r.Colour.Name!=c.Colour || r.Contact.Distance!=c.Metres || !speed)return c.File+" "+(r.Colour==null?"no colour":r.Colour.Name)+" "+r.Contact.Distance+" m "+r.Contact.Velocity+" m/s, not below "+r.SpeedAtLeast;
            }
            // Other places: Militia before Type, everything after Name 12 px further.
            using(var p=Panel(folder,contact[3]))using(var q=new Bitmap(p)){
                using(var g=Graphics.FromImage(q)){
                    Action<int,int,int> move=(from,to,width)=>g.DrawImage(p,new Rectangle(to,190,width,60),from,190,width,60,GraphicsUnit.Pixel);
                    move(292,304,240);move(231,200,63);move(188,261,43);move(184,188,4);move(184,192,4);move(184,196,4);
                }
                Rectangle? table;PilotRow[] rows;
                HugePanelReader.WakeRows(q,out table,out rows);
                if(rows==null || rows.Length!=1 || !rows[0].Enemy || rows[0].Contact.Distance!=12000 || rows[0].Contact.Velocity!=98 || rows[0].Contact.Radial!=529)return "moved columns";
            }
            // Two neutral ones, and tabs of the same evening that are no tables of pilots.
            using(var p=Paste(folder,new Crop(0,"115651-264",1377,141))){
                Rectangle? table;PilotRow[] rows;
                HugePanelReader.WakeRows(p,out table,out rows);
                if(rows==null || rows.Length!=2 || rows.Any(r=>r.Colour==null || r.Colour.Name!="grey" || r.Enemy))return "neutral";
            }
            foreach(var c in new[]{new Crop(0,"120043-383",1382,12),new Crop(0,"121025-613",1382,12),new Crop(0,"121536-744",1380,12),new Crop(0,"115551-239",1376,140)})using(var p=Paste(folder,c)){
                HugeOverview.Header h;
                if(HugePanelReader.PilotRows(p,out h)!=null)return c.File+" taken for pilots";
            }
            return null;
        }
        // The client scales its picture by .8, so a window moved by one of its own
        // pixels is drawn at another fraction of ours. That blinded the watcher for
        // a whole flight. Here the pictures are moved by quarters of a pixel.
        static Bitmap Moved(Bitmap p,double dx,double dy){
            int w=p.Width,h=p.Height;
            var from=Bytes(p);
            var line=new double[from.Length];
            var to=new byte[from.Length];
            Func<double,double,double,double,double,double> cubic=(a,b,c,d,t)=>b+.5*t*(c-a+t*(2*a-5*b+4*c-d+t*(3*(b-c)+d-a)));
            Func<int,int,int> keep=(v,n)=>Math.Max(0,Math.Min(n-1,v));
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)for(int c=0;c<3;c++){
                Func<int,double> at=i=>from[4*(y*w+keep(x+i,w))+c];
                line[4*(y*w+x)+c]=cubic(at(-1),at(0),at(1),at(2),dx);
            }
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)for(int c=0;c<3;c++){
                Func<int,double> at=i=>line[4*(keep(y+i,h)*w+x)+c];
                to[4*(y*w+x)+c]=(byte)Math.Round(Math.Max(0,Math.Min(255,cubic(at(-1),at(0),at(1),at(2),dy))));
            }
            var moved=new Bitmap(w,h,PixelFormat.Format32bppRgb);
            var data=moved.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
            Marshal.Copy(to,0,data.Scan0,to.Length);
            moved.UnlockBits(data);
            return moved;
        }
        static byte[] Bytes(Bitmap p){
            var data=p.LockBits(new Rectangle(0,0,p.Width,p.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
            var bytes=new byte[data.Stride*p.Height];
            Marshal.Copy(data.Scan0,bytes,0,bytes.Length);
            p.UnlockBits(data);
            return bytes;
        }
        // Under an order the client writes the name of the ship and the range (#164).
        // Here the name is put together from the letters of the Type column, a quarter
        // larger, as the client prints it there. letters: columns of the panel.
        static Bitmap Order(Bitmap panel,int row,double part,params Rectangle[] letters){
            var full=new Bitmap(1920,1008,PixelFormat.Format32bppRgb);
            using(var hud=new Bitmap("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/motion/N120-hud.png"))
            using(var line=new Bitmap(hud.Width,24,PixelFormat.Format32bppRgb)){
                using(var g=Graphics.FromImage(line)){
                    g.Clear(Color.Black);
                    g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    float x=140+(float)part;
                    foreach(var l in letters){
                        // The row is painted, the letters there stand on black and are bright.
                        using(var word=new Bitmap(l.Width,14,PixelFormat.Format32bppRgb)){
                            int fill=panel.GetPixel(300,row-7).G,peak=Enumerable.Range(0,l.Width*14).Max(i=>panel.GetPixel(l.X+i%l.Width,row-7+i/l.Width).G)-fill;
                            for(int i=0;i<l.Width;i++)for(int j=0;j<14;j++){
                                int v=Math.Max(0,panel.GetPixel(l.X+i,row-7+j).G-fill)*200/peak;
                                word.SetPixel(i,j,Color.FromArgb(v,v,v));
                            }
                            g.DrawImage(word,x,3.25f,l.Width*1.25f,17.5f);
                        }
                        x+=l.Width*1.25f;
                    }
                    g.DrawImage(hud,new Rectangle((int)x+7,0,70,24),new Rectangle(258,64,70,24),GraphicsUnit.Pixel);
                }
                using(var g=Graphics.FromImage(full)){
                    g.DrawImage(panel,1376,0,panel.Width,panel.Height);
                    g.DrawImage(hud,620,602,hud.Width,hud.Height);
                    g.FillRectangle(Brushes.Black,680,666,460,24);
                    g.DrawImage(line,new Rectangle(680,666,460,24),new Rectangle(60,0,460,24),GraphicsUnit.Pixel);
                }
            }
            return full;
        }
        static string ShipNames(string folder){
            foreach(var c in contact.Concat(others).Where(x=>x.Colour!=null && x.File!="121154-686"))using(var p=Panel(folder,c)){
                HugeOverview.Header h;
                var r=HugePanelReader.PilotRows(p,out h).Single();
                int y=r.Contact.Row;
                if(r.Type==null || r.Label==null)return c.File+" no type";
                int fill=p.GetPixel(300,y-7).G,left=Enumerable.Range(188,20).First(x=>Enumerable.Range(y-6,12).Any(j=>p.GetPixel(x,j).G-fill>=40)),w=r.Type.Width;
                var all=new Rectangle(left-1,0,w+2,0);
                // Two rows further down there is place for more pilots.
                Func<bool,Color?,Bitmap> two=(other,paint)=>{
                    var q=new Bitmap(p);
                    using(var g=Graphics.FromImage(q)){
                        g.DrawImage(p,new Rectangle(0,y+10,p.Width,19),new Rectangle(0,y-9,p.Width,19),GraphicsUnit.Pixel);
                        // Another type: its letters in another order.
                        if(other)for(int k=0;k<3;k++)g.DrawImage(p,new Rectangle(left+k*(w/3),y+10,w/3,19),new Rectangle(left+(k+1)%3*(w/3),y-9,w/3,19),GraphicsUnit.Pixel);
                    }
                    if(paint.HasValue)for(int i=13;i<531;i++)for(int j=y+10;j<y+29;j++){
                        var v=q.GetPixel(i,j);
                        // As white letters on another ground.
                        Func<int,int> on=x=>x+(int)((255-x)*Math.Max(0,v.G-fill)/(255.0-fill));
                        q.SetPixel(i,j,Color.FromArgb(on(paint.Value.R),on(paint.Value.G),on(paint.Value.B)));
                    }
                    return q;
                };
                var tail=new Rectangle(left-1,0,8,0);
                Func<string,Bitmap,Rectangle[],string,string> look=(what,panel,letters,expect)=>{
                    foreach(double part in new[]{0,.25,.5,.75})using(var full=Order(p,y,part,letters)){
                        using(var g=Graphics.FromImage(full))g.DrawImage(panel,1376,0,panel.Width,panel.Height);
                        var m=HugePanelReader.ReadFull(full,true);
                        string got=m.Mode+" "+(m.Contacts==null?"unread":String.Join(" ",m.Contacts.Select(x=>(x.ShipName?"":"!")+(x.InCaption.HasValue?x.InCaption.Value?"his":"no":"unclear"))));
                        if(got!="E "+expect)return c.File+", "+what+" at "+part+": "+got+", expected "+expect;
                    }
                    return null;
                };
                using(var same=two(false,null))using(var ally=two(false,Color.FromArgb(31,69,132)))using(var another=two(true,null))using(var covered=new Bitmap(p)){
                    using(var g=Graphics.FromImage(covered))g.FillRectangle(Brushes.DimGray,left-2,y-9,w+8,19);
                    var third=new Rectangle(left+w/3,0,w/3,0);
                    string bad=look("his type",p,new[]{all},"his")
                        ??(r.Type.Cut?look("the column cuts it",p,new[]{all,tail},"his"):null)
                        ??look("a long name that begins like it",p,new[]{all,all},"unclear")
                        ??look("a name of his own",p,new[]{third,new Rectangle(left-1,0,w/3,0),third},"unclear")
                        ??look("a short one",p,new[]{tail},"unclear")
                        ??look("two of one type",same,new[]{all},"unclear unclear")
                        ??look("an ally of the same type",ally,new[]{all},"unclear unclear")
                        ??look("two types",another,new[]{all},"his no")
                        ??look("the type is hidden",covered,new[]{all},"unclear");
                    if(bad!=null)return bad;
                }
            }
            return null;
        }
        // The range is one line with the name, so it stands at any fraction too.
        static string Ranges(){
            int read=0,all=0;
            foreach(string name in new[]{"N120","N220","N320"})using(var hud=new Bitmap("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/motion/"+name+"-hud.png")){
                int? real=null;
                foreach(double part in new[]{0,.125,.25,.375,.5,.625,.75,.875})using(var moved=Moved(hud,part,0))using(var full=new Bitmap(1920,1008,PixelFormat.Format32bppRgb)){
                    using(var g=Graphics.FromImage(full)){
                        g.DrawImage(hud,620,602,hud.Width,hud.Height);
                        foreach(int y in new[]{66,86})g.DrawImage(moved,new Rectangle(620,602+y,hud.Width,18),new Rectangle(0,y,hud.Width,18),GraphicsUnit.Pixel);
                    }
                    var m=HugePanelReader.ReadFull(full,true);
                    if(part==0)real=m.RangeM;
                    all++;if(m.RangeM.HasValue)read++;
                    if(m.RangeM.HasValue && m.RangeM!=real)return name+" at "+part+": "+m.RangeM+", not "+real;
                }
                Console.WriteLine("  "+name+" "+real);
            }
            Console.WriteLine("  read "+read+" of "+all);
            return read>=all-2?null:"too few";
        }
        static string Fractions(string folder){
            var parts=new[]{0,.25,.5,.75};
            // The table of the later flight: open, empty, and never read there.
            string empty=Path.Combine(folder,"..","f2","145640-207.jpg");
            var pictures=contact.Concat(others).Where(c=>c.File!="121154-686").Select(c=>new{c.File,Crop=c,Picture=Panel(folder,c)}).ToList();
            if(File.Exists(empty))using(var full=new Bitmap(empty))pictures.Add(new{File="145640-207",Crop=new Crop(0,"",0,0),Picture=full.Clone(WakeWatch.PanelArea,PixelFormat.Format32bppRgb)});
            else Console.WriteLine("  SKIP the frame of the later flight");
            // Other tabs of the same evening. No word there may pass for Militia.
            var foreign=new[]{"120043-383","121025-613"}.Select(f=>Paste(folder,new Crop(0,f,1382,12))).ToArray();
            double right=1,wrong=0,name=1,stranger=0;
            int read=0,unread=0;
            double[][] known=null;
            Bitmap crowd=null;
            string list=Path.Combine(folder,"..","f2","144843-28.jpg");
            if(File.Exists(list))using(var full=new Bitmap(list)){
                crowd=full.Clone(WakeWatch.PanelArea,PixelFormat.Format32bppRgb);
                using(var g=Graphics.FromImage(crowd))Edges(g,141,0);
            }
            string tab=null;
            foreach(double dy in parts)foreach(double dx in parts){
                foreach(var x in pictures)using(var p=Moved(x.Picture,dx,dy)){
                    Rectangle? table;PilotRow[] rows;string lost;
                    HugePanelReader.WakeRows(p,out table,out rows,out lost);
                    string where=x.File+" moved by "+dx+", "+dy;
                    if(rows==null)return where+": unread, "+lost;
                    if(rows.Length!=(x.Crop.Colour!=null?1:0))return where+": rows "+rows.Length;
                    foreach(var w in HugePanelReader.Headings(p)){right=Math.Min(right,w.Key);wrong=Math.Max(wrong,w.Value);}
                    string open=HugePanelReader.OpenTab(p,table);
                    if(open!=null && !HugePanelReader.SameTab(tab=tab??open,open))return where+": another tab";
                    if(rows.Length==0)continue;
                    var r=rows[0];
                    if((r.Colour==null?null:r.Colour.Name)!=x.Crop.Colour)return where+": colour";
                    // A number may stay unread there. It must not be another one.
                    if(r.Contact.Distance.HasValue && r.Contact.Distance!=x.Crop.Metres || r.Contact.Velocity.HasValue && r.Contact.Velocity!=x.Crop.Mps)
                        return where+": "+r.Contact.Distance+" m "+r.Contact.Velocity+" m/s";
                    if(x.Crop.Metres.HasValue){if(r.Contact.Distance.HasValue)read++;else unread++;}
                }
                // Twenty names in one list, some of them much alike.
                if(crowd!=null)using(var p=Moved(crowd,dx,dy)){
                    HugeOverview.Header h;
                    var rows=HugePanelReader.PilotRows(p,out h);
                    if(rows==null || rows.Length!=20)return "the crowd moved by "+dx+", "+dy;
                    known=known??rows.Select(r=>r.Name).ToArray();
                    for(int i=0;i<20;i++)for(int j=0;j<20;j++){
                        double same=HugePanelReader.NameAlike(known[i],rows[j].Name);
                        if(i==j)name=Math.Min(name,same);else stranger=Math.Max(stranger,same);
                    }
                }
                foreach(var f in foreign)using(var p=Moved(f,dx,dy)){
                    HugeOverview.Header h;string lost;
                    if(HugePanelReader.PilotRows(p,out h,out lost)!=null)return "another tab moved by "+dx+", "+dy;
                }
            }
            foreach(var x in pictures)x.Picture.Dispose();
            foreach(var f in foreign)f.Dispose();
            if(crowd!=null)crowd.Dispose();
            Console.WriteLine("  "+pictures.Count+" pictures at 16 fractions: headings, the right word "+right.ToString("0.00")+" and more, a wrong one "+wrong.ToString("0.00")+" at most, limit "+HugePanelReader.WordSame.ToString("0.00"));
            Console.WriteLine("  names: the same "+name.ToString("0.00")+" and more, another "+stranger.ToString("0.00")+" at most; distances read "+read+", unread "+unread+", wrong 0");
            return right-wrong>=.1 && name>=.9 && stranger<.7 && read>=9*unread?null:"no margin";
        }
        // Five red pilots of the flight on which nothing was read. The reader was
        // tuned on the three pictures of the first one. The three of the four
        // others were only read once it was done.
        static string Silent(string folder){
            string later=Path.Combine(folder,"..","f2");
            if(!File.Exists(Path.Combine(later,"145640-207.jpg"))){Console.WriteLine("  SKIP, no pictures of the later flight");return null;}
            // Seconds, file, corner on the screen, metres and m/s row by row.
            var one=new[]{new{S=0,File="151254-579",X=1382,Y=161,M="19000",V=""},new{S=3,File="151257-583",X=1382,Y=161,M="14000",V="183"},new{S=6,File="151300-587",X=1382,Y=161,M="14000",V="32"}};
            var four=new[]{new{S=0,File="151443-637",X=1379,Y=157,M="13000 17000 17000 27000",V="0 0 1 230"},new{S=3,File="151446-638",X=1382,Y=161,M="13000 17000 17000 28000",V="0 0 1 230"},
                new{S=6,File="151449-643",X=1382,Y=161,M="15000 19000 20000 31000",V="202 890 5 230"}};
            foreach(var play in new[]{one,four})using(var full=new Bitmap(Path.Combine(later,"145640-207.jpg")))using(var empty=full.Clone(WakeWatch.PanelArea,PixelFormat.Format32bppRgb))
            using(var ship=new Bitmap(HugePanelReader.ShipArea.Width,HugePanelReader.ShipArea.Height)){
                var rule=new WakeRule();
                var tabs=new WakeTabs(Path.Combine(Temp,Guid.NewGuid().ToString("N")+".json"));
                var said=new List<string>();
                for(int at=-5000;at<9000;at+=1000)using(var p=new Bitmap(empty)){
                    var x=play.LastOrDefault(c=>c.S*1000<=at);
                    if(x!=null){
                        using(var g=Graphics.FromImage(p))using(var b=new Bitmap(Path.Combine(later,x.File+".jpg")))
                            g.DrawImage(b,new Rectangle(x.X-WakeWatch.PanelArea.X,x.Y,b.Width,b.Height),0,0,b.Width,b.Height,GraphicsUnit.Pixel);
                    }
                    var o=WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},at,tabs);
                    if(o.Pilots==null)return (x==null?"empty":x.File)+" unread, "+o.Lost;
                    string m=String.Join(" ",o.Pilots.Select(r=>r.Contact.Distance)),v=String.Join(" ",o.Pilots.Select(r=>r.Contact.Velocity));
                    if(m!=(x==null?"":x.M) || v!=(x==null?"":x.V) || o.Pilots.Any(r=>!r.Enemy))return (x==null?"empty":x.File)+": "+m+" m, "+v+" m/s";
                    var e=rule.Observe(o);
                    if(e!=null)said.Add((at/1000)+" s "+WakeWords.Say(e,0));
                }
                foreach(string s in said)Console.WriteLine("  "+s);
                if(said.Count!=1 || !said[0].Contains(play==one?"В Overview враг (красный): 1 строка, ближайший 19 км":"В Overview враг (красный): 4 строки, ближайший 13 км"))return "said "+said.Count;
            }
            return null;
        }
        // Tabs with and without pilots on a recording. On those with pilots the heading
        // Militia is covered in many ways: never a tab without pilots.
        static string Tabs(string record){
            int blank=0,pilots=0,covers=0;
            string last=null;
            var frames=Directory.GetFiles(record,"*-2.png").OrderBy(f=>f).ToArray();
            using(var ship=new Bitmap(HugePanelReader.ShipArea.Width,HugePanelReader.ShipArea.Height)){
                // Every picture as the first one after the start: nothing is remembered.
                Func<Bitmap,WakeRule.Look> read=p=>WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},0,new WakeTabs(Path.Combine(Temp,"no-tabs.json")));
                for(int i=0;i<frames.Length;i+=Math.Max(1,frames.Length/300))using(var p=Open(frames[i])){
                    if(p.Width!=WakeWatch.PanelArea.Width)continue;
                    var o=read(p);
                    if(o.Blank && (o.Pilots!=null || o.Enemies!=null || !o.Lost.StartsWith("militia",StringComparison.Ordinal)))return frames[i]+" blank and read";
                    if(o.Blank)blank++;
                    if(o.Pilots==null)continue;
                    pilots++;last=frames[i];
                    if(pilots%15!=1)continue;
                    HugeOverview.Header h;
                    HugePanelReader.PilotRows(p,out h);
                    // From above, from below, just the line, half of the word, up to the right end.
                    foreach(var r in new[]{new Rectangle(228,-70,80,60),new Rectangle(228,-28,90,90),new Rectangle(226,-32,70,24),new Rectangle(250,-50,60,42),new Rectangle(228,-60,316,200),new Rectangle(140,-19,180,80),new Rectangle(190,-90,200,72)})
                    foreach(var c in new[]{new[]{Color.FromArgb(6,5,7),Color.FromArgb(36,40,42)},new[]{Color.Black,Color.Black},new[]{Color.FromArgb(24,26,28),Color.FromArgb(24,26,28)}})using(var q=new Bitmap(p)){
                        using(var g=Graphics.FromImage(q))using(var fill=new SolidBrush(c[0]))using(var edge=new Pen(c[1])){
                            var at=new Rectangle(r.X,h.Row+r.Y,r.Width,r.Height);
                            g.FillRectangle(fill,at);g.DrawRectangle(edge,at);
                        }
                        covers++;
                        o=read(q);
                        if(o.Blank)return frames[i]+" covered by "+r+" "+c[0]+" is no tab without pilots";
                    }
                }
                // The same tab again, once it was read for a while.
                var tabs=new WakeTabs(Path.Combine(Temp,"no-tabs.json"));
                if(last!=null)using(var p=Open(last)){
                    foreach(int at in new[]{0,1000,2000})WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},at,tabs);
                    HugeOverview.Header h;
                    HugePanelReader.PilotRows(p,out h);
                    // The ground of the table itself, nothing to be seen of a cover.
                    using(var g=Graphics.FromImage(p))using(var fill=new SolidBrush(p.GetPixel(300,h.Row-28)))g.FillRectangle(fill,230,h.Row-27,50,14);
                    if(!read(p).Blank)return "the last picture proves nothing";
                    if(WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},3000,tabs).Blank)return "a tab that was read before is unread, not blank";
                }
            }
            Console.WriteLine("  no pilots on the tab "+blank+", pilots "+pilots+", covers over Militia "+covers);
            return blank+pilots>0?null:"no tables";
        }
        // Rows painted red on a tab other than Targets: enemy players nobody counts.
        // A ship that lands there must not be told that there is no enemy.
        static string Uncounted(string record){
            var frames=Directory.GetFiles(record,"*-2.png").OrderBy(f=>f).ToArray();
            int shown=0;
            using(var ship=new Bitmap(HugePanelReader.ShipArea.Width,HugePanelReader.ShipArea.Height))foreach(string f in frames)using(var p=Open(f)){
                if(p.Width!=WakeWatch.PanelArea.Width || !Enumerable.Range(0,20).Any(i=>{var c=p.GetPixel(300,217+(int)(i*19.2));return c.R>=60 && c.R>=4*Math.Max(c.G,c.B);}))continue;
                var tabs=new WakeTabs(Path.Combine(Temp,"no-tabs.json"));
                var o=WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},0,tabs);
                if(o.Pilots!=null || o.Enemies==null)continue;
                shown++;
                foreach(bool proven in new[]{true,false}){
                    var rule=new WakeRule();
                    var said=new List<string>();
                    for(int i=0;i<12;i++){
                        o.At=i*1000;o.TabShows=proven;
                        o.Speed=i<3?new WarpSpeed{Unit=WarpSpeed.Scale.Au}:new WarpSpeed{Unit=WarpSpeed.Scale.Metres,Mps=50};
                        var e=rule.Observe(o);
                        if(e!=null)said.Add(WakeWords.Say(e,0));
                    }
                    if(o.Enemies.Seen==0 && (said.Count!=1 || !said[0].Contains("Игроков по ней EveOS не распознаёт") || said[0].Contains("врагов нет")))return Path.GetFileName(f)+" said "+String.Join(" | ",said);
                }
            }
            Console.WriteLine("  pictures with an enemy player on another tab "+shown);
            return null;
        }
        // A table nobody can read leaves a line in the log, not one a second.
        static string Unread(){
            string log=WakeLog.Folder,own=Path.Combine(Temp,"unread");
            WakeLog.Folder=own;
            try{
                using(var s=new StandIn())using(var w=new WakeWatch(new WakeLink(s.Port,s.Token),()=>new WakeWatch.Shot{Panel=new Bitmap(WakeWatch.PanelArea.Width,WakeWatch.PanelArea.Height),Ship=new Bitmap(HugePanelReader.ShipArea.Width,HugePanelReader.ShipArea.Height)},()=>false,Path.Combine(own,"tabs.json"))){
                    w.Bind(Meta(Guid.NewGuid().ToString()));
                    Thread.Sleep(14000);
                }
                var lines=Directory.GetFiles(own,"wake-*.jsonl").SelectMany(File.ReadAllLines).Where(l=>l.Contains("table_unread")).ToArray();
                return lines.Length==1 && lines[0].Contains("distance 0.00")?null:"lines "+lines.Length+" "+String.Join(" ",lines);
            }finally{WakeLog.Folder=log;}
        }
        // Every picture stays on the screen until the next one, and the rule looks
        // at its own pace. What is between two pictures nobody knows.
        static string Flown(string folder){
            var rule=new WakeRule();
            var tabs=new WakeTabs(Path.Combine(Temp,Guid.NewGuid().ToString("N")+".json"));
            var said=new List<string>();
            using(var ship=new Bitmap(HugePanelReader.ShipArea.Width,HugePanelReader.ShipArea.Height)){
                long at=0;
                foreach(var c in contact)using(var p=Panel(folder,c)){
                    long end=c==contact.Last()?c.AtMs+10000:contact.First(x=>x.AtMs>c.AtMs).AtMs;
                    for(;at<end;at+=rule.Close || rule.Hunting?120:1000){
                        var e=rule.Observe(WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=ship},at,tabs));
                        if(e==null)continue;
                        said.Add(c.File.Substring(7)+" "+WakeWords.Say(e,0));
                        Console.WriteLine("  "+(at/1000.0).ToString("0.0")+" s, picture "+said.Last());
                    }
                }
            }
            return said.SequenceEqual(new[]{"673 "+WakeWords.Mark+Comes,"678 "+WakeWords.Mark+Lands})?null:"said otherwise";
        }
        // The real loop and the line to the stand-in. From the moment the picture
        // changes on the screen, not from the capture.
        static string Latency(string folder){
            var play=contact.Take(6).ToArray();
            var panels=play.Select(c=>Panel(folder,c)).ToArray();
            var delays=new List<long>[]{new List<long>(),new List<long>()};
            for(int round=0;round<3;round++)using(var s=new StandIn()){
                // The end of the warp must not fall on the same moment of the loop.
                var starts=new[]{0,2500+130*round,4000+170*round,5500+190*round,7000,7500};
                Stopwatch t=null;
                Func<WakeWatch.Shot> eyes=()=>{
                    int i=0;
                    if(t!=null)while(i+1<starts.Length && t.ElapsedMilliseconds>=starts[i+1])i++;
                    lock(panels)return new WakeWatch.Shot{Panel=new Bitmap(panels[i]),Ship=new Bitmap(HugePanelReader.ShipArea.Width,HugePanelReader.ShipArea.Height)};
                };
                string own=Guid.NewGuid().ToString();
                s.Own=own;
                using(var w=new WakeWatch(new WakeLink(s.Port,s.Token),eyes,()=>false,Path.Combine(Temp,"contact.json"))){
                    w.Bind(Meta(own));
                    Thread.Sleep(1500);
                    t=Stopwatch.StartNew();
                    for(int n=0;n<2;n++){
                        if(!Until(()=>s.Taken.Count>n,9000))return "message "+n+" missing";
                        delays[n].Add(t.ElapsedMilliseconds-starts[n==0?1:3]);
                        string text=s.Taken[n].Items("input",9)[0].AsMap().Str("text");
                        if(text!=WakeWords.Mark+(n==0?Comes:Lands))return text;
                    }
                    Thread.Sleep(2000);
                    if(s.Taken.Count!=2)return "messages "+s.Taken.Count;
                }
            }
            foreach(var p in panels)p.Dispose();
            Console.WriteLine("  from the change of the picture to the message taken: in warp "+String.Join(", ",delays[0])+" ms, out of warp "+String.Join(", ",delays[1])+" ms");
            return delays[1].Max()<1000?null:"late";
        }
        // The real loop, and the tab is changed to and fro: icons of NPCs from a recording,
        // four red pilots of another flight on their table (#172).
        static string Changed(string record,string folder){
            string later=Path.Combine(folder,"..","f2"),clear=Path.Combine(later,"145640-207.jpg"),rows=Path.Combine(later,"151449-643.jpg");
            if(!File.Exists(clear) || !File.Exists(rows)){Console.WriteLine("  SKIP, no pictures of the later flight");return null;}
            Bitmap npc=null,empty,four;
            string file=null;
            var tabs=new WakeTabs(Path.Combine(Temp,"no-tabs.json"));
            foreach(var f in ChaseSight.Recording(record).Where(Whole)){
                using(var s=Shot(f)){
                    var o=WakeWatch.Read(s,0,tabs);
                    if(o.Pilots!=null || o.Enemies==null || o.Enemies.Seen==0)continue;
                    npc=new Bitmap(s.Panel);file=Path.GetFileName(f.Files);
                }
                break;
            }
            if(npc==null)return "no icons of NPCs on this recording";
            using(var full=new Bitmap(clear))empty=full.Clone(WakeWatch.PanelArea,PixelFormat.Format32bppRgb);
            four=new Bitmap(empty);
            using(var g=Graphics.FromImage(four))using(var b=new Bitmap(rows))g.DrawImage(b,new Rectangle(1382-WakeWatch.PanelArea.X,161,b.Width,b.Height),0,0,b.Width,b.Height,GraphicsUnit.Pixel);
            var play=new[]{empty,npc,four,npc,four};
            var starts=new[]{0,2500,7000,11500,14500};
            using(var s=new StandIn()){
                Stopwatch t=null;
                Func<WakeWatch.Shot> eyes=()=>{
                    int i=0;
                    if(t!=null)while(i+1<starts.Length && t.ElapsedMilliseconds>=starts[i+1])i++;
                    lock(play)return new WakeWatch.Shot{Panel=new Bitmap(play[i]),Ship=new Bitmap(HugePanelReader.ShipArea.Width,HugePanelReader.ShipArea.Height)};
                };
                string own=Guid.NewGuid().ToString();
                s.Own=own;
                using(var w=new WakeWatch(new WakeLink(s.Port,s.Token),eyes,()=>false,Path.Combine(Temp,"changed.json"))){
                    w.Bind(Meta(own));
                    Thread.Sleep(1500);
                    t=Stopwatch.StartNew();
                    Thread.Sleep(19000);
                }
                var said=s.Taken.Select(x=>x.Items("input",9)[0].AsMap().Str("text")).ToArray();
                Console.WriteLine("  icons of picture "+file+": "+String.Join(" | ",said));
                foreach(var p in new[]{empty,npc,four})p.Dispose();
                return said.Length==2 && said[0].Contains("В Overview враг: ") && said[1].Contains("В Overview враг (красный): 4 строки")?null:"said "+said.Length;
            }
        }
        // What the reflex reads on the same pictures. The card is made up, there
        // was none: this proves the reading, not a fight.
        static string Reflex(string folder){
            string plan=Path.Combine(".local","blueprints","astero-show-1-group.json"),ship=Path.Combine(".local","ships","astero.json");
            if(!File.Exists(plan) || !File.Exists(ship)){Console.WriteLine("  SKIP the signals, no local blueprint");plan=null;}
            using(var cards=new Bitmap(580,140))using(var hud=new Bitmap(HugePanelReader.ShipArea.Width,HugePanelReader.ShipArea.Height)){
                foreach(var c in contact.Concat(others))using(var p=Panel(folder,c)){
                    var seen=ChaseSight.Read(cards,p,hud,0).Seen;
                    int enemies=c.Colour=="red"?1:0;
                    if(seen.Rows==null || seen.Rows.Length!=enemies)return c.File+" enemies "+(seen.Rows==null?"unread":seen.Rows.Length.ToString());
                    if(enemies==0)continue;
                    var row=seen.Rows[0];
                    if(row.Distance!=c.Metres || row.Velocity!=(c.Mps==-1?null:c.Mps))return c.File+" "+row.Distance+" "+row.Velocity;
                    if(plan==null || !c.Metres.HasValue)continue;
                    var passport=ShipPassport.Parse(File.ReadAllText(ship));
                    var sight=new BlueprintSight(Blueprint.Parse(File.ReadAllText(plan)),passport);
                    seen.Cards=new[]{new TargetCard{Slot=0,Active=true,Distance=c.Metres}};
                    var v=sight.Observe(new BlueprintSight.Look{Seen=seen});
                    if(v[Blueprint.Enemies]!=1 || v[Blueprint.Distance]!=c.Metres || v.DistanceFrom!="overview" || v[Blueprint.Velocity]!=(c.Mps==-1?null:c.Mps))
                        return c.File+" signals "+v[Blueprint.Enemies]+" "+v[Blueprint.Distance]+" "+v.DistanceFrom+" "+v[Blueprint.Velocity];
                }
                // A hidden heading: unread, never "no enemies". The same for a row
                // that nobody painted, as long as no red one is there.
                using(var p=Panel(folder,contact[3])){
                    using(var g=Graphics.FromImage(p))g.FillRectangle(Brushes.Black,290,196,60,16);
                    if(ChaseSight.Read(cards,p,hud,0).Seen.Rows!=null)return "a hidden heading is not unread";
                }
                using(var p=Panel(folder,contact[3])){
                    for(int y=215;y<234;y++)for(int x=0;x<p.Width;x++){
                        var q=p.GetPixel(x,y);
                        // Violet: nobody has told what it means.
                        p.SetPixel(x,y,Color.FromArgb(q.R,q.G,Math.Min(255,q.B+70)));
                    }
                    if(ChaseSight.Read(cards,p,hud,0).Seen.Rows!=null)return "an unknown side is not unread";
                    var tabs=new WakeTabs(Path.Combine(Temp,"none.json"));
                    var o=WakeWatch.Read(new WakeWatch.Shot{Panel=p,Ship=hud},0,tabs);
                    if(!o.Unsure || o.Enemies.Seen!=1)return "an unknown side is not told";
                }
            }
            return null;
        }

        // The largest difference of a cut from the whole picture, over every pixel of part.
        static int Worst(Bitmap cut,Rectangle part,byte[] whole,Point origin){
            var c=Bytes(cut);
            int worst=0;
            for(int y=part.Top;y<part.Bottom;y++)for(int x=part.Left;x<part.Right;x++)for(int k=0;k<3;k++)
                worst=Math.Max(worst,Math.Abs(c[(y*cut.Width+x)*4+k]-whole[((origin.Y+y)*1920+origin.X+x)*4+k]));
            return worst;
        }
        // Every cut of the watcher gives the pixels of the whole scaled picture.
        static string Areas(){
            var size=new Size(2400,1261);
            using(var native=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb)){
                var random=new Random(7);
                var data=native.LockBits(new Rectangle(Point.Empty,size),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                var bytes=new byte[data.Stride*size.Height];
                random.NextBytes(bytes);
                Marshal.Copy(bytes,0,data.Scan0,bytes.Length);
                native.UnlockBits(data);
                byte[] whole;
                using(var scaled=EveWindow.ScaleClient((Bitmap)native.Clone(),1920,1008))whole=Bytes(scaled);
                foreach(bool ship in new[]{false,true})using(var s=EveWindow.WakeAreas(native,ship)){
                    var hud=HugePanelReader.ShipArea;
                    if(s.Panel.Size!=WakeWatch.PanelArea.Size || s.Ship.Size!=hud.Size)return "size";
                    int panel=Worst(s.Panel,new Rectangle(Point.Empty,s.Panel.Size),whole,WakeWatch.PanelArea.Location),
                        seen=Worst(s.Ship,ship?new Rectangle(Point.Empty,hud.Size):new Rectangle(0,330,140,60),whole,hud.Location);
                    // One step of 255 is the rounding of GDI+ away from the edge.
                    if(panel!=0 || seen>1)return size+(ship?" on duty":"")+" panel "+panel+", ship "+seen;
                }
            }
            return null;
        }

        [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CommandLineToArgvW(string line,out int count);
        static string Arguments(){
            var odd=new[]{"","a","a b","mcp_servers.x.args=['--a','b c']","C:\\dir\\","C:\\my dir\\","say \"hi\"","\\\"","tail\\\\"};
            int n;
            var p=CommandLineToArgvW("x "+String.Join(" ",odd.Select(CodexHost.Quote)),out n);
            var back=Enumerable.Range(1,n-1).Select(i=>Marshal.PtrToStringUni(Marshal.ReadIntPtr(p,i*IntPtr.Size))).ToArray();
            if(!back.SequenceEqual(odd))return String.Join("|",back);
            string root=Temp;
            var fresh=CodexHost.Deal(new[]{"--model","m","-c","model_reasoning_effort='low'","--disable","memories","--cd",root,"--sandbox","read-only",
                "-c","mcp_servers.eveos_mouse.command='x'","-c","mcp_servers.eveos_mouse.tools.click.approval_mode='approve'"});
            string server=String.Join(" ",fresh.Server),window=String.Join(" ",fresh.Window);
            if(server!="-c model_reasoning_effort='low' --disable memories -c mcp_servers.eveos_mouse.command='x' -c mcp_servers.eveos_mouse.tools.click.approval_mode='approve'")return server;
            if(window!="--model m -c model_reasoning_effort='low' --disable memories --cd "+root+" --sandbox read-only")return window;
            string id=Guid.NewGuid().ToString();
            var resume=CodexHost.Deal(new[]{"resume","--cd",root,"--sandbox","read-only","-c","mcp_servers.a.command='x'",id});
            if(String.Join(" ",resume.Window)!="resume --cd "+root+" "+id || String.Join(" ",resume.Server)!="-c mcp_servers.a.command='x'" || resume.Thread!=id || resume.Sandbox!="read-only")
                return String.Join(" ",resume.Window)+" / "+String.Join(" ",resume.Server);
            return CodexHost.Deal(new[]{"--model","m"})!=null || CodexHost.Deal(new[]{"--cd",root,"-c"})!=null || CodexHost.Deal(new[]{"resume","--cd",root,id})!=null?"accepts what it does not know":null;
        }

        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            // The two halves of the bench of tests\wake_window.py.
            if(args.Length>1 && (args[0]==CodexHost.Flag || args[0]==CodexHost.CheckFlag)){
                WakeLog.Folder=Environment.GetEnvironmentVariable("WAKE_BENCH_LOG");
                var rest=args.Skip(1).ToArray();
                return args[0]==CodexHost.Flag?CodexHost.Run(rest):CodexHost.Check(rest);
            }
            if((args.Length==5 || args.Length==6 && args[5]=="--blueprint") && args[0]=="--bench")
                return Bench(args[1],int.Parse(args[2]),int.Parse(args[3]),args[4],args.Length==6);

            Temp=Path.Combine(Path.GetTempPath(),"wake-"+Guid.NewGuid().ToString("N"));
            WakeLog.Folder=Path.Combine(Temp,"Logs");
            Directory.CreateDirectory(WakeLog.Folder);
            Run("an enemy appears",Appears);
            Run("a pilot comes, lands and leaves",Pilots);
            Run("enemy, ally, neutral, not told",Sides);
            Run("colours of a row",Colours);
            Run("colours and attack profiles are data",Profiles);
            Run("hidden rows, another tab",Hidden);
            Run("what was told on another tab",Turned);
            Run("end of a warp",WarpOut);
            Run("what the tab can tell",WarpWords);
            Run("a tab without pilots",NoPilots);
            Run("no reading, own drive, unseen end",WarpMisses);
            Run("docked, after the reflex",Gone);
            Run("words",Words);
            Run("combat status and delayed message from one picture",CombatBrief);
            Run("the line to Codex",Sending);
            Run("combat return through Wake without another screenshot",CombatLetter);
            Run("two areas of a picture",Areas);
            Run("arguments of the launcher",Arguments);
            foreach(string one in args){
                if(one.StartsWith("contact:",StringComparison.Ordinal)){
                    string crops=one.Substring(8);
                    if(!HugePanelReader.Ready){Console.WriteLine("SKIP the contact, no local references");continue;}
                    Run("pilots on pictures of the flight",()=>Read(crops));
                    Run("two windows, one under the other",()=>Two(crops));
                    Run("a window at any fraction of a pixel",()=>Fractions(crops));
                    Run("whose ship the caption names",()=>ShipNames(crops));
                    Run("the range at any fraction of a pixel",Ranges);
                    Run("five red pilots of a silent flight",()=>Silent(crops));
                    Run("an unread table is in the log",Unread);
                    Run("the contact, picture by picture",()=>Flown(crops));
                    Run("the contact in the real loop",()=>Latency(crops));
                    Run("the same pictures for the reflex",()=>Reflex(crops));
                    continue;
                }
                if(one.StartsWith("windows:",StringComparison.Ordinal)){
                    if(!HugePanelReader.Ready){Console.WriteLine("SKIP the windows, no local references");continue;}
                    Run("two windows of the client",()=>Recorded(one.Substring(8)));
                    continue;
                }
                if(one.StartsWith("tabs:",StringComparison.Ordinal)){
                    string shown=one.Substring(5);
                    if(!HugePanelReader.Ready){Console.WriteLine("SKIP the tabs, no local references");continue;}
                    Run("tabs with and without pilots, "+Path.GetFileName(shown),()=>Tabs(shown));
                    Run("enemy players on another tab, "+Path.GetFileName(shown),()=>Uncounted(shown));
                    continue;
                }
                // folder=messages. The first one also feeds the real loop.
                int at=one.LastIndexOf('=');
                string folder=at<0?one:one.Substring(0,at);
                int expected=at<0?-1:int.Parse(one.Substring(at+1));
                if(!HugePanelReader.Ready){Console.WriteLine("SKIP recordings, no local references");break;}
                if(one==args.First(x=>!x.StartsWith("contact:",StringComparison.Ordinal) && !x.StartsWith("windows:",StringComparison.Ordinal) && !x.StartsWith("tabs:",StringComparison.Ordinal))){
                    Run("the watch on real pictures",()=>Watching(folder));
                    string crops=args.Where(x=>x.StartsWith("contact:",StringComparison.Ordinal)).Select(x=>x.Substring(8)).FirstOrDefault();
                    if(crops==null)Console.WriteLine("SKIP the change of tabs, it needs -Contact as well");
                    else Run("the tab is changed in the real loop",()=>Changed(folder,crops));
                }
                Run("replay "+Path.GetFileName(folder),()=>Replay(folder,expected));
            }
            try{Directory.Delete(Temp,true);}catch(IOException){}
            Console.WriteLine(failed==0?"ALL PASS":failed+" FAILED");
            return failed==0?0:1;
        }

        // The tools of the pilot on the virtual client, inside the real Codex. The
        // eyes get a recording, it plays once the file "go" exists. No desktop.
        static int Bench(string record,int from,int to,string go,bool fight){
            WakeLog.Folder=Path.GetDirectoryName(go);
            var play=ChaseSight.Recording(record).Where(f=>f.N>=from && f.N<=to).Where(Whole).ToArray();
            Stopwatch t=null;
            Server.WakeEyes=()=>{
                if(t==null && File.Exists(go))t=Stopwatch.StartNew();
                if(t!=null && !File.Exists(go))t=null;
                return Shot(t==null?play[0]:play.Last(f=>f.At-play[0].At<=t.ElapsedMilliseconds));
            };
            var client=new Demo{Width=1920,Height=1008,TestDpi=120};
            client.Hand(1200,300);
            var keys=new PilotRuntime(PilotProfile.Load(null),new[]{"Alt+C","Alt+P","Ctrl+D"},new[]{"Ctrl"},true);
            PilotRuntime.ConfigureDirect(keys);
            var server=new Server("mouse",new Session("mouse",client,true,keys.Keys,true)){FightOpen=fight,FightRoot=WakeLog.Folder};
            client.AfterEffect=(kind,code)=>File.AppendAllText(go+".effects",DateTime.UtcNow.ToString("o")+" "+kind+" "+code+"\n");
            server.Run();
            return 0;
        }
    }
}
