using System;
using System.IO;
using System.Diagnostics;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace EveOS {
class BusRecorder {
 static StreamWriter file;
 static void Record(string kind,object value){
  file.WriteLine(Json.Encode(new {receivedUtc=DateTime.UtcNow.ToString("o"),kind,value}));
  file.Flush();
 }
 static int Main(string[] args){
  int seconds;
  if(args.Length<1||args.Length>2||!int.TryParse(args[0],out seconds)||seconds<1||seconds>7200||
   (args.Length==2&&args[1]!="--retained"))return 2;
  string path="bus-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+".jsonl";
  using(file=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read))){
   try{
    var snap=CommandPipe.Send(false,new Map{{"action","snapshot"}})["snapshot"].AsMap();
    Record("snapshot",snap);
    var c=snap["cursor"].AsMap();
    if(args.Length==2){
     var log=CommandPipe.Send(false,new Map{{"action","event_log"}});
     if(!Equals(log["busId"],c["busId"]))throw new IOException("bus changed");
     var rows=(object[])log["rows"];
     long start=Convert.ToInt64(log["through"])-rows.Length;
     if(start>0){Record("missingPrefix",start);Console.WriteLine("Unavailable prefix: {0}",start);}
     c["seq"]=start;
    }
    var watch=Stopwatch.StartNew();
    int count=0;
    do{
     var reply=CommandPipe.Send(false,new Map{{"action","wait_events"},{"after",c},
      {"types",new[]{"mission.accepted","mission.started","mission.closed","pilot.report","pilot.needs_help",
       "pilot.hint_accepted","control.revoked","hud.alert","hud.changed","drone.changed","scan.threat","sensor.stopped"}},
      {"timeoutMs",Math.Max(0,Math.Min(5000,seconds*1000-(int)watch.ElapsedMilliseconds))}});
     if(!Equals(reply["ok"],true)){Record("error",reply);return 3;}
     long n=Convert.ToInt64(c["seq"]);
     foreach(var x in (object[])reply["events"]){
      var r=x.AsMap();
      if(Convert.ToInt64(r["seq"])!=++n||!Equals(r["busId"],c["busId"]))throw new IOException("event gap");
      Record("event",x);count++;
      Console.WriteLine("{0} {1}",n,r.Str("type"));
     }
     var next=reply["cursor"].AsMap();
     if(Convert.ToInt64(next["seq"])!=n||!Equals(next["busId"],c["busId"]))throw new IOException("cursor gap");
     c=next;
    }while(watch.Elapsed.TotalSeconds<seconds);
    Record("end",c);
    Console.WriteLine("{0}: {1} events",path,count);
    return 0;
   }catch(Exception e){Record("error",e.Message);Console.Error.WriteLine(e.Message);return 1;}
  }
 }
}
}
