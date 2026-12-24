using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace EveOS {
class AttentionCheck {
 static Map Decode(object x){return Json.Parse(Json.Encode(x)).AsMap();}
 static void Check(bool ok){if(!ok)throw new Exception("attention check failed");}
 static List<Map> Read(EventBus bus,ref Map cursor){
  var records=new List<Map>();
  for(;;){
   var result=Decode(bus.Request(new Map{{"action","wait_events"},{"after",cursor},{"timeoutMs",0},{"types",EventBus.Topics}},()=>false));
   Check(Equals(result["ok"],true));
   cursor=result["cursor"].AsMap();
   if(Equals(result["timedOut"],true))return records;
   foreach(var item in result.Items("events",16))records.Add(item.AsMap());
  }
 }
 static void Main(){
  var cfg=Json.Parse(File.ReadAllText("../../../../pilot-control/event-bus.json")).AsMap();
  long ms=0;
  foreach(int hz in new[]{5,2})foreach(int phase in Enumerable.Range(0,hz==5?1:5)){
   ms=0;
   var bus=new EventBus(cfg,()=>ms);
   Map c=Decode(bus.Position()),d=Decode(bus.Position());
   string gen=bus.Begin("archive-"+hz+"-"+phase);
   bus.Pilot(gen,"mission.started",null);
   var reader=new List<Map>();
   var expected=new List<string>();
   foreach(string line in File.ReadLines("attention-events.csv").Skip(1)){
    var x=line.Split(',');
    if(int.Parse(x[0])!=hz||int.Parse(x[1])!=phase)continue;
    ms=long.Parse(x[2]);
    var data=new {ms,slot=int.Parse(x[3]),id=int.Parse(x[4]),kind=x[6],distance=x[7],radial=x[8],near=x[10]};
    expected.Add(Json.Encode(data));
    bus.TestEmit(gen,data);
    reader.AddRange(Read(bus,ref c));
   }
   bus.Close(gen,"completed","archive");
   bus.TestEmit(gen,new {late=true});
   reader.AddRange(Read(bus,ref c));
   var second=Read(bus,ref d);
   Check(Json.Encode(reader)==Json.Encode(second)&&Read(bus,ref d).Count==0);
   Check(reader.Count==expected.Count+3 && reader.Last().Str("type")=="mission.closed");
   var log=Decode(bus.Request(new Map{{"action","event_log"}},()=>false)).Items("rows",256);
   Check(log.Length==reader.Count);
   string file="rehearsal-"+hz+"-"+phase+".jsonl";
   File.WriteAllLines(file,reader.Select(r=>Json.Encode(r)));
   var disk=File.ReadLines(file).Select(s=>Json.Parse(s).AsMap()).ToList();
   Check(disk.Count==log.Length);
   for(int j=0;j<disk.Count;j++){
    var r=disk[j];
    Check(Equals(r["seq"],j+1)&&Equals(r["pilotRun"],gen)&&Equals(log[j].AsMap()["seq"],r["seq"]));
    if(j>=2 && j<disk.Count-1)Check(r.Str("type")=="overview.attention"&&Json.Encode(r["data"])==expected[j-2]);
   }
   Console.WriteLine("PASS {0} Hz phase {1}: {2} signals, {3} envelopes x 2 readers + disk",hz,phase,expected.Count,disk.Count);
   bus.Stop();
  }
 }
}
}
