using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;

namespace EveOS {
    // The part of CombatVision that only looks at Overview pixels. It builds
    // without the MCP server and without any input class.
    sealed partial class CombatVision {
    internal static bool Highlight(Bitmap b,int y){
        int votes=0;
        for(int x=1408;x<1890;x+=7){
            var c=b.GetPixel(x,y);
            if(c.B-c.R>12 && c.G-c.R>8)votes++;
        }
        return votes>28;
    }
    static Bitmap Reference(string file){
        return CombatAssets.Image("templates",file);
    }
        static void ReadPatch(Bitmap b,int x,int row,byte[] pixels,int offset,int width){
            var data=b.LockBits(new Rectangle(x-2,row-8,width,16),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try{
                var line=new byte[width*4];
                for(int y=0;y<16;y++){
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),line,0,line.Length);
                    for(int i=1;i<line.Length;i+=4)pixels[offset++]=line[i];
                }
            }finally{b.UnlockBits(data);}
        }
        // Calibration reports offsets. The tactical reader only accepts
        // existing profiles and never moves a column or changes the client.
        internal static readonly Rectangle CalibrationArea=new Rectangle(1376,140,544,146);
        static int? HeadingX(Bitmap reference,byte[] strip,int refX,int width,int firstY,out int top,int field=-1){
            const int stride=544,height=11;
            var glyph=new double[height*width];
            double mean=0,norm=0;
            for(int n=0;n<glyph.Length;n++){
                glyph[n]=reference.GetPixel(refX+n%width,206+n/width).G;
                mean+=glyph[n];
            }
            mean/=glyph.Length;
            for(int n=0;n<glyph.Length;n++){glyph[n]-=mean;norm+=glyph[n]*glyph[n];}
            double peak=.76;
            int? found=null;top=-1;
            for(int x=0;x<=stride-width;x++){
                // Do not mistake the second word of "Radial Velocity" for
                // the separate Velocity column on the tall layout.
                if(field>=0 && Math.Abs(x+CalibrationArea.X-CompactHeaders[field])>1 &&
                    Math.Abs(x+CalibrationArea.X-TallHeaders[field])>1)continue;
                for(int y=0;y<=16-height;y++){
                    double sum=0,ss=0,dot=0;
                    for(int j=0,p=y*stride+x,n=0;j<height;j++,p+=stride){
                        for(int i=0;i<width;i++){
                            int z=strip[p+i];sum+=z;ss+=z*z;dot+=glyph[n++]*z;
                        }
                    }
                    double score=dot/Math.Sqrt(Math.Max(1,norm*(ss-sum*sum/glyph.Length)));
                    if(score>peak){peak=score;found=CalibrationArea.X+x;top=firstY+y;}
                }
                // Velocity is repeated inside a fully expanded Radial Velocity.
                if(found.HasValue && x+CalibrationArea.X>found.Value+3 && peak>.88)break;
            }
            return found;
        }
        static readonly int[] CompactHeaders={1414,1478,1567,1636,1705,1751,1807};
        static readonly int[] TallHeaders={1413,1477,1566,1656,1720,1766,1887};
        static int MeasureHeadings(Bitmap b,out int?[] xs,out int?[] ys,bool tactical=false){
            const int top=201;
            var strip=new byte[CalibrationArea.Width*16];
            ReadPatch(b,CalibrationArea.X+2,top+8,strip,0,CalibrationArea.Width);
            int[] refs={193,257,346,436,500,546,667},widths={40,28,22,22,38,28,19};
            xs=new int?[refs.Length];
            ys=new int?[refs.Length];
            using(var template=Reference("upholder-clear.png")){
                for(int i=0;i<refs.Length;i++){
                    int y;
                    xs[i]=HeadingX(template,strip,refs[i],widths[i],top,out y,tactical?i:-1);
                    if(xs[i].HasValue)ys[i]=y+5;
                }
            }
            return ys.Count(y=>y>=210)>ys.Count(y=>y<=208)?230:226;
        }
        internal static int TacticalLayout(Bitmap b){
            if(b.Width!=1920 || b.Height!=1008)return 0;
            int?[] xs,ys;
            int first=MeasureHeadings(b,out xs,out ys,true);
            var expected=first==226?CompactHeaders:TallHeaders;
            foreach(int i in new[]{0,3,4,5,6}){
                if(!xs[i].HasValue || Math.Abs(xs[i].Value-expected[i])>1 ||
                    Math.Abs(ys[i].Value-(first==226?206:211))>1)return 0;
            }
            return first;
        }
    }
}
