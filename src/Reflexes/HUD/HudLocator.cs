using System;
using System.Drawing;

namespace EveOS {
    // Fixed radius of the Huge profile. Use the left and lower arcs as seeds:
    // the top of the shield arc changes colour when the shield drops below half.
    static class HudLocator {
        static int G(int pixel){return (pixel>>8)&255;}
        internal static Point Find(int[] p,int w,int h){
            double best=0; Point hit=Point.Empty;
            for(int y=Math.Max(80,h-170);y<h-85;y++)
            for(int x=85;x<w-85;x++){
                if(G(p[(x-73)+y*w])<140 || G(p[x+(y+73)*w])<140)continue;
                int ok=0;double score=0;
                for(int k=0;k<128;k++){
                    double t=(k+.5)*Math.PI/64;
                    if(t<.83 || t>Math.PI*2-.83)continue;
                    int dx=(int)Math.Round(Math.Cos(t)*73),dy=(int)Math.Round(Math.Sin(t)*73);
                    int pixel=p[x+dx+(y+dy)*w];
                    int a=G(pixel);
                    int bg=(G(p[x+dx*66/73+(y+dy*66/73)*w])+G(p[x+dx*80/73+(y+dy*80/73)*w]))/2;
                    int r=(pixel>>16)&255;
                    bool shieldRed=dy<-Math.Abs(dx) && r>=90 && r-a>42 && r-(pixel&255)>38;
                    if(shieldRed || (a>170 && a-bg>90))ok++;
                    score+=(dy>=-Math.Abs(dx)?1.0:.25)*(a-bg);
                }
                if(ok>75 && score>best){best=score;hit=new Point(x,y);}
            }
            return hit;
        }
    }
}
