using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
partial class Overview {
    // Client coordinates relative to (1400,200). Ignore header and the last cropped line.
    static readonly byte[] panelBytes=new byte[515*380*4];
    static int Ink(Bitmap b,int left,int right,int y){
        int bg=panelBytes[(515*y+left-4)*4+1],n=0;
        for(int x=left;x<=right;x++)if(panelBytes[(515*y+x)*4+1]>bg+56)n++;
        return n;
    }
    internal static string ScanRows(Bitmap b,bool trace=false,bool targets=false){
        if(b.Width!=515 || b.Height!=380)throw new ArgumentException("layout");
        LoadBank();
        var bits=b.LockBits(new Rectangle(0,0,515,380),System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try{
            for(int i=0;i<380;i++)System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(bits.Scan0,i*bits.Stride),panelBytes,i*2060,2060);
        }finally{b.UnlockBits(bits);}
        buffer=panelBytes;
        try{return ParseRows(b,trace,targets);}finally{buffer=null;}
    }
    static string ParseRows(Bitmap b,bool trace,bool targets){
        var rows=new List<string>();
        int start=-1;
        for(int y=21;y<b.Height;y++){
            if(Ink(b,45,92,y)>=4){if(start<0)start=y;continue;}
            if(start<0)continue;
            int h=y-start,mid=(start+y-1)/2;
            start=-1;
            if(h<6 || h>14 || mid+9>=b.Height)continue;
            int lines=0;
            for(int z=mid-5;z<=mid+5;z++)if(Ink(b,targets?Edge(Column.RadialVelocity)+4:391,targets?Edge(Column.TransversalVelocity)-8:420,z)>=2)lines++;
            if(trace)Console.WriteLine("row "+mid+" height "+h+" radial "+lines);
            if(lines<6)continue;
            source=b;dx=0;dy=mid;
            int baseline=Level(96,0);
            if(Peak(83,7)<baseline+48)continue;
            int? d=Peak(77,4)>baseline+48?Read(km,2)*1000:Read(meters,4);
            if(targets){
                if(Peak(52,6)>baseline+45 && Peak(77,4)>baseline+48)d=null;
                rows.Add((200+mid)+":"+d+"/"+Radial(Level(385,0)));
                continue;
            }
            int count=Peak(393,3)>baseline+45?4:Peak(402,2)>baseline+45?3:Enumerable.Range(-5,11).Count(z=>Ink(b,409,413,mid+z)>=1)>=5?2:1;
            int mark=Peak(new[]{0,410,404,397,388}[count],3)-baseline;
            int? v=mark>=22 && mark<=48?null:Read(speed,count)*(mark>48?-1:1);
            rows.Add((200+mid)+":"+d+"/"+v);
        }
        return string.Join(" ",rows);
    }
}
