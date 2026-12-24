#if CAPTURE_ONLY
using System;
using System.Drawing;
using System.Threading;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static int FlightVerify()
        {
            using(var owner=new InputAuthority(5000))
            using(var board=new Bitmap(1280,1024))
            using(var font=new Font("Segoe UI",24,FontStyle.Bold,GraphicsUnit.Pixel)) {
                var demo=new Demo{TestBoard=board};
                var home=FlightStage.Home;
                string[] titles={"HANGAR    "+home,"SPACE HUD   /   Overview","Simbeloud - Star   /   Menu",
                    "SPACE HUD   /   Warp Drive Active","Arrived at Simbeloud - Star   /   Overview",
                    "Selected Item   /   "+home,"HANGAR    "+home};
                string[] buttons={"Undock","Simbeloud - Star","Warp to Within (0 m)",null,"Simbeloud VI - Moon 1 - Freedom Ext...","Dock",null};
                int scene=0;
                Rectangle target=Rectangle.Empty;
                Action draw=()=>{
                    using(var g=Graphics.FromImage(board)) {
                        g.Clear(Color.FromArgb(14,25,43));
                        g.DrawString("TRAINER    /    Simbeloud    /    317 (Astero)    /    Drones in space 0",font,Brushes.SkyBlue,70,80);
                        g.DrawString(titles[scene],font,Brushes.White,70,220);
                        if(buttons[scene]==null) return;
                        target=new Rectangle(100+scene*45,320+scene*75,840,95);
                        g.FillRectangle(Brushes.SteelBlue,target);
                        g.DrawString(buttons[scene],font,Brushes.White,target.X+30,target.Y+25);
                    }
                };
                draw();
                PanelLink link=null;
                var permit=new FlightPermit(owner,t=>owner.Grant("mock",1,"mock",t,demo),s=>{
                    Console.WriteLine(s);
                    if(scene==1 && s.StartsWith("sent ")) Require(link.Reports.Ask("Сколько дронов сейчас в космосе?"),"query");
                    if(scene==3 && s.StartsWith("frame ")) {
                        // This frame already contains the warp HUD. Arrival does not depend on a tool report.
                        scene++;draw();return;
                    }
                    if(s.StartsWith("sent ")) {
                        Require(scene<7 && buttons[scene]!=null,"mock_unexpected_click");
                        var point=demo.ReadCursor();
                        Require(target.Contains((int)point["x"],(int)point["y"]),"mock_wrong_target");
                    }
                    if((s.StartsWith("sent ") || s.StartsWith("reported hangar ")) && ++scene<7) draw();
                });
                Require(permit.Claim(),"permit");
                link=new PanelLink{Live=permit};
                using(var timer=new Timer(_=>permit.Pulse(),null,0,300)) {
                    try { Launch(link,"SIMULATED FLIGHT"); }
                    finally { permit.End(); }
                }
                Require(link.Done && scene==7 && !permit.Revoked,"unconfirmed_mock_flight");
                bool waiting;
                var reply=link.Reports.Read(out waiting);
                Require(!waiting && reply!=null && reply.Frame>=3,"no_pilot_reply");
                Console.WriteLine("Synthetic pilot answer / "+reply.Text);
                Console.WriteLine("PASS / Codex visual rehearsal, seven scenes, five verified virtual targets");
                return 0;
            }
        }
    }
}
#endif
