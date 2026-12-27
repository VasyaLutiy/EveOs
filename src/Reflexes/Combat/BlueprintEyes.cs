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
            var o=new BlueprintSight.Look{Seen=r.Seen,ShieldIssue="hud_unread",CapacitorIssue="hud_unread"};
            foreach(Blueprint.Module m in System.Enum.GetValues(typeof(Blueprint.Module))){
                int? slot=BlueprintSight.Slot(passport,m);
                if(slot.HasValue)o.On[m]=Working(r,ship,slot.Value);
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
        // The marks around an icon are the same for every module. ChaseSight
        // knows the first place by its icon as well, and both must agree.
        static bool? Working(ChaseSight.Reading r,Bitmap ship,int slot){
            var mark=HugeHud.Middle(ship,HugePanelReader.ShipArea,slot);
            bool? byMark=mark==HugeHud.Marker.Idle?false:mark==HugeHud.Marker.Cycle || mark==HugeHud.Marker.Countdown?true:(bool?)null;
            bool? byIcon=slot==1?r.Seen.MwdOn:null;
            return byMark.HasValue && byIcon.HasValue && byMark!=byIcon?null:byMark??byIcon;
        }
    }
}
#endif
