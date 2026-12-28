#if DSCAN
using System.Drawing;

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
            if(c.Active==true && !c.Covered && !c.Distance.HasValue && o.Rows[0].Selected)c.Distance=o.Rows[0].Distance??selectedItemM;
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
}
#endif
