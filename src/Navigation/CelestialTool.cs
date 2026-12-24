using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    internal static object CelestialTool(){
        var str=new {type="string"};
        var num=new {type="number"};
        var ms=new {type="integer",minimum=0,maximum=120000};
        return new {name="celestial",annotations=new {readOnlyHint=true,destructiveHint=false},
            description="3D SDE landmarks, not live ship positions or evidence of safety. inspect system, detail objects/coordinates/distances (pairs by id or from origin). coverage origin, detail objects to list inside and outside. cone origin and target, full angle. vantage kind default belt. safespot optional origin/destination, ship or fitted warpSpeedAU, fraction default most remote. Timing from confirmed warp only. Supply measured openDelayMs, saveDelayMs, uncertaintyMs and registration for command window. Atlas bookmarkId must be pending SAFE, preview never reserves. constellation name uses public ESI and optional DOTLAN route snapshot. Pages via nextOffset. Use exact landmark labels or numeric IDs as strings.",
            inputSchema=new {type="object",required=new[]{"action"},additionalProperties=false,properties=new {
                action=new {type="string",@enum=new[]{"inspect","coverage","cone","vantage","safespot","constellation"}},
                system=new {anyOf=new object[]{str,new {type="integer"}}},name=str,origin=str,destination=str,target=str,
                angle=new {type="integer",@enum=Angles},rangeAU=new {type="number",minimum=.000001,maximum=14.4},
                detail=new {type="string",@enum=new[]{"summary","objects","coordinates","distances"}},
                kind=new {type="string",@enum=Kinds},offset=new {type="integer",minimum=0},
                limit=new {type="integer",minimum=1,maximum=100},ship=str,bookmarkId=str,
                fraction=new {type="number",minimum=.000001,maximum=.999999},warpSpeedAU=num,subwarpMps=num,toleranceAU=num,
                openDelayMs=ms,saveDelayMs=ms,uncertaintyMs=ms,registration=new {type="string",@enum=new[]{"unknown","open","save"}},
                calibration=new {type="object",additionalProperties=false,required=new[]{"observedDistanceAU","openedMs","savedMs"},
                    properties=new {observedDistanceAU=num,openedMs=new {type="integer"},savedMs=new {type="integer"}}}
            }}};
    }
    internal object Celestial(Map q){
        string action=q.Str("action");
        const string basic="action system ";
        switch(action){
            case "inspect":q.Only(basic+"detail origin kind offset limit");break;
            case "coverage":q.Only(basic+"detail origin kind rangeAU offset limit");break;
            case "cone":q.Only(basic+"origin target angle rangeAU offset limit");break;
            case "vantage":q.Only(basic+"kind rangeAU offset limit");break;
            case "safespot":q.Only(basic+"origin destination rangeAU ship fraction warpSpeedAU subwarpMps toleranceAU openDelayMs saveDelayMs uncertaintyMs registration bookmarkId calibration");break;
            case "constellation":q.Only("action name");break;
            default:throw new ArgumentException("invalid_action");
        }
        now=DateTime.UtcNow;
        var missing=new List<string>();
        var warnings=new List<string>{"geometry_only_no_ship_position_or_contact_guarantee"};
        var result=new Map{{"action",action},{"sdeBuild",3857798}};
        double range=Value(q,"rangeAU",.000001,14.4,14.4);
        var atlas=ReadAtlas();
        try{
            if(sky==null) sky=new Sky();
            result["sdeReleasedAt"]=sky.release;
            if(action=="constellation") GroupSurvey(result,q,atlas,missing,warnings);
            else{
                string id=Id(q.Get("system"));
                var info=systems[id];
                result["system"]=Name(id);result["systemId"]=int.Parse(id);
                var all=sky.Load(id);
                if(all.Length==0) throw new InvalidDataException();
                result["region"]=info["region"];result["constellation"]=sky.index[id][1];
                result["security"]=info["security"];result["totals"]=Totals(all);
                var confirmed=atlas.marks.Values.Where(m=>Confirmed(m) && m["systemId"].ToString()==id)
                    .OrderByDescending(m=>m.Str("lastVerifiedAt")).ToArray();
                result["atlasConfirmed"]=confirmed.Length;
                if(confirmed.Length>0) result["recentAtlas"]=confirmed.Take(3).Select(m=>new {label=m["gameLabel"],verified=m["lastVerifiedAt"]});
                if(action!="inspect") result["rangeAU"]=range;
                if(action=="inspect") InspectSky(result,q,all);
                if(action=="vantage") Vantage(result,q,all,range);
                if(action=="safespot") Safe(result,q,id,atlas,all,range,missing,warnings);
                if(action=="cone" || action=="coverage"){
                    var origin=Locate(all,q.Str("origin"));
                    result["origin"]=origin.label;
                    if(action=="coverage") Coverage(result,q,all,origin,range);
                    else Cone(result,q,all,origin,range);
                }
                if(Equals(result.Get("minimumProven"),false)){
                    missing.Add("minimum_proof");warnings.Add("search_limit_upper_bound");
                }
            }
        }catch(IOException){missing.Add("sde_geometry");}
         catch(InvalidDataException){missing.Add("sde_geometry");}
        result["asOfUtc"]=Iso(now);result["missing"]=missing;result["warnings"]=warnings;
        result["partial"]=missing.Count>0;
        return new {content=new[]{new {type="text",text=Json.Encode(result)}},structuredContent=result};
    }
}
}
