using System;
using System.Drawing;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // One disposable view. Only Briefing goes in turn/start. Position is simulator truth.
    sealed class RoutePanel
    {
        internal const string Station="Simbeloud VI - Moon 1 - Freedom Extension Storage";
        internal const string Ship="Astero 317";
        internal readonly string Briefing,Position,Target;
        internal readonly string Mark=new Random(Guid.NewGuid().GetHashCode()).Next(10000,100000).ToString();
        internal bool Identified,Attempted;
        internal long BeforeAt,AfterAt;
        internal void Observe(bool clicked)
        {
            long at=(DateTime.UtcNow.Ticks-new DateTime(1970,1,1).Ticks)/TimeSpan.TicksPerSecond;
            if(clicked) AfterAt=at;
            else { BeforeAt=at;Identified=false; }
        }
        internal bool Home { get { return Target=="DOCK" && Position=="HOME"; } }
        internal bool Away { get { return Position=="AWAY"; } }
        internal bool ReadOnly { get { return Home || Away; } }
        internal string Result { get { return Target=="UNDOCK"?"OUTSIDE":"HOME"; } }

        internal RoutePanel(string briefing,string position,string target)
        {
            PilotProgram.Verify(target=="UNDOCK" && position=="HOME" ||
                target=="DOCK" && (position=="HOME" || position=="SUN" || position=="OUTSIDE" || position=="AWAY"),
                "bad_trainer_position");
            Briefing=briefing;Position=position;Target=target;
        }
        internal static object Tool()
        {
            return new {type="function",name="eveos_identify",
                description="Read the current panel before input. Copy the POSITION and CHECK fields from the image.",
                inputSchema=new {type="object",additionalProperties=false,required=new[]{"frame","position","check"},
                    properties=new {frame=new {type="integer"},position=new {type="string"},check=new {type="string"}}}};
        }
        internal void Identify(Map args,int frame)
        {
            args.Only("frame position check");
            PilotProgram.Verify(!Identified && frame>0 && Equals(args.Get("frame"),frame) &&
                Equals(args.Get("position"),Position) && Equals(args.Get("check"),Mark),"unverified_position");
            Identified=true;
        }
        internal void Draw(Graphics g,bool clicked)
        {
            using(var font=new Font("Consolas",21,FontStyle.Bold,GraphicsUnit.Pixel)) {
                g.DrawString(Ship+"    /    "+(Away?"OTHER SYSTEM":"SIMBELOUD"),font,Brushes.LightSteelBlue,48,14);
                g.DrawString("POSITION  "+(clicked?Result:Position)+(clicked?"":"      CHECK  "+Mark),
                    font,Brushes.Aquamarine,48,63);
                g.DrawString("ORIGIN   "+Station,font,Brushes.White,24,283);
            }
        }
    }
}
