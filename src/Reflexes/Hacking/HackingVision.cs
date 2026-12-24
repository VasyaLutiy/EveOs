using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Read-only measurements on one returned region. Coordinates are client pixels.
    sealed class HackingVision
    {
        const int PanelWidth=716, PanelHeight=516;
        readonly Rectangle region;
        readonly int stride;
        readonly byte[] pixels;
        // 13 x 9 pooled contrast descriptors, see HACKING.md for reference sources.
        static readonly string[] names={"Data Cache","Self Repair","Kernel Rot","Polymorphic Shield","Secondary Vector"};
        static readonly string[] descriptors={
            "0000000000000000000000000000001795000000000AEFE500000000DFFF900000000CFFE7000000003CDA1000000000000000000000000000000",
            "000000007300000000004B040000000007EC6000000007E52000000007E30000000038E300000000BBF200000000041E000000000006400000000",
            "000333335000000030000300000003001030000000307243000000042405700000001422530000000306353000000003103400000000000340000",
            "000433333300000040000040000001667630000000055055000000006857400000004102003000000410002300000004204200000000025100000",
            "000025552000000044000440000024000004200007752000050000525100005000050010000500002400000420000044000440000000255520000"
        };
        static readonly double[][] weights=BuildWeights();
        static double[][] BuildWeights()
        {
            var all=new double[descriptors.Length][];
            for(int n=0;n<all.Length;n++) {
                var w=all[n]=new double[169];
                double energy=0;
                for(int i=0;i<117;i++) {
                    int k=i+26;
                    w[k]=Convert.ToInt32(descriptors[n][i].ToString(),16);
                    energy+=w[k]*w[k];
                }
                for(int i=0;i<w.Length;i++) w[i]/=Math.Sqrt(energy);
            }
            return all;
        }

        HackingVision(Bitmap frame,Rectangle rect)
        {
            region=rect;
            stride=rect.Width*4;
            pixels=new byte[stride*rect.Height];
            var data=frame.LockBits(rect,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
            try {
                for(int y=0;y<rect.Height;y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),pixels,y*stride,stride);
            } finally { frame.UnlockBits(data); }
        }
        int L(int x,int y)
        {
            int p=y*stride+x*4;
            return (pixels[p]+2*pixels[p+1]+pixels[p+2])>>2;
        }
        // Locate the upper-left document icon. Validate the independent virus HUD
        // at the bottom left before trusting the fixed-size lattice.
        Point? Locate(CancellationToken token)
        {
            Point? best=null;
            int bestScore=0;
            for(int y=10;y<=region.Height-PanelHeight+12;y++) {
                if(y%32==0) token.ThrowIfCancellationRequested();
                for(int x=18;x<=region.Width-PanelWidth+20;x++) {
                    if(L(x,y)<85 || L(x+11,y)<95 || L(x+11,y+11)<90 || L(x+1,y+11)<80 ||
                        L(x+6,y-2)>65 || L(x+15,y+6)>65) continue;
                    int score=0;
                    for(int j=0;j<13;j++)
                        for(int i=0;i<13;i++) score+=Math.Min(160,L(x+i,y+j));
                    if(score<19000) continue;
                    int hud=0;
                    for(int j=454;j<=456;j++)
                        for(int i=29;i<=59;i++) if(L(x+i,y+j)>100) hud++;
                    if(hud<28) continue;
                    int stems=0;
                    for(int j=461;j<=467;j++)
                        for(int i=38;i<=48;i++) if(L(x+i,y+j)>95) stems++;
                    if(stems<18) continue;
                    if(best.HasValue && (Math.Abs(best.Value.X+19-x)>5 || Math.Abs(best.Value.Y+11-y)>5))
                        return null;
                    if(score>bestScore) {
                        bestScore=score;
                        best=new Point(Math.Max(0,Math.Min(x-19,region.Width-PanelWidth)),
                            Math.Max(0,Math.Min(y-11,region.Height-PanelHeight)));
                    }
                }
            }
            return best;
        }

        // Dot products of normalized contrast maps. Search a few translations and
        // glyph sizes independently of the outer ring and slot outline.
        static readonly double[] scales={0.60,0.70,0.80,0.90,1.00};
        readonly double[] bins=new double[169];
        readonly double[] scores=new double[5];
        int Classify(int x,int y,bool cachePossible,out double score,out double margin)
        {
            Array.Clear(scores,0,scores.Length);
            foreach(double scale in scales)
            for(int dy=-2;dy<=2;dy++) for(int dx=-2;dx<=2;dx++) {
                Array.Clear(bins,0,bins.Length);
                int half=(int)(19*scale);
                for(int j=-half;j<=half;j++) for(int i=-half;i<=half;i++) {
                    int value=L(x+dx+i,y+dy+j)-55;
                    if(value<=0) continue;
                    int a=(int)Math.Round(i/(3*scale))+6,b=(int)Math.Round(j/(3*scale))+6;
                    bins[b*13+a]+=value;
                }
                double energy=0;
                for(int i=0;i<169;i++) energy+=bins[i]*bins[i];
                if(energy<10000) continue;
                double norm=Math.Sqrt(energy);
                for(int n=0;n<weights.Length;n++) {
                    double dot=0;
                    for(int i=26;i<143;i++) dot+=weights[n][i]*bins[i];
                    scores[n]=Math.Max(scores[n],dot/norm);
                }
            }
            int top=0;
            score=0; double second=0;
            for(int n=cachePossible?0:1;n<scores.Length;n++) {
                if(scores[n]>score) { second=score; score=scores[n]; top=n; }
                else second=Math.Max(second,scores[n]);
            }
            margin=score-second;
            return top;
        }

        object Inspect(int x,int y,bool slot)
        {
            int bright=0,orange=0,red=0,core=0,inside=0;
            for(int j=-10;j<=10;j++) for(int i=-10;i<=10;i++) {
                int p=(y+j)*stride+4*(x+i);
                int r=pixels[p+2],g=pixels[p+1],b=pixels[p];
                if(r>70 && g>61 && b>40) bright++;
                if(r-b>20 && g-b>6 && r>55) orange++;
                if(r-g>38 && g-b<7) red++;
                if(Math.Abs(i)<=3 && Math.Abs(j)<=3 && L(x+i,y+j)>125) core++;
                if(i*i+j*j<=12 && L(x+i,y+j)>50) inside++;
            }
            if(!slot && (bright<20 || (orange<15 && bright<56) || red>70 || inside==0)) return null;
            int cx=region.X+x,cy=region.Y+y;
            if(slot && bright<12) return new {x=cx,y=cy,kind="empty"};
            double score,margin;
            int index=Classify(x,y,!slot && core>=24 && orange>=15,out score,out margin);
            bool ok=!slot && orange<15 ? score>=0.82 && margin>=0.10 : score>=0.74 && margin>=0.055;
            return new {x=cx,y=cy,kind=ok?(index==0?"cache":"tool"):"uncertain",
                name=ok?names[index]:null,similarity=Math.Round(score,3),margin=Math.Round(margin,3)};
        }

        Rectangle Measure(Map result,CancellationToken token)
        {
            var origin=Locate(token);
            if(!origin.HasValue) return Rectangle.Empty;
            int left=origin.Value.X,top=origin.Value.Y;
            var nodes=new List<object>();
            for(int row=0;row<9;row++) {
                token.ThrowIfCancellationRequested();
                for(int col=0;col<10;col++) {
                    int x=left+(int)Math.Round(31.8+68.8*col+34.4*(row%2));
                    int y=top+(int)Math.Round(58.5+42.4*row);
                    var node=Inspect(x,y,false);
                    if(node!=null) nodes.Add(node);
                }
            }
            var slots=new List<object>();
            for(int i=0;i<3;i++) slots.Add(Inspect(left+316+44*i,top+487,true));
            result["status"]="observed";
            result["board"]=new {x=region.X+left,y=region.Y+top,width=PanelWidth,height=PanelHeight};
            result["nodes"]=nodes; result["slots"]=slots;
            return new Rectangle(region.X+left,region.Y+top,PanelWidth,PanelHeight);
        }

        internal static Map Analyze(Bitmap frame,Rectangle rect,int frameId,CancellationToken token)
        {
            Rectangle ignored;
            return Analyze(frame,rect,frameId,token,out ignored);
        }

        internal static Map Analyze(Bitmap frame,Rectangle rect,int frameId,CancellationToken token,out Rectangle board)
        {
            var timer=Stopwatch.StartNew();
            token.ThrowIfCancellationRequested();
            board=Rectangle.Empty;
            var result=new Map {{"frameId",frameId},{"status","board_not_found"},{"coordinates","client"}};
            if(rect.Width>=PanelWidth && rect.Height>=PanelHeight)
                board=new HackingVision(frame,rect).Measure(result,token);
            else result["status"]="region_too_small";
            result["analysisMs"]=Math.Round(timer.Elapsed.TotalMilliseconds,2);
            return result;
        }
    }
}
