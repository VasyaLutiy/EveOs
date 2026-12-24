using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

partial class Smoke
{
    // Isolate client-space scaling. Use synthetic pixels, never a desktop or game window.
    const int ClientW=1920, ClientH=1008;
    static Bitmap Candidate(Bitmap source,Rectangle crop,bool clip,bool wrap)
    {
        var output=new Bitmap(ClientW,ClientH,PixelFormat.Format32bppRgb);
        using (var g=Graphics.FromImage(output))
        using (var attr=new ImageAttributes())
        {
            if (clip) g.SetClip(crop);
            if (wrap) attr.SetWrapMode(WrapMode.TileFlipXY);
            g.CompositingMode=CompositingMode.SourceCopy;
            g.InterpolationMode=InterpolationMode.Bilinear;
            g.PixelOffsetMode=PixelOffsetMode.Half;
            g.DrawImage(source,new Rectangle(0,0,ClientW,ClientH),0,0,source.Width,source.Height,GraphicsUnit.Pixel,wrap?attr:null);
        }
        return output;
    }
    static int[] ReadPixels(Bitmap bmp,Rectangle area)
    {
        int[] pixels=new int[area.Width*area.Height];
        var bits=bmp.LockBits(area,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try
        {
            for (int y=0;y<area.Height;y++)
                Marshal.Copy(IntPtr.Add(bits.Scan0,bits.Stride*y),pixels,y*area.Width,area.Width);
        }
        finally { bmp.UnlockBits(bits); }
        return pixels;
    }
    static void ScaleProbe()
    {
        using (var source=new Bitmap(2400,1261,PixelFormat.Format32bppRgb))
        {
            var bits=source.LockBits(new Rectangle(0,0,source.Width,source.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
            try
            {
                byte[] row=new byte[source.Width*4];
                var rng=new Random(123);
                for (int y=0;y<source.Height;y++)
                {
                    rng.NextBytes(row);
                    Marshal.Copy(row,0,IntPtr.Add(bits.Scan0,y*bits.Stride),row.Length);
                }
            }
            finally { source.UnlockBits(bits); }
            using (var baseline=EveOS.EveWindow.ScaleClient(source,ClientW,ClientH))
            foreach (var crop in new[]{new Rectangle(0,0,ClientW,ClientH),
                new Rectangle(519,323,775,420),new Rectangle(1620,828,300,180)})
            {
                var reference=ReadPixels(baseline,crop);
                Console.WriteLine("Area {0} pixels",reference.Length);
                foreach (string mode in new[]{"baseline","clip","clip-rows","clip-origin","no-wrap","clip-no-wrap"})
                {
                    if (crop.Width==ClientW && mode.StartsWith("clip")) continue;
                    var bounds=mode=="clip-rows"?new Rectangle(0,crop.Y,ClientW,crop.Height):
                        mode=="clip-origin"?new Rectangle(0,0,crop.Right,crop.Bottom):crop;
                    var times=new double[11];
                    int changed=0,peak=0;
                    long sum=0;
                    for (int i=-1;i<times.Length;i++)
                    {
                        var watch=Stopwatch.StartNew();
                        using (var output=mode=="baseline" ? EveOS.EveWindow.ScaleClient(source,ClientW,ClientH)
                            : Candidate(source,bounds,mode.StartsWith("clip"),!mode.Contains("no-wrap")))
                        {
                            if (mode!="baseline" && !EveOS.EveWindow.HasPixels(output))
                                throw new Exception("unexpected blank result");
                            watch.Stop();
                            if (i>=0) times[i]=watch.Elapsed.TotalMilliseconds;
                            if (i==-1)
                            {
                                var pixels=ReadPixels(output,crop);
                                for (int j=0;j<pixels.Length;j++)
                                {
                                    if (((pixels[j]^reference[j])&0xffffff)==0) continue;
                                    changed++;
                                    for (int shift=0;shift<24;shift+=8)
                                    {
                                        int delta=Math.Abs(((pixels[j]>>shift)&255)-((reference[j]>>shift)&255));
                                        peak=Math.Max(delta,peak);
                                        sum+=delta;
                                    }
                                }
                            }
                        }
                    }
                    Array.Sort(times);
                    Console.WriteLine("{0,-16} p50={1:F3} ms changedRGB={2} mean={3:F3} max={4}",
                        mode,times[times.Length/2],changed,sum/(3.0*reference.Length),peak);
                }
            }
        }
    }
}
