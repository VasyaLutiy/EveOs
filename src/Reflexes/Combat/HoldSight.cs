#if DSCAN
using System.Drawing;

namespace EveOS
{
    // What HoldDistance needs beyond ChaseSight, from the same crop of the ship
    // HUD: shield, lengths of the arcs, the module of the passport. No capture
    // and no input.
    static class HoldSight
    {
        internal static HoldDistance.Observation Read(ChaseSight.Reading r,Bitmap ship,ShipPassport passport){
            var area=HugePanelReader.ShipArea;
            var o=new HoldDistance.Observation{Seen=r.Seen,ShieldIssue="hud_unread",ModuleOn=Module(r,ship,passport)};
            var hud=HugeHud.TryRead(ship,area,LiveDpi);
            if(hud==null)return o;
            o.Capsule=hud.Vessel=="capsule";
            var g=hud.ShieldGauge;
            o.ShieldPct=g.Pct;o.ShieldDoubt=g.Precision??0;o.ShieldIssue=g.Pct.HasValue?null:g.Reason;
            var ring=hud.Ring;
            if(ring==null || o.Capsule)return o;
            if(ring.Whole)o.Ring=new[]{ring.Shield.Value,ring.Armor.Value,ring.Hull.Value};
            o.MaximumHp=new[]{g.Maximum,hud.ArmorGauge.Maximum,hud.HullGauge.Maximum};
            return o;
        }
        const int LiveDpi=120;
        // ChaseSight knows the first place of the row and "off" only by the MWD
        // icon. The marks around the icon tell "off" for any module.
        static bool? Module(ChaseSight.Reading r,Bitmap ship,ShipPassport passport){
            if(!passport.ModuleSlot.HasValue)return null;
            var mark=HugeHud.Mark(ship,HugePanelReader.ShipArea,"middle-"+passport.ModuleSlot.Value);
            bool? byMark=mark==HugeHud.Marker.Idle?false:mark==HugeHud.Marker.Cycle || mark==HugeHud.Marker.Countdown?true:(bool?)null;
            bool? byIcon=passport.ModuleSlot==1?r.Seen.MwdOn:null;
            return byMark.HasValue && byIcon.HasValue && byMark!=byIcon?null:byMark??byIcon;
        }
    }
}
#endif
