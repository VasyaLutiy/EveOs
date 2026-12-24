// Offline pair measurements only. No dependency on EveOS, desktop or game.
using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Globalization;

class ReplayPixels
{
    static byte[] Read(BinaryReader input, out int w, out int h)
    {
        int n = input.ReadInt32();
        if (n <= 0 || n > 32000000) throw new InvalidDataException();
        using (var stream = new MemoryStream(input.ReadBytes(n)))
        using (var bmp = new Bitmap(stream))
        {
            w = bmp.Width;
            h = bmp.Height;
            if ((long)w*h > 12000000) throw new InvalidDataException();
            var data = bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                var pixels = new byte[w*h*4];
                if (data.Stride != w*4) throw new InvalidDataException();
                Marshal.Copy(data.Scan0,pixels,0,pixels.Length);
                return pixels;
            }
            finally { bmp.UnlockBits(data); }
        }
    }

    static int Gray(byte[] a, int i)
    {
        return (a[i]+2*a[i+1]+a[i+2])/4;
    }

    static void Compare(byte[] a, byte[] b, int w, int h)
    {
        var watch = Stopwatch.StartNew();
        int count=0, peak=0, maxTile=0, edge=0;
        for (int y=0; y<h; y+=16)
        for (int x=0; x<w; x+=16)
        {
            int tile=0;
            for (int v=y; v<Math.Min(h,y+16); v++)
            for (int u=x; u<Math.Min(w,x+16); u++)
            {
                int i = 4*(v*w+u);
                int d = Math.Max(Math.Abs(a[i]-b[i]),Math.Max(Math.Abs(a[i+1]-b[i+1]),Math.Abs(a[i+2]-b[i+2])));
                peak = Math.Max(peak,d);
                if (d>16) {count++; tile++;}
                int diff = Gray(a,i)-Gray(b,i);
                if (u>0) edge = Math.Max(edge,Math.Abs(diff-Gray(a,i-4)+Gray(b,i-4)));
                if (v>0) edge = Math.Max(edge,Math.Abs(diff-Gray(a,i-w*4)+Gray(b,i-w*4)));
            }
            maxTile = Math.Max(maxTile,tile);
        }
        watch.Stop();
        Console.WriteLine("{0} {1} {2} {3} {4:F4}",count,peak,maxTile,edge,watch.Elapsed.TotalMilliseconds);
    }

    static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        using (var input = new BinaryReader(Console.OpenStandardInput()))
        {
            while (true)
            {
                int w,h,x,y;
                if (input.ReadByte()==0) break;
                byte[] a=Read(input,out w,out h), b=Read(input,out x,out y);
                if (x!=w || y!=h) throw new InvalidDataException();
                Compare(a,b,w,h);
            }
        }
    }
}
