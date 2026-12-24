using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Globalization;

namespace EveOS {
partial class Activity {
    static string Plain(string html){
        return WebUtility.HtmlDecode(Regex.Replace(html,"<[^>]*>","")).Trim();
    }
    static DateTime DotTime(string page,string name,DateTime fetched){
        var m=Regex.Match(page,"<td title=\""+name+"\">\\s*<b>([^<]*)</b>");
        DateTime t;
        if(!DateTime.TryParseExact(m.Groups[1].Value+" "+fetched.Year,"dd MMM HH:mm yyyy",CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out t)) return default(DateTime);
        if(t>fetched.AddDays(180)) t=t.AddYears(-1);
        return t;
    }
    internal static List<string> ParseDot(string page,DateTime fetched,Func<string,string> resolve,Snapshot kills,Snapshot jumps,bool high){
        if(!page.Contains("Kills/Jumps in the last 3 hours") || high && !page.Contains("id=\"wp_type2\" checked=\"checked\"")) throw new FormatException();
        int start=page.IndexOf("<th>SolarSystem</th>",StringComparison.Ordinal);
        if(start<0) throw new FormatException();
        int end=page.IndexOf("</table>",start,StringComparison.Ordinal);
        if(end<0) throw new FormatException();
        var table=page.Substring(start,end-start);
        var headers=Regex.Matches(table,@"<th[^>]*>(.*?)</th>",RegexOptions.Singleline).Cast<Match>().Select(h=>Plain(h.Groups[1].Value));
        if(!headers.SequenceEqual(new[]{"SolarSystem","Sec","Holder","Kills","Jumps"})) throw new FormatException();
        kills.updated=DotTime(page,"Kills",fetched);
        jumps.updated=DotTime(page,"Jumps",fetched);
        kills.fetched=jumps.fetched=fetched;
        kills.expires=jumps.expires=fetched.AddMinutes(15);
        var names=new List<string>();
        foreach(Match row in Regex.Matches(table,@"<tr\b[^>]*>(.*?)</tr>",RegexOptions.Singleline)){
            var cells=Regex.Matches(row.Value,@"<td\b[^>]*>(.*?)</td>",RegexOptions.Singleline).Cast<Match>().Select(x=>x.Groups[1].Value).ToArray();
            if(cells.Length!=7) throw new FormatException();
            string id=resolve(Plain(cells[2]));
            if(!cells[2].Contains("link-5-"+id+"\"")) throw new FormatException();
            names.Add(id);
            for(int j=0;j<2;j++){
                string text=Plain(cells[j+5]);
                if(text=="" || text=="-") continue;
                int value;
                if(!int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out value)) throw new FormatException();
                (j==0?kills:jumps).rows[int.Parse(id)]=new[]{value};
            }
        }
        if(names.Count==0) throw new FormatException();
        return names;
    }
    internal List<string> dotPath;
    DateTime lastFile;
    bool lastHigh;
    internal void Dotlan(Func<string,string> resolve,bool high,bool persist=true){
        if(root==null) return;
        string file=Path.Combine(root,"dotlan-route.html");
        DateTime stamp=File.Exists(file)?File.GetLastWriteTimeUtc(file):default(DateTime);
        if(lastFile==stamp && lastHigh==high && (dotPath!=null || data[2].error!=null)) return;
        lastFile=stamp;lastHigh=high;dotPath=null;
        var kills=new Snapshot{key=Keys[2]};var jumps=new Snapshot{key=Keys[3]};
        if(stamp==default(DateTime)){
            kills.error=jumps.error="snapshot_missing";
        }else{
            try{
                if(new FileInfo(file).Length>2000000 || stamp>DateTime.UtcNow.AddMinutes(1)) throw new FormatException();
                dotPath=ParseDot(File.ReadAllText(file),stamp,resolve,kills,jumps,high);
            }catch(Exception){
                kills=new Snapshot{key=Keys[2],error="invalid_table_or_mode"};
                jumps=new Snapshot{key=Keys[3],error="invalid_table_or_mode"};
            }
        }
        if(persist){Save(2,kills,DateTime.UtcNow);Save(3,jumps,DateTime.UtcNow);}
        else {data[2]=kills;data[3]=jumps;}
    }
}
}
