#if !CAPTURE_ONLY || !DSCAN
#error Build only with the isolated D-Scan simulator.
#endif
using System.Drawing;
namespace EveOS
{
    static class DScanFixture
    {
        internal static bool LoseFocusAfterTwo;
        internal static void BeforeTick(Device device,int completed)
        {
            if(!LoseFocusAfterTwo || completed!=2) return;
            device.GuardDetail="focus_lost";
            throw new System.InvalidOperationException("focus_or_geometry_changed");
        }
        internal static void Draw(Graphics g,int keys)
        {
            using(var f=new Font("Segoe UI",14,GraphicsUnit.Pixel))
            {
                g.FillRectangle(Brushes.Black,20,780,480,240);
                g.DrawString("Directional Scanner",f,Brushes.White,32,785);
                g.DrawString("Scan Results",f,Brushes.White,32,809);
                g.DrawString("Angle 360°",f,Brushes.White,290,981);
                if(keys==0) g.DrawString("No Scan Results",f,Brushes.White,180,870);
                if(keys>=1) g.DrawString("Sabre",f,Brushes.White,46,844);
                if(keys>=2) g.DrawString("Combat Scanner Probe",f,Brushes.White,46,867);
            }
        }
    }
}
