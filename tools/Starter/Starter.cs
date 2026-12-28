using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace EveOS.Starter
{
    internal sealed class Group
    {
        public string Id { get; private set; }
        public string Symbol { get; private set; }
        public string Title { get; private set; }
        internal Group(string id,string symbol,string title) { Id=id; Symbol=symbol; Title=title; }
    }

    internal sealed class Starter
    {
        static readonly string Root=AppDomain.CurrentDomain.BaseDirectory;
        readonly Runner[] all=Catalog.Get();
        readonly Group[] groups={
            new Group("pilot","\uE709","Пилот"), new Group("flight","\uE774","Службы"),
            new Group("observe","\uE7B3","Наблюдение"), new Group("lab","\uE9D9","Стенды"),
            new Group("build","\uE90F","Сборка"), new Group("tests","\uE9D5","Тесты"),
            new Group("engineering","\uE943","Инженер"), new Group("research","\uE9F9","Исследования")
        };
        readonly Window window;
        readonly ListBox nav, list, choices;
        readonly TextBox search, output;
        readonly Button launch, check;
        readonly HashSet<string> running=new HashSet<string>();
        bool backgroundBusy;
        bool updating;
        Runner Current { get { return list.SelectedItem as Runner; } }
        Choice Mode { get { return choices.SelectedItem as Choice; } }
        T UI<T>(string name) where T:FrameworkElement
        {
            var element=window.FindName(name) as T;
            if(element==null)throw new InvalidOperationException("Не найден элемент "+name);
            return element;
        }
        TextBlock Label(string name) {return UI<TextBlock>(name);}
        Button ButtonByName(string name) {return UI<Button>(name);}
        static Visibility Show(bool value) {return value?Visibility.Visible:Visibility.Collapsed;}
        Starter()
        {
            using(var xaml=Assembly.GetExecutingAssembly().GetManifestResourceStream("Starter.xaml"))
                window=(Window)XamlReader.Load(xaml);
            var space=SystemParameters.WorkArea;
            window.Width=Math.Min(window.Width,space.Width-24);
            window.Height=Math.Min(window.Height,space.Height-24);
            nav=UI<ListBox>("Groups"); list=UI<ListBox>("Runners"); choices=UI<ListBox>("Modes");
            search=UI<TextBox>("Search"); output=UI<TextBox>("Output");
            launch=ButtonByName("Launch"); check=ButtonByName("Check");
            nav.ItemsSource=groups;
            nav.SelectionChanged+=delegate {
                if(nav.SelectedIndex<0)return;
                if(search.Text.Length>0)search.Clear(); else RefreshList();
            };
            nav.PreviewMouseLeftButtonDown+=delegate {if(search.Text.Length>0)search.Clear();};
            search.TextChanged+=delegate {RefreshList();};
            list.SelectionChanged+=delegate {
                Runner r=Current;
                UI<Grid>("Detail").Visibility=Show(r!=null);
                if(r==null)return;
                Label("Title").Text=r.Title;
                Label("Note").Text=r.Note;
                Label("Title").ToolTip=r.Note;
                choices.ItemsSource=r.Options;
                choices.SelectedIndex=0;
                choices.ScrollIntoView(choices.SelectedItem);
            };
            choices.SelectionChanged+=delegate {RefreshActions();};
            window.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){search.Focus();search.SelectAll();e.Handled=true;}
                else if(e.Key==Key.Escape && search.Text.Length>0){search.Clear();e.Handled=true;}
            };
            ButtonByName("Clear").Click+=delegate {search.Clear();search.Focus();};
            ButtonByName("Copy").Click+=delegate {
                try {Clipboard.SetText(Label("Command").Text);Status("Команда скопирована",false);}
                catch(Exception ex){Status(ex.Message,true);}
            };
            ButtonByName("Folder").Click+=delegate {OpenDirectory(Root);};
            ButtonByName("Logs").Click+=delegate {
                OpenDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EveOS","Logs"));
            };
            ButtonByName("Toggle").Click+=delegate {Expand(output.Visibility!=Visibility.Visible);};
            ButtonByName("ToBuild").Click+=delegate {SelectRunner("build-pilot");};
            ButtonByName("ToErrors").Click+=delegate {SelectRunner("Diagnostics");};
            ButtonByName("ToShadow").Click+=delegate {SelectRunner("Start-Combat-Shadow");};
            window.SizeChanged+=delegate {FitOutput();};
            ButtonByName("UpdateDev").Click+=delegate {Execute(false,true);};
            window.Activated+=delegate {RefreshActions();};
            window.Closing+=(s,e)=>{
                if(updating){e.Cancel=true;Status("Дождитесь завершения обновления dev",false);}
            };
            launch.Click+=delegate {Execute(false);};
            check.Click+=delegate {Execute(true);};
            nav.SelectedIndex=0;
            if(!Directory.Exists(Path.Combine(Root,"cmd_runners")))Status("Помести Starter рядом с папкой cmd_runners",true);
        }

        void OpenDirectory(string path)
        {
            try {
                if(!Directory.Exists(path)){Status("Папка пока не создана  ·  "+path,true);return;}
                Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
            } catch(Exception ex){Status(ex.Message,true);}
        }

        void SelectRunner(string name)
        {
            var item=all.Single(r=>r.Name==name);
            nav.SelectedItem=groups.Single(g=>g.Id==item.Group);
            list.SelectedItem=item;list.ScrollIntoView(item);
        }
        void RefreshList()
        {
            string q=search.Text.Trim();
            var group=nav.SelectedItem as Group;
            if(group==null)return;
            UI<StackPanel>("Quick").Visibility=Show(group.Id=="pilot" && q=="");
            ButtonByName("UpdateDev").Visibility=Show(group.Id=="pilot" && q=="");
            Label("Hint").Visibility=Show(search.Text.Length==0);
            ButtonByName("Clear").Visibility=Show(search.Text.Length>0);
            Label("Heading").Text=q==""?group.Title:"Поиск";
            var found=all.Where(r=>q==""?r.Group==group.Id:
                (r.Title+" "+r.Name+".cmd "+String.Join(" ",r.Options.Select(m=>m.Title+" "+m.Args)))
                    .IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            Label("Count").Text=found.Length.ToString();
            Label("Empty").Visibility=Show(found.Length==0);
            list.ItemsSource=found;
            if(found.Length!=0) {
                list.SelectedIndex=0; list.ScrollIntoView(list.SelectedItem);
                if(q!="") {
                    var hit=Current.Options.FirstOrDefault(m=>(m.Title+" "+m.Args).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0);
                    if(hit!=null){choices.SelectedItem=hit;choices.ScrollIntoView(hit);}
                }
            }
        }
        void ShowVersion(Runner r,bool log)
        {
            if(r.Name!="Start-Astra-Mouse" && r.Name!="Resume-Astra-Mouse")return;
            var version=PilotVersion.Read(Root);
            var label=Label("Mode");
            label.Text=version.Title;
            label.ToolTip=version.Details;
            label.Foreground=version.Verified?(Brush)window.Resources["Mint"]:Brushes.Wheat;
            if(log)Log("DirectPilot  ·  "+version.Title);
        }
        void RefreshActions()
        {
            ButtonByName("UpdateDev").IsEnabled=!backgroundBusy && running.Count==0;
            var r=Current; var mode=Mode;
            if(r==null || mode==null)return;
            bool exists=File.Exists(Path.Combine(Root,r.Script));
            bool ready=exists && !running.Contains(r.Script) && !backgroundBusy;
            Label("Mode").Text=!exists?"ФАЙЛ НЕ НАЙДЕН":mode.Terminal?"ОТДЕЛЬНЫЙ ТЕРМИНАЛ":"ВЫВОД В STARTER";
            Label("Mode").Foreground=(Brush)window.Resources["Mint"];
            Label("Mode").ToolTip=null;
            if(exists)ShowVersion(r,false);
            Label("Action").Text=running.Contains(r.Script)?"Выполняется…":mode.Action;
            Label("Command").Text=r.Command(mode,false);
            launch.IsEnabled=ready;
            check.Visibility=Show(mode.Check!=null);
            check.IsEnabled=ready && mode.Check!=null;
            check.ToolTip=mode.Check==null?null:r.Command(mode,true);
        }
        void FitOutput(){
            output.Height=Math.Max(62,Math.Min(145,window.ActualHeight-620));
            Label("Note").Visibility=Show(output.Visibility!=Visibility.Visible || window.ActualHeight>=755);
        }
        void Expand(bool value)
        {
            output.Visibility=Show(value);FitOutput();
            Label("Chevron").Text=value?"\uE70D":"\uE70E";
            if(value)output.ScrollToEnd();
        }
        void Status(string message,bool error)
        {
            Label("Status").Text=message;Label("Status").ToolTip=message;
            UI<System.Windows.Shapes.Ellipse>("Dot").Fill=error?Brushes.LightSalmon:(Brush)window.Resources["Mint"];
        }
        void Log(string text)
        {
            if(String.IsNullOrEmpty(text))return;
            if(output.Text.Length>90000)output.Text=output.Text.Substring(output.Text.Length-65000);
            output.AppendText(text+Environment.NewLine);output.ScrollToEnd();
        }

        // A relative, validated command avoids interpolating the installation path into cmd.exe.
        static ProcessStartInfo StartInfo(Runner r,Choice option,bool verify)
        {
            var command=r.Command(option,verify);
            bool terminal=option.Terminal && !verify;
            string report=Path.Combine(Path.GetTempPath(),"eveos-starter-"+Guid.NewGuid().ToString("N")+".code");
            var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe")){
                WorkingDirectory=Root,UseShellExecute=false,CreateNoWindow=!terminal,
                Arguments="/d /v:off /s /c \""+(terminal?@"tools\Starter\Terminal.cmd ":"chcp 65001 >nul 2>&1 & ")+command+"\"",
                RedirectStandardInput=!terminal,RedirectStandardOutput=!terminal,RedirectStandardError=!terminal
            };
            // Only the engineering wrappers set a thread id. A caller's shell must not change pilot mode.
            info.EnvironmentVariables.Remove("EVEOS_THREAD");
            info.EnvironmentVariables.Remove("EVEOS_ROOT");
            info.EnvironmentVariables.Remove("EVEOS_STARTER_RESULT");
            if(terminal)info.EnvironmentVariables["EVEOS_STARTER_RESULT"]=report;
            if(!terminal){info.StandardOutputEncoding=Encoding.UTF8;info.StandardErrorEncoding=Encoding.UTF8;}
            return info;
        }
        // A refused scenario keeps its window. Its code arrives here before the window is closed.
        static int? Refused(string report)
        {
            int code;
            try { return report!=null && File.Exists(report) && int.TryParse(File.ReadAllText(report).Trim(),out code)?code:(int?)null; }
            catch(IOException) { return null; }
        }
        // 0xC000013A: the operator closed the window or pressed Ctrl+C. The scenario itself gave no code.
        const int WindowClosed=-1073741510;
        internal static string Hint(Runner r,int code,bool terminal)
        {
            if(code==0)return "";
            if(code==WindowClosed)return "Окно закрыто вручную.";
            if(!terminal)return "Причина в выводе ниже.";
            if(r!=null && r.Name=="Run-Flight") {
                if(code==3)return "Служба Flight уже запущена. Найди её окно.";
                return "Причина в окне терминала. Если там desktop_locked, осмотри игру и выбери «Снять блокировку после осмотра».";
            }
            return "Причина в окне терминала.";
        }
        static int ExecuteProcess(ProcessStartInfo info,Action<string> write,Action<int> refused=null)
        {
            string report=info.EnvironmentVariables["EVEOS_STARTER_RESULT"];
            try { return ExecuteProcess(info,write,refused,report); }
            finally { if(report!=null)try { File.Delete(report); } catch(IOException) {} }
        }
        static int ExecuteProcess(ProcessStartInfo info,Action<string> write,Action<int> refused,string report)
        {
            using(var proc=new Process{StartInfo=info}) {
                if(info.RedirectStandardOutput) {
                    DataReceivedEventHandler sink=(s,e)=>{ if(e.Data!=null)write(e.Data); };
                    proc.OutputDataReceived+=sink;proc.ErrorDataReceived+=sink;
                }
                if(!proc.Start())throw new InvalidOperationException("Процесс не запустился");
                if(info.RedirectStandardOutput) {
                    proc.StandardInput.Close();
                    proc.BeginOutputReadLine();proc.BeginErrorReadLine();
                }
                int? early=null;
                if(report!=null)
                    while(!proc.WaitForExit(300))
                        if(early==null && (early=Refused(report))!=null && refused!=null)refused(early.Value);
                proc.WaitForExit();
                return early??Refused(report)??proc.ExitCode;
            }
        }
        void Report(string name,Runner r,int code,bool terminal)
        {
            string hint=Hint(r,code,terminal);
            string result=name+"  ·  "+(code==0?"завершено":"код выхода "+code+(hint==""?"":"  ·  "+hint));
            Log(result);Status(result,code!=0);
            if(code!=0)Expand(true);
        }
        async void Execute(bool verify,bool update=false)
        {
            Runner r=Current; Choice mode=Mode;
            if(backgroundBusy || (update ? running.Count!=0 : r==null || mode==null || running.Contains(r.Script)))return;
            bool terminal=!update && mode.Terminal && !verify;
            string name=update?"Обновление из dev":r.Title+(verify?"  ·  проверка":"");
            if(!update)running.Add(r.Script);
            updating=update; backgroundBusy=!terminal;
            try {
                if(!update && !File.Exists(Path.Combine(Root,r.Script)))throw new FileNotFoundException("Не найден "+r.Script);
                var info=update?Catalog.UpdateDev(Root):StartInfo(r,mode,verify);
                RefreshActions();
                Log(DateTime.Now.ToString("HH:mm:ss")+"   "+(update?name:r.Command(mode,verify)));
                if(!update)ShowVersion(r,true);
                if(!terminal)Expand(true);
                Status(name+(terminal?"  ·  отдельный терминал":"  ·  выполняется…"),false);
                var dispatcher=window.Dispatcher;
                bool shown=false;
                int code=await Task.Run(()=>ExecuteProcess(info,line=>{
                    if(!dispatcher.HasShutdownStarted)dispatcher.BeginInvoke(new Action(()=>Log(line)));
                },refusal=>{
                    if(!dispatcher.HasShutdownStarted)dispatcher.BeginInvoke(new Action(()=>Report(name,r,refusal,terminal)));
                    shown=true;
                }));
                if(!shown)Report(name,update?null:r,code,terminal);
            } catch(Exception ex){Status(ex.Message,true);Log(ex.Message);Expand(true);}
            finally {
                if(!terminal)backgroundBusy=false;
                if(update)updating=false;else running.Remove(r.Script);
                RefreshActions();
            }
        }

        void Validate()
        {
            if(!ButtonByName("UpdateDev").IsEnabled || !Catalog.UpdateDev(Root).CreateNoWindow)
                throw new InvalidDataException("Обновление dev");
            var files=Directory.GetFiles(Path.Combine(Root,"cmd_runners"),"*.cmd",SearchOption.AllDirectories)
                .Select(x=>x.Substring(Root.Length)).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            if(!all.Select(x=>x.Script).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(files))
                throw new InvalidDataException("Состав cmd_runners отличается от каталога Starter.");
            foreach(var g in groups) {
                nav.SelectedItem=g;
                if(list.Items.Count==0)throw new InvalidDataException(g.Title);
                foreach(Runner item in list.Items) {
                    list.SelectedItem=item;
                    foreach(var mode in item.Options) {
                        choices.SelectedItem=mode;
                        if(item.Group=="pilot" && Label("Mode").Text!=PilotVersion.Read(Root).Title)
                            throw new InvalidDataException("Версия DirectPilot: "+item.Name);
                        if(!launch.IsEnabled || Label("Command").Text!=item.Command(mode,false) ||
                           check.IsEnabled!=(mode.Check!=null))throw new InvalidDataException(item.Script);
                        var start=StartInfo(item,mode,false);
                        if(mode.Terminal!=start.Arguments.Contains(@"tools\Starter\Terminal.cmd .\cmd_runners\"))
                            throw new InvalidDataException("Окно терминала: "+item.Script);
                        if(mode.Check!=null && !StartInfo(item,mode,true).CreateNoWindow)throw new InvalidDataException("check");
                    }
                }
            }
            if(!File.Exists(Path.Combine(Root,@"tools\Starter\Terminal.cmd")))throw new InvalidDataException("Terminal.cmd");
            var recover=all.Single(x=>x.Name=="Run-Flight").Options.Single(x=>x.Args=="--recover");
            if(!recover.Terminal || recover.Check!=null)throw new InvalidDataException("Снятие блокировки");
            search.Text="--reflex-Combat15";
            if(Current==null || Current.Name!="Resume-Astra-Mouse" || !Mode.Args.Contains("--reflex-Combat15"))
                throw new InvalidDataException("Поиск режима");
            search.Text="x & echo unsafe";
            if(Current!=null)throw new InvalidDataException("Фильтр");
            nav.SelectedIndex=0;search.Clear();
            Console.WriteLine("PASS {0} launchers, {1} modes, {2} checks",all.Length,all.Sum(x=>x.Options.Length),
                all.Sum(x=>x.Options.Count(m=>m.Check!=null)));
        }

        // Exercise the same hidden process path as the Check button. No chat or EVE window.
        void Smoke()
        {
            foreach(string script in new[]{"Start-Astra-Mouse","Resume-Astra-Mouse","Start-Combat-Shadow","Start-HUD-Recorder"}) {
                SelectRunner(script);
                var info=StartInfo(Current,Mode,true);
                var buffer=new StringBuilder();
                int code=ExecuteProcess(info,line=>{lock(buffer)buffer.AppendLine(line);});
                string expected=Current.Group=="pilot"?"eveos_mouse":script=="Start-HUD-Recorder"?"capture-only":"";
                if(code!=0 || buffer.Length==0 || !buffer.ToString().Contains(expected))
                    throw new InvalidOperationException(script+" check failed ("+code+"): "+buffer);
                Console.WriteLine("PASS "+Current.Command(Mode,true));
            }
            // The terminal path without a visible window. Every command here only checks or refuses.
            foreach(var row in new[]{
                Tuple.Create("Start-Astra-Mouse",new Choice("","--debug check",null,true,""),0),
                Tuple.Create("Start-Astra-Mouse",new Choice("","--unknown",null,true,""),2),
                Tuple.Create("Resume-Astra-Mouse",new Choice("","--fresh --unknown",null,true,""),2),
                // The fight by a blueprint never mixes with the old trials.
                Tuple.Create("Resume-Astra-Mouse",new Choice("","--fresh --debug --blueprint --reflex-Combat15",null,true,""),2),
                Tuple.Create("Run-Flight",new Choice("","--unknown",null,true,""),2)}) {
                var source=all.Single(x=>x.Name==row.Item1);
                var item=new Runner(source.Group,source.Name,"","",row.Item2);
                var info=StartInfo(item,row.Item2,false);
                info.CreateNoWindow=true;
                info.RedirectStandardInput=info.RedirectStandardOutput=info.RedirectStandardError=true;
                info.StandardOutputEncoding=info.StandardErrorEncoding=Encoding.UTF8;
                var buffer=new StringBuilder();
                int code=ExecuteProcess(info,line=>{lock(buffer)buffer.AppendLine(line);});
                bool kept=buffer.ToString().Contains("Сценарий остановился, код "+code+".");
                if(code!=row.Item3 || kept!=(code!=0) || (code==0)!=(Hint(item,code,true)==""))
                    throw new InvalidOperationException("Terminal "+row.Item1+" ("+code+"): "+buffer);
                Console.WriteLine("PASS terminal "+item.Command(row.Item2,false)+" / code "+code+(kept?" / window kept":" / window closed"));
            }
        }
        // Render the actual control tree without opening a window or starting a runner.
        void Preview(string filename,bool compact)
        {
            if(compact){list.SelectedIndex=1;Expand(true);}
            else FitOutput();
            var view=UI<Grid>("Surface");
            var size=compact ? new Size(926,580) : new Size(1074,696);
            window.Content=null;
            view.Resources.MergedDictionaries.Add(window.Resources);
            view.Measure(size);view.Arrange(new Rect(size));view.UpdateLayout();
            var bitmap=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var outputFile=File.Create(Path.Combine(Root,"bin",filename)))encoder.Save(outputFile);
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try {
                var app=new Application();
                var ui=new Starter();
                if(args.Length==0)return app.Run(ui.window);
                if(args.Length!=1)return 2;
                ui.Validate();
                if(args[0]=="--preview" || args[0]=="--compact"){
                    bool compact=args[0]=="--compact";
                    ui.Preview(compact?"Starter-compact.png":"Starter-preview.png",compact);
                }else if(args[0]=="--smoke")ui.Smoke();
                else if(args[0]!="--check")return 2;
                return 0;
            } catch(Exception e){
                if(args.Length==0)MessageBox.Show(e.GetBaseException().Message,"EveOS Starter",MessageBoxButton.OK,MessageBoxImage.Error);
                else Console.Error.WriteLine(e.ToString());
                return 1;
            }
        }
    }
}
