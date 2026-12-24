using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using EveOS;
using Map=System.Collections.Generic.Dictionary<string,object>;

// Standalone read-only console. No game client, MCP server or input backend.
static class Diagnostics
{
    sealed class Stats
    {
        internal readonly List<double> Times=new List<double>();
        internal int Failed;
        internal string Percentile(int percent)
        {
            if (Times.Count==0) return "-";
            if (percent==50 && Times.Count%2==0)
                return ((Times[Times.Count/2-1]+Times[Times.Count/2])/2).ToString("F2");
            return Times[(Times.Count*percent-1)/100].ToString("F2");
        }
    }
    static string Label(Map row,string field)
    {
        string value=row.Get(field) as string;
        return value!=null && Regex.IsMatch(value,@"\A[A-Za-z0-9_.+-]{1,64}\z")?value:"-";
    }
    static int Main(string[] args)
    {
        Console.OutputEncoding=new UTF8Encoding(false);
        if (args.Length>1 || (args.Length==1 && !Regex.IsMatch(args[0],@"\A[a-f0-9]{32}\z")))
        {
            Console.Error.WriteLine(@".\cmd_runners\observe\Diagnostics.cmd [runId]");
            return 2;
        }
        try
        {
            var dir=new DirectoryInfo(LogFiles.DirectoryPath);
            var files=dir.Exists ? dir.GetFiles("eveos-*.jsonl") : new FileInfo[0];
            var runs=files.Where(f=>(f.Attributes&FileAttributes.ReparsePoint)==0 && LogFiles.Segment.IsMatch(f.Name))
                .GroupBy(f=>LogFiles.Segment.Match(f.Name).Groups[1].Value)
                .OrderByDescending(g=>g.Max(f=>f.LastWriteTimeUtc));
            foreach (var run in runs)
                if ((args.Length==0 || args[0]==run.Key) && Report(run,args.Length==1)) return 0;
            Console.WriteLine("Нет вызовов для отчёта. Запусти сессию с --debug. Папка {0}",dir.FullName);
            return 0;
        }
        catch (IOException) { Console.Error.WriteLine("Журнал недоступен или сменился во время чтения."); }
        catch (UnauthorizedAccessException) { Console.Error.WriteLine("Нет доступа к журналу."); }
        return 1;
    }
    static bool Report(IGrouping<string,FileInfo> run,bool explicitRun)
    {
        var stats=new SortedDictionary<string,Stats>();
        var issues=new Queue<string>();
        var scale=new Stats();
        var printed=new Stats();
        var input=new List<string>();
        int inputId=0;
        string lastGesture=null;
        string backend="-",version="-",stop=null,detail=null;
        int drops=0,invalid=0,starts=0,finishes=0,detailCall=0;
        long previous=0;
        bool gap=false;
        foreach (var file in run.OrderBy(f=>f.Name,StringComparer.Ordinal))
        using (var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        using (var reader=new StreamReader(stream,Encoding.UTF8))
        {
            string line;
            while ((line=reader.ReadLine())!=null)
            {
                try
                {
                    var r=Json.Parse(line).AsMap();
                    if (!Equals(r.Get("logger"),"EveOS") || !Equals(r.Get("runId"),run.Key) || !Equals(r.Get("schema"),1))
                    { invalid++; continue; }
                    long seq=Convert.ToInt64(r["seq"]);
                    if (seq!=previous+1) gap=true;
                    previous=seq;
                    string kind=Label(r,"event");
                    if (kind=="run.start" || kind=="call.finish")
                    {
                        backend=Label(r,"backend");
                        version=Label(r,"version");
                    }
                    if (kind=="call.start") starts++;
                    if (kind=="run.stop") { stop=Label(r,"reason"); drops=(int)r["droppedBatches"]; }
                    if (kind=="guard.failed") { detail=Label(r,"detail"); detailCall=(int)r["callId"]; }
                    if (kind=="input" && (Equals(r.Get("tool"),"click") || Equals(r.Get("tool"),"shortcut")))
                    {
                        int call=(int)r["callId"];
                        if (inputId!=call) { input.Clear(); inputId=call; }
                        if (input.Count<6)
                            input.Add(String.Format("{0}[{3}] {1:F3}{2}",Label(r,"action"),Convert.ToDouble(r["offsetMs"]),
                                Equals(r.Get("sent"),true)?"":" [ошибка]",Convert.ToInt32(r.Get("code"))));
                    }
                    if (kind!="call.finish") continue;
                    int id=(int)r["callId"];
                    string name=Label(r,"tool"),delivery=Label(r,"delivery");
                    if ((name=="click" || name=="shortcut") && r.Get("modifier")!=null)
                    {
                        lastGesture=String.Format("#{0} {1} + ЛКМ   {2}   cleanup={3}\n{4}",id,Label(r,"modifier"),
                            Label(r,"status"),Label(r,"cleanup"),inputId==id?String.Join("   ",input):"Нет записей input");
                    }
                    if (r.Get("scaleMs")!=null) scale.Times.Add(Convert.ToDouble(r["scaleMs"]));
                    if (r.Get("print3Ms")!=null)
                        printed.Times.Add(Convert.ToDouble(r["print3Ms"])+Convert.ToDouble(r.Get("print1Ms")));
                    Stats s;
                    if (!stats.TryGetValue(name,out s)) stats.Add(name,s=new Stats());
                    if (r.Get("reason")==null && (delivery=="written" || delivery=="local"))
                        s.Times.Add(Convert.ToDouble(r["serverMs"]));
                    else
                    {
                        s.Failed++;
                        string why=Label(r,"reason");
                        if (id==detailCall && detail!="-") why+="/"+detail;
                        issues.Enqueue(String.Format("#{0} {1}   {2}   {3}   {4}   cleanup={5}   delivery={6}",
                            id,name,Label(r,"status"),Label(r,"stage"),why,Label(r,"cleanup"),delivery));
                        if (issues.Count>8) issues.Dequeue();
                    }
                    finishes++;
                }
                catch (Exception e)
                {
                    if (!(e is ArgumentException || e is InvalidOperationException || e is InvalidCastException ||
                        e is FormatException || e is OverflowException || e is KeyNotFoundException || e is NullReferenceException)) throw;
                    invalid++;
                }
            }
        }
        if (!explicitRun && starts==0 && finishes==0) return false;
        Console.WriteLine("EveOS {0}   {1}   runId {2}",version,backend,run.Key);
        Console.WriteLine("Начато {0}   Завершено {1}   Сегментов {2}",starts,finishes,run.Count());
        if (stop==null) Console.WriteLine("Нет run.stop. Сессия активна или прервалась. Число потерь неизвестно.");
        else Console.WriteLine("Остановка {0}   Потеряно пакетов {1}",stop,drops);
        if (invalid>0 || gap || starts!=finishes || drops!=0)
            Console.WriteLine("Данные неполные. Повреждённых или незавершённых строк {0}.",invalid);
        Console.WriteLine("Время вызовов без ошибок сервера и передачи, мс. Эффект в игре проверяется по кадру.");
        Console.WriteLine("{0,-18}{1,8}{2,10}{3,12}{4,12}","Инструмент","Успех","Ошибки","p50","p95");
        foreach (var entry in stats)
        {
            var s=entry.Value;
            s.Times.Sort();
            Console.WriteLine("{0,-18}{1,8}{2,10}{3,12}{4,12}",entry.Key,s.Times.Count,s.Failed,s.Percentile(50),s.Percentile(95));
        }
        if (printed.Times.Count+scale.Times.Count>0)
        {
            printed.Times.Sort();
            scale.Times.Sort();
            Console.WriteLine("Медианы, мс   PrintWindow {0} (n={1})   Масштабирование {2} (n={3})",
                printed.Percentile(50),printed.Times.Count,scale.Percentile(50),scale.Times.Count);
        }
        if (lastGesture!=null)
        {
            Console.WriteLine("Последний клик с клавишами, мс от начала запроса");
            Console.WriteLine(lastGesture);
        }
        if (issues.Count>0) Console.WriteLine("Последние ошибки");
        foreach (var issue in issues) Console.WriteLine(issue);
        return true;
    }
}
