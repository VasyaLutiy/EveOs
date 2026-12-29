#if DSCAN
using System.Drawing;
using System.Linq;

namespace EveOS
{
    // The ship HUD for BlueprintSight, from the same crop as ChaseSight. Pixels
    // in, numbers out. No capture and no input.
    static class BlueprintEyes
    {
        const int LiveDpi=120;
        internal static BlueprintSight.Look Read(ChaseSight.Reading r,Bitmap ship,ShipPassport passport){
            var area=HugePanelReader.ShipArea;
            Borrow(r.Seen,r.Panel.Evidence==null?null:r.Panel.Evidence.SelectedM);
            // A row that only might be an enemy is one too many as well.
            if(r.Seen.Cards!=null && (r.Panel.Contacts==null || r.Panel.Contacts.Length!=1))foreach(var c in r.Seen.Cards)c.Sole=false;
            var o=new BlueprintSight.Look{Seen=r.Seen,ShieldIssue="hud_unread",CapacitorIssue="hud_unread"};
            foreach(Blueprint.Module m in System.Enum.GetValues(typeof(Blueprint.Module))){
                string slot=BlueprintSight.Slot(passport,m);
                if(slot!=null)o.On[m]=Working(r,ship,slot);
            }
            var hud=HugeHud.TryRead(ship,area,LiveDpi);
            if(hud==null)return o;
            o.Capsule=hud.Vessel=="capsule";
            var g=hud.ShieldGauge;
            o.ShieldPct=g.Pct;o.ShieldDoubt=g.Precision??0;o.ShieldIssue=g.Pct.HasValue?null:g.Reason;
            o.CapacitorPct=hud.Charge.Pct;o.CapacitorIssue=hud.Charge.Pct.HasValue?null:hud.Charge.Reason;
            var ring=hud.Ring;
            if(ring==null || o.Capsule)return o;
            if(ring.Whole)o.Ring=new[]{ring.Shield.Value,ring.Armor.Value,ring.Hull.Value};
            o.MaximumHp=new[]{g.Maximum,hud.ArmorGauge.Maximum,hud.HullGauge.Maximum};
            return o;
        }
        // The distance of the target stands in three places: on its card, in
        // Overview and in Selected Item. One card, active, and one enemy,
        // selected, are the same ship, so one place that is not read does not
        // stop anything. With more of either nothing is borrowed.
        internal static void Borrow(ChaseRule.Observation o,int? selectedItemM){
            if(o.Cards==null || o.Rows==null || o.Cards.Length!=1 || o.Rows.Length!=1)return;
            var c=o.Cards[0];
            if(c.Active==true && !c.Covered && !c.Distance.HasValue && o.Rows[0].Selected){
                c.Distance=o.Rows[0].Distance??selectedItemM;c.Lent=c.Sole=c.Distance.HasValue;
            }
        }
        // The marks around an icon are the same for every module. ChaseSight
        // knows the first place by its icon as well, and both must agree.
        static bool? Working(ChaseSight.Reading r,Bitmap ship,string slot){
            var mark=HugeHud.Mark(ship,HugePanelReader.ShipArea,slot);
            bool? byMark=mark==HugeHud.Marker.Idle?false:mark==HugeHud.Marker.Cycle || mark==HugeHud.Marker.Countdown?true:(bool?)null;
            bool? byIcon=slot=="middle-1"?r.Seen.MwdOn:null;
            return byMark.HasValue && byIcon.HasValue && byMark!=byIcon?null:byMark??byIcon;
        }
    }
    // Is this still the ship the hands began with (#155). The arcs of a capsule
    // are not always the known ones: effects in space change them, and then HugeHud
    // alone sees a healthy vessel. But a capsule has no modules, and the client takes
    // them away with the ship. So the hands need the picture of a module on the very
    // frame they act on, and the loss is told by what came instead of the ship.
    sealed class OwnShip {
        const int LiveDpi=120,PodSpokes=4;
        // Two readings of the arcs of one vessel differ by less, see HugeRing.
        const double Same=.6;
        readonly string[] slots;
        readonly ModuleIcon[] icons;
        bool modules;
        double[] arcs;
        int spokes;
        // On the last picture: the ship is seen, another vessel is seen instead.
        internal bool Here {get;private set;}
        internal bool Gone {get;private set;}
        internal OwnShip(ShipPassport passport,ModuleIcon[] known){
            icons=known;
            slots=System.Enum.GetValues(typeof(Blueprint.Module)).Cast<Blueprint.Module>().Select(m=>BlueprintSight.Slot(passport,m)).Where(s=>s!=null).ToArray();
        }
        internal OwnShip Copy(){return (OwnShip)MemberwiseClone();}
        internal bool Look(Bitmap ship){
            var hud=HugeHud.TryRead(ship,HugePanelReader.ShipArea,LiveDpi);
            bool module=hud!=null && hud.Identified.Count>0 || slots.Any(s=>HugeHud.ModuleIn(ship,HugePanelReader.ShipArea,s,icons)!=null);
            var ring=hud==null || hud.Ring==null || !hud.Ring.Whole?null:new[]{hud.Ring.Shield.Value,hud.Ring.Armor.Value,hud.Ring.Hull.Value};
            modules|=module;
            // A ship whose modules have no picture in the profile: only its wheel tells.
            Here=module || !modules && hud!=null && hud.Vessel=="ship";
            Gone=!module && hud!=null && (hud.Vessel=="capsule" ||
                hud.Vessel==null && hud.Charge.Spokes==PodSpokes && ring!=null && (arcs!=null?ring.Zip(arcs,(a,b)=>System.Math.Abs(a-b)).Max()>Same:spokes>0 && spokes!=PodSpokes));
            if(Here){arcs=ring??arcs;if(hud!=null && hud.Charge.Spokes>0)spokes=hud.Charge.Spokes;}
            return Here;
        }
    }
}
#endif
