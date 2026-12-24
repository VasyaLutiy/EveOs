// Standalone offline experiment. No game, input, network or pilot dependencies.
using System;
using System.IO;
using System.Globalization;
using System.Threading;

static partial class Motion05 {
    const int Tick=20, End=12000/Tick;
    static double Tau,Cap;
    static int MeanLag;
    static int[] lags=new int[4], first=new int[4], both=new int[4];
    static StreamWriter traces;
    struct Vec {
        public double x,y;
        public Vec(double x,double y){this.x=x;this.y=y;}
        public double Len {get{return Math.Sqrt(x*x+y*y);}}
        public Vec Rot(double a){
            double c=Math.Cos(a),s=Math.Sin(a);
            return new Vec(x*c-y*s,x*s+y*c);
        }
        public static Vec operator +(Vec a,Vec b){return new Vec(a.x+b.x,a.y+b.y);}
        public static Vec operator -(Vec a,Vec b){return new Vec(a.x-b.x,a.y-b.y);}
        public static Vec operator *(Vec a,double b){return new Vec(a.x*b,a.y*b);}
    }
    struct Body {
        public Vec p,v;
        public void Move(Body npc,double dt){
            Vec rel=p-npc.p;
            double d=Math.Max(.001,rel.Len);
            Vec target=npc.v+rel*(Math.Max(-Cap,Math.Min(Cap,(30000-d)/Tau))/d);
            double speed=target.Len;
            if(speed>Cap)target=target*(Cap/speed);
            double f=1-Math.Exp(-dt/Tau);
            p+=target*dt+(v-target)*(Tau*f);
            v+=(target-v)*f;
        }
    }
    static Body[][] World(int b,int c,int sb,int sc,int transverse,int closing){
        var track=new Body[End+1][];
        int[] ranges={21000,30000,32000},angles={0,b,c},radial={-1524,-189,closing},sign={1,sb,sc};
        for(int t=0;t<=End;t++){
            var frame=new Body[3];
            for(int i=0;i<3;i++){
                double a=angles[i]*Math.PI/180,vt=sign[i]*transverse,w=vt/ranges[i];
                Vec start=new Vec(ranges[i],0).Rot(a),v=new Vec(radial[i],vt).Rot(a);
                Vec turn=v.Rot(w*t*Tick/1000.0);
                frame[i]=new Body{p=start+new Vec(turn.y-v.y,v.x-turn.x)*(1/w),v=turn};
            }
            track[t]=frame;
        }
        return track;
    }
    static double Closest(Body ship,Body[] group){
        return Math.Min((ship.p-group[0].p).Len,Math.Min((ship.p-group[1].p).Len,(ship.p-group[2].p).Len));
    }
    // Only this snapshot is passed to the policies. Future NPC velocity is unknown.
    static int Pick(Body ship,Body[] seen,int current,string rule,int expectedLag){
        if(rule=="near" || rule=="ahead"){
            double best=double.PositiveInfinity,old=0;
            int pick=current;
            for(int i=0;i<3;i++){
                Vec r=seen[i].p-ship.p,v=seen[i].v-ship.v;
                double d=r.Len;
                double score=rule=="near"?d:Math.Max(0,d+2*(r.x*v.x+r.y*v.y)/Math.Max(.001,d));
                if(i==current)old=score;
                if(score<best){best=score;pick=i;}
            }
            return best+2000<old?pick:current;
        }
        var now=(Body[])seen.Clone();
        if(rule=="sector"){
            // Round the bearing, preserving relative radial and transverse rates.
            for(int i=0;i<3;i++){
                Vec r=now[i].p-ship.p;
                double a=Math.Atan2(r.y,r.x),step=Math.PI/6;
                double error=Math.Round(a/step)*step-a;
                now[i].p=ship.p+r.Rot(error);
                now[i].v=ship.v+(now[i].v-ship.v).Rot(error);
            }
        }
        // Coast NPCs at their present velocity and keep current E until expected input.
        for(int ms=expectedLag;ms>0;ms-=100){
            double dt=Math.Min(ms,100)*.001;
            ship.Move(now[current],dt);
            for(int j=0;j<3;j++)now[j].p+=now[j].v*dt;
        }
        int chosen=current;
        double high=-1,stay=0;
        for(int i=0;i<3;i++){
            Body copy=ship;
            Body[] npcs=(Body[])now.Clone();
            double minimum=double.PositiveInfinity;
            for(int step=0;step<50;step++){
                copy.Move(npcs[i],.1);
                for(int j=0;j<3;j++)npcs[j].p+=npcs[j].v*.1;
                minimum=Math.Min(minimum,Closest(copy,npcs));
            }
            if(i==current)stay=minimum;
            if(minimum>high){high=minimum;chosen=i;}
        }
        return high>stay+250?chosen:current;
    }
    static int Ticks(int ms){return (ms+Tick/2)/Tick;}
    static void Fly(int id,Body[][] track,string rule,string mode,int phase,bool trace){
        bool timed=phase>=0;
        bool measuredInput=timed && mode!="sparse";
        int lag=mode=="instant"?0:mode=="half"?500:mode=="slow"?1000:200;
        int interval=mode=="hz5"?200:mode=="hz10"?100:1000;
        int next=0,due=-1,recheck=-1,k=1,proposed=-1,changes=0,altered=0,checkedCount=0;
        int slot=0,lockUntil=0,below=0,below12=0,pre15=0;
        double min=double.PositiveInfinity;
        Body ship=new Body();
        for(int t=0;t<=End;t++){
            Body[] seen=track[t];
            double d=Closest(ship,seen);
            min=Math.Min(d,min);
            if(t<=Ticks(measuredInput?lags[phase]:lag) && d<=15000)pre15=1;
            if(t<End && d<=15000)below+=Tick;
            if(t<End && d<=12000)below12+=Tick;
            if(t<End && t==next){
                int j=(slot+Math.Max(0,phase))%4;
                next+=Ticks(timed?(mode=="one"?first[j]:both[j]):interval);
                slot++;
                if(t>=lockUntil && due<0){
                    int candidate=Pick(ship,seen,k,rule,measuredInput?MeanLag:lag);
                    if(candidate!=k){
                        proposed=candidate;
                        due=t+Ticks(measuredInput?lags[j]:lag);
                        lockUntil=t+Ticks(2000);
                        if(mode=="check")recheck=due-Ticks(200);
                    }
                }
            }
            if(t<End && t==recheck){
                int revised=Pick(ship,seen,k,rule,200);
                checkedCount++;
                if(revised!=proposed)altered++;
                proposed=revised;
                recheck=-1;
            }
            if(t<End && t==due){
                if(k!=proposed)changes++;
                k=proposed;
                due=-1;
            }
            if(trace && t%10==0){
                traces.WriteLine("{0},{1},{2},{3},{4},{5:F0},{6:F0},{7:F0},{8},{9:F0},{10:F0},{11:F0},{12:F0},{13:F0},{14:F0},{15:F0},{16:F0},{17:F0}",id,mode,rule,phase,t*Tick,
                    (ship.p-seen[0].p).Len,(ship.p-seen[1].p).Len,(ship.p-seen[2].p).Len,k,ship.v.Len,
                    ship.p.x,ship.p.y,seen[0].p.x,seen[0].p.y,seen[1].p.x,seen[1].p.y,seen[2].p.x,seen[2].p.y);
            }
            if(t==End)break;
            ship.Move(seen[k],Tick*.001);
            if(ship.v.Len>Cap+.001 || double.IsNaN(ship.v.Len))throw new Exception("speed");
        }
        Console.WriteLine("{0},{1},{2},{3},{4:F3},{5},{6},{7},{8},{9},{10},{11},{12}",
            id,mode,rule,phase,min,below,below12,changes,checkedCount,altered,min<=15000?1:0,min<=12000?1:0,pre15);
    }
    static int[] Read(){
        string line=Console.ReadLine();
        if(line==null)return null;
        return Array.ConvertAll(line.Split(','),int.Parse);
    }
    public static void Main(string[] args){
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        var parms=Read();
        Tau=parms[0]/1000.0; Cap=parms[1]/10.0; MeanLag=parms[2];
        for(int i=0;i<4;i++){
            int[] row=Read();lags[i]=row[0];first[i]=row[1];both[i]=row[2];
            if(!(200<lags[i] && lags[i]<first[i] && first[i]<both[i]))throw new Exception("timing");
        }
        using(traces=new StreamWriter(args[0])){
            traces.WriteLine("case,mode,rule,phase,ms,a,b,c,target,speed,x,y,ax,ay,bx,by,cx,cy");
            Console.WriteLine("case,mode,rule,phase,min_m,ms15,ms12,changes,checked,altered,hit15,hit12,pre15");
            int[] g;
            while((g=Read())!=null){
                int id=g[0];
                var world=World(g[1],g[2],g[3],g[4],g[5],g[6]);
                bool sample=id==49 || id==122 || id==251 || id==306 || id==325;
                foreach(string rule in new[]{"near","ahead","plan","sector"}){
                    foreach(string mode in new[]{"pilot","one","check","sparse"})
                        for(int phase=0;phase<4;phase++)Fly(id,world,rule,mode,phase,sample && phase==0);
                    foreach(string mode in new[]{"instant","local","half","slow","hz5","hz10"})
                        Fly(id,world,rule,mode,-1,sample);
                }
            }
        }
    }
}
