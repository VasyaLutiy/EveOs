#if !REFLEX_SHOW
#error Only cmd_runners\flight\Show-Reflex.cmd builds this program.
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Act=EveOS.Blueprint.Act;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Module=EveOS.Blueprint.Module;
using Rule=EveOS.Blueprint.Rule;
using View=EveOS.BlueprintSight.View;

namespace EveOS
{
    static class ReflexShowProgram
    {
        const int Refused=3,PatienceMs=300000;
        const string Word="SHOW";
        static int Usage(){
            Console.Error.WriteLine(@"Show-Reflex.cmd --ship <паспорт> --blueprint <чертёж> [--check]
Имя без пути ищется в .local\ships\<имя>.json и .local\blueprints\<имя>.json
--check  проверить чертёж, клавиши и свободен ли ввод. Ничего не нажимает");
            return 2;
        }
        static string Local(string file,string folder){
            return Regex.IsMatch(file,@"\A[A-Za-z0-9\-]+\z")?Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",".local",folder,file+".json")):file;
        }
        static int No(string why){Console.Error.WriteLine("ПОКАЗ НЕ НАЧАТ. "+why);return Refused;}
        // Null when nobody else holds the input. Opens the file, never marks it.
        static string Busy(){
            try{using(var h=new InputHost(false,true))return h.RecoveryRequired?"input_host_locked":null;}
            catch(IOException){return "input_host_busy";}
        }
        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            bool check=false;
            string shipFile=null,planFile=null;
            for(int i=0;i<args.Length;i++){
                if(args[i]=="--check")check=true;
                else if(args[i]=="--ship" && i+1<args.Length)shipFile=args[++i];
                else if(args[i]=="--blueprint" && i+1<args.Length)planFile=args[++i];
                else return Usage();
            }
            if(shipFile==null || planFile==null)return Usage();
            ShipPassport ship;
            Blueprint b;
            KeyBindings keys;
            try{ship=ShipPassport.Parse(File.ReadAllText(Local(shipFile,"ships")));}
            catch(Exception e){return No("Паспорт не принят: "+e.Message);}
            try{b=Blueprint.Parse(File.ReadAllText(Local(planFile,"blueprints")));}
            catch(Blueprint.FormatError e){return No("Чертёж не принят. "+BlueprintWords.Refuse(e.Refusal));}
            catch(Exception e){return No("Чертёж не прочитан: "+e.Message);}
            var no=BlueprintCheck.Refusals(b,ship);
            if(no.Length>0)return No("Чертёж не принят:\r\n"+String.Join("\r\n",no.Select(x=>"- "+BlueprintWords.Refuse(x))));
            if(b.Ambush!=null)return No("Чертёж ставит засаду (ambush), а в показе рефлекс цели не захватывает. Засада открыта только в режиме «Бой с рефлексом».");
            if(BlueprintFlight.Danger(b).Length==0)return No("В чертеже нет сообщения о щите, а по нему показ останавливается.");
            try{keys=PilotChannel.ProfileKeys(PilotProfile.Load());}
            catch(Exception e){return No("Раскладка клавиш не прочитана: "+e.Message);}
            string wrong=BlueprintFlight.Keys(b,ship,keys);
            if(wrong!=null)return No("Клавиши не сходятся, "+wrong+".");
            if(!HugePanelReader.Ready)return No("Нет локальных эталонов чтения экрана.");
            foreach(string line in BlueprintWords.Tell(b,ship))Console.WriteLine(line);
            Console.WriteLine();
            string busy=Busy();
            if(busy!=null)return No(BlueprintWords.Capital(ShowWords.End(busy))+"."+(busy=="input_host_locked"?" "+ShowWords.Locked:""));
            if(check){Console.WriteLine("Готово к показу. Окно игры не запрашивалось, ничего не нажато.");return 0;}
            // On the bench only, until the operator decides about a group (#124).
            if(b.Group)return No("Чертёж для группы врагов, а показ против группы в игре ещё не разрешён. Нужен чертёж, где max_enemies нет или он равен 1.");
            // Only a person at the console starts it, never a pipe.
            if(Console.IsInputRedirected)return No("Слово набирает только человек в окне программы.");
            Console.WriteLine("Рефлекс минуту будет сам нажимать клавиши и мышь в EVE. Остановится сразу, если двинуть мышь, нажать её кнопку или Esc, либо уйти из окна игры.");
            Console.Write("Чтобы разрешить, набери "+Word+" и нажми Enter: ");
            if(!String.Equals((Console.ReadLine()??"").Trim(),Word,StringComparison.OrdinalIgnoreCase))return No("Слово не набрано.");
            return Show(b,ship,keys);
        }
        static int Show(Blueprint b,ShipPassport ship,KeyBindings keys){
            ChaseSight.Warm();
            string folder=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",".local","chase","show-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            string end;
            BlueprintFlight show;
            using(var files=new ChaseWriter(folder,true))
            using(var owner=InputAuthority.Desktop(true)){
                owner.Marker=line=>files.Line(new {type="control",utc=ChaseWriter.Stamp(DateTime.UtcNow),line});
                var allowed=new HashSet<string>{"screenshot","click","hover","press_key"};
                var eyes=new EveWindow(0){PanicChord=true};
                int turn=0;
                show=new BlueprintFlight(b,ship,eyes,owner,()=>{
                    var c=owner.GrantFlight("show","turn-"+ ++turn,eyes.SelectedPid,keys,allowed.Contains);
                    c.ShowOpen=true;
                    return c;
                },files,Console.WriteLine,BlueprintFlight.Tones);
                Console.CancelKeyPress+=(s,e)=>{e.Cancel=true;show.Halt("ctrl_c");};
                Console.WriteLine("Перейди в окно EVE. "+(b.Group?"Врагов в Overview не больше "+b.MaxEnemies+", цели захвачены заранее, одна активна.":"Нужен один враг, он захвачен и активен.")+" Оставь мышь на пустом космосе и не трогай.");
                try{end=show.Run(PatienceMs);}
                catch(Exception e){
                    owner.Pause();
                    files.Line(new {type="error",error=e.ToString()});
                    Console.Error.WriteLine("Ошибка, ввод отпущен: "+e.GetBaseException().Message);
                    end="program_error";
                    show.Report.End(end,0,owner.Mode==ControlMode.Locked);
                }
            }
            string text=show.Report.Text();
            File.WriteAllText(Path.Combine(folder,"report.txt"),text,new UTF8Encoding(true));
            Console.WriteLine();
            Console.WriteLine(text);
            Console.WriteLine("Отчёт и кадры: "+folder);
            return end=="time_over" || end=="target_lost"?0:1;
        }
    }
}
