// Offline only. Share the MOTION-05 world, integrator and L3 forecast.
using System;
using System.IO;
using System.Globalization;
using System.Threading;

static class Motion06 {
    public static void Main(string[] args) { Motion05.Experiment06(args[0]); }
}
static partial class Motion05 {
    const int Delay06=200, Fresh06=500;
    static int[] ages,radialOK;
    static StreamWriter events06;
    static int Distance06(double d){return (int)Math.Round(d/1000.0,MidpointRounding.AwayFromZero)*1000;}
    // Ground-truth identities are used by the simulated UI, never by the rule.
    static void SortRows(int[] indices,double[] distance){
        for(int i=1;i<3;i++)for(int j=i;j>0 && distance[indices[j]]<distance[indices[j-1]];j--){
            int a=indices[j];indices[j]=indices[j-1];indices[j-1]=a;
        }
    }
    static int AtRow(Body ship,Body[] group,int row){
        var d=new double[3];
        for(int i=0;i<3;i++)d[i]=(ship.p-group[i].p).Len;
        int[] ix={0,1,2}; SortRows(ix,d);
        return ix[row];
    }
    struct Choice {
        public int row,level,auditId,threat;
    }
    static Choice Decide06(Body ship,Body[] contacts,int selected,string rule,int gate,
                           bool radial,bool vectors,bool rounded,int lag){
        int[] ix={0,1,2};
        var raw=new double[3];
        for(int i=0;i<3;i++)raw[i]=(contacts[i].p-ship.p).Len;
        SortRows(ix,raw);
        int current=Array.IndexOf(ix,selected);
        bool combined=rule=="mix" || rule=="hud";
        int level=rule=="near"?1:rule=="ahead"?(radial?2:0):
                  rule=="plan"?(vectors && radial?3:0):
                  !radial?1:(rule=="mix" && vectors?3:2);
        if(level==0)return new Choice{row=-1};
        var sensor=level==3?new Body[3]:null;
        double low=double.PositiveInfinity,best=double.PositiveInfinity,old=0;
        int pick=current;
        for(int j=0;j<3;j++){
            int i=ix[j];
            Vec rel=contacts[i].p-ship.p;
            double d=rounded?Distance06(raw[i]):raw[i];
            double score=d;
            if(level>=2){
                Vec v=contacts[i].v-ship.v;
                double vr=(rel.x*v.x+rel.y*v.y)/Math.Max(.001,raw[i]);
                score=Math.Max(0,d+2*vr);
            }
            if(level==3){
                sensor[j]=contacts[i];
                sensor[j].p=ship.p+rel*(Math.Max(1,d)/Math.Max(.001,raw[i]));
            }
            low=Math.Min(low,Math.Min(d,score));
            if(score<best){best=score;pick=j;}
            if(j==current)old=score;
        }
        if(combined && low>gate)return new Choice{row=-1,level=level==1?1:2,threat=0};
        if(level==3)pick=Pick(ship,sensor,current,"plan",lag);
        else if(best+2000>=old)pick=current;
        return new Choice{row=pick==current?-1:pick,level=level,auditId=ix[pick],threat=1};
    }
    static void Fly06(int id,Body[][] track,string mode,string rule,int gate,int block,StreamWriter output){
        bool clean=mode=="clean",rounded=!clean;
        bool replay=block>=0;
        bool review=mode=="refresh" || mode=="partial";
        int start=clean?0:Ticks(500);
        int next=start,k=1,lockUntil=0,due=-1,verifyAt=-1;
        int changes=0,ms15=0,ms12=0,stale=0,missing=0,quiet=0,cool=0;
        int proposals=0,revised=0,aborted=0,swaps=0,wrong=0,first=-1;
        double min=double.PositiveInfinity;
        int[] counts=new int[4];
        var history=new Body[End+1];
        Body ship=new Body();
        Choice pending=new Choice();
        bool useRadial=true,useVectors=true;
        bool example=(rule=="mix" || rule=="hud") &&
            ((id==251 && block==6)||(id==58 && block==9)||(id==54 && block==14)||
             (id==150 && block==0)||(id==304 && block==5));
        int level=0,initial=-1,aim=-1,ageAtTick=0;
        string action="";
        for(int t=0;t<=End;t++){
            history[t]=ship;
            Body[] seen=track[t];
            double d=Closest(ship,seen);
            min=Math.Min(d,min);
            if(t==End)break;
            if(d<=15000)ms15+=Tick;
            if(d<=12000)ms12+=Tick;
            if(t==next){
                int slot=(t-start)/Ticks(1000);
                next+=Ticks(1000);
                int mask=12*block+slot;
                int age=replay?ages[mask]:0;
                useRadial=!replay || radialOK[mask]==1;
                useVectors=mode!="partial" || (slot+block)%2==0;
                level=0;initial=aim=-1;ageAtTick=age;
                action=age+Delay06>Fresh06?"stale":"cool";
                if(age+Delay06>Fresh06)stale++;
                else if(t<lockUntil)cool++;
                else {
                    int readAt=t-Ticks(age);
                    if(readAt<0 || readAt>t)throw new Exception("invalid sensor time");
                    var a=Decide06(history[readAt],track[readAt],k,rule,gate,useRadial,useVectors,rounded,age+Delay06);
                    level=a.level;
                    action=a.threat==0?"quiet":"keep";
                    if(a.level==0)missing++;
                    else {
                        counts[a.level]++;
                        if(a.threat==0)quiet++;
                        if(a.row>=0){
                            proposals++;pending=a;due=t+Ticks(Delay06);
                            initial=a.row;
                            lockUntil=t+Ticks(2000);
                            if(review)verifyAt=t+Ticks(100);
                        }
                    }
                }
            }
            if(t==verifyAt){
                var revisedChoice=Decide06(ship,seen,k,rule,gate,useRadial,useVectors,rounded,100);
                if(revisedChoice.row<0){aborted++;due=-1;action="cancel";}
                else {
                    if(revisedChoice.row!=pending.row)revised++;
                    pending=revisedChoice;
                }
                verifyAt=-1;
            }
            if(t==due){
                int clicked=clean?pending.auditId:AtRow(ship,seen,pending.row);
                aim=pending.auditId;
                action=clicked==k?"same":clicked!=aim?"swap":pending.row!=initial?"reroute":"switch";
                if(clicked!=pending.auditId)swaps++;
                if(clicked==k)wrong++;
                else {changes++;if(first<0)first=t*Tick;}
                k=clicked;due=-1;
            }
            if(example && t>=start && (t-start)%Ticks(1000)==Ticks(Delay06)){
                events06.WriteLine("{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},{13:F0},{14:F0},{15:F0}",
                    id,block,mode,rule,t*Tick-Delay06,ageAtTick,useRadial?1:0,level,action,
                    initial+1,aim<0?0:pending.row+1,aim,k,
                    (ship.p-seen[0].p).Len,(ship.p-seen[1].p).Len,(ship.p-seen[2].p).Len);
            }
            ship.Move(seen[k],Tick*.001);
            if(ship.v.Len>Cap+.001 || double.IsNaN(ship.v.Len))throw new Exception("velocity");
        }
        if(counts[1]+counts[2]+counts[3]+missing+stale+cool!=12 ||
            proposals!=aborted+wrong+changes || due!=-1)throw new Exception("accounting");
        output.WriteLine("{0},{1},{2},{3},{4},{5:F3},{6},{7},{8},{9},{10},{11},{12},{13},{14},{15},{16},{17},{18},{19},{20},{21},{22},{23}",
            id,mode,rule,gate/1000,block,min,ms15,ms12,min<=15000?1:0,min<=12000?1:0,
            changes,first,counts[1],counts[2],counts[3],stale,missing,quiet,cool,proposals,revised,aborted,swaps,wrong);
    }
    public static void Experiment06(string path){
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        var config=Read();
        Tau=config[0]/1000.0;Cap=config[1]/10.0;
        ages=Read();radialOK=Read();
        if(ages.Length!=240 || radialOK.Length!=240)throw new Exception("mask length");
        using(events06=new StreamWriter(path+".events"))
        using(var output=new StreamWriter(path)){
            events06.WriteLine("case,block,mode,rule,tick,age,vr,level,action,initial,row,aim,selected,a,b,c");
            output.WriteLine("case,mode,rule,gate_km,block,min_m,ms15,ms12,hit15,hit12,changes,first_ms,l1,l2,l3,stale,missing,quiet,cool,proposals,revised,aborted,swaps,already_selected");
            int[] g;
            while((g=Read())!=null){
                int id=g[0];
                var track=World(g[1],g[2],g[3],g[4],g[5],g[6]);
                foreach(string rule in new[]{"near","ahead","plan","flex","hud","mix"}){
                    bool gated=rule=="mix" || rule=="hud";
                    foreach(int threshold in gated?new[]{15,18,20,22,25}:new[]{0})
                        Fly06(id,track,"clean",rule,threshold*1000,-1,output);
                    int gate=gated?20000:0;
                    Fly06(id,track,"rounded",rule,gate,-1,output);
                    for(int block=0;block<20;block++){
                        Fly06(id,track,"replay",rule,gate,block,output);
                        Fly06(id,track,"refresh",rule,gate,block,output);
                        if(rule=="mix")Fly06(id,track,"partial",rule,gate,block,output);
                    }
                }
            }
        }
    }
}
