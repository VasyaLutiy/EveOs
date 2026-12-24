using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace EveOS {
    // Client coordinates are retained for CombatVision.Read only. This is not
    // a complete screenshot or an input authorization. Caller owns the result.
    internal static class CombatRegions {
        // ScaleRegion at a nonzero X changes GDI+ interpolation rounding. Keep X=0.
        internal static readonly Rectangle Panels=new Rectangle(0,0,1920,300);
        internal static readonly Rectangle Hud=new Rectangle(0,730,1360,278);

        internal static Bitmap Scale(Bitmap native){
            return ScaleAreas(native,Panels,Hud);
        }
        internal static Bitmap ScaleCombat(Bitmap native){
            return ScaleAreas(native,Panels,Hud,true);
        }
        internal static Bitmap ScaleAreas(Bitmap native,Rectangle panels,Rectangle hud,bool combat=false){
            if(native==null || native.Width!=2400 || native.Height!=1261)
                throw new ArgumentException("combat_native_layout");
            var result=new Bitmap(1920,1008,PixelFormat.Format32bppRgb);
            try{
                using(var g=Graphics.FromImage(result)){
                    g.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    if(combat)CopyCombatPanel(g,native);
                    else Copy(g,native,panels);
                    Copy(g,native,hud);
                }
                return result;
            }catch{result.Dispose();throw;}
        }
        static void Copy(Graphics g,Bitmap native,Rectangle area){
            using(var part=EveWindow.ScaleRegion(native,1920,1008,area,true))
                g.DrawImageUnscaled(part,area.Location);
        }
        // Keep the original GDI+ transform origin. Horizontal clipping changes
        // glyphs. Only skip rows between Selected Item/lock and the three NPCs.
        static void CopyCombatPanel(Graphics g,Bitmap native){
            var area=Panels;
            using(var part=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb)){
                using(var local=Graphics.FromImage(part))
                using(var edges=new ImageAttributes()){
                    edges.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                    local.ExcludeClip(new Rectangle(0,138,1920,76));
                    local.ExcludeClip(new Rectangle(0,280,1920,20));
                    local.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    local.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    local.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    local.DrawImage(native,new Rectangle(-area.X,-area.Y,1920,1008),0,0,2400,1261,GraphicsUnit.Pixel,edges);
                }
                if(!EveWindow.HasPixels(part))throw new InvalidOperationException("empty_or_failed_capture");
                g.DrawImageUnscaled(part,area.Location);
            }
        }
    }
}
