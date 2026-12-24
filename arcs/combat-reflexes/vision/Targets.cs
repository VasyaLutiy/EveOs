using System;
using System.Drawing;
using System.Linq;
partial class Overview {
    internal enum Column { Distance=1,Name=2,Type=3,Size=4,Velocity=5,RadialVelocity=6,TransversalVelocity=7,AngularVelocity=8 }
    // Left edges in the native 644px crop, indexed by operator column number.
    static readonly int[] left={0,44,124,235,294,371,429,487,546,610};
    static int Edge(Column col){return left[(int)col]*4/5;}
    internal static string Targets(Bitmap panel){
        if(!SameLayout(panel))return "layout_unknown";
        return ScanRows(panel,false,true);
    }
    static int[] header;
    static int[] Signature(Bitmap panel){
        var a=new int[480*13];
        for(int i=0;i<a.Length;i++)a[i]=panel.GetPixel(30+i%480,5+i/480).G;
        return a;
    }
    internal static bool SameLayout(Bitmap panel){
        if(header==null){
            using(var b=new Bitmap("observer/field-20261222-131836-727/ov-000.png"))
            using(var crop=b.Clone(new Rectangle(0,70,644,475),System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            using(var scaled=EveOS.EveWindow.ScaleRegion(crop,515,380,new Rectangle(0,0,515,380),false))
                header=Signature(scaled);
        }
        var current=Signature(panel);
        for(int col=1;col<=8;col++){
            int lo=Edge((Column)col),hi=Edge((Column)(col+1));
            double x=0,y=0,z=0;
            for(int j=0;j<13;j++)for(int k=lo+1;k<hi;k++){
                int i=j*480+k-30;
                int a=header[i]-header[i-1],b=current[i]-current[i-1];
                x+=a*a;y+=b*b;z+=a*b;
            }
            if(x*y==0 || z<0.70*Math.Sqrt(x*y))return false;
        }
        return true;
    }
    static int? Radial(int baseline){
        int end=Edge(Column.TransversalVelocity)-9;
        int[] slots={end-4,end-10,end-17,end-26};
        int count=1;
        for(int n=1;n<4;n++){
            int lines=0;
            for(int z=-5;z<=5;z++){
                int max=0;
                for(int x=slots[n];x<slots[n]+5;x++)max=Math.Max(max,Level(x,z));
                if(max>baseline+42)lines++;
            }
            if(lines<5)break;
            count++;
        }
        int mark=Peak(slots[count-1]-5,4)-baseline;
        return mark>=22 && mark<=48?null:Read(slots,count)*(mark>48?-1:1);
    }
}
