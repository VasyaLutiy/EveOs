using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace EveOS.Starter
{
    // The engineer pins a reviewed commit. Delivery never checks out a branch,
    // downloads code, copies an existing pilot EXE or writes to a running release.
    internal sealed class FlightTest
    {
        readonly string root,store,pin;
        internal readonly string Number,Commit;
        internal string Title {get{return "PR #"+Number+"  ·  "+Commit.Substring(0,7);}}
        string Receipt {get{return Path.Combine(store,"ready.txt");}}
        const string Lab=@"arcs\architecture-2\a2-08\ar-00\";
        internal static readonly string[] Servers={"eveos_mouse","eveos_shadow","eveos_skills","eveos_navigator"};
        internal readonly string[] Components=new string[4];
        internal string Folder {get; private set;}

        internal static FlightTest Read(string root)
        {
            var path=Path.Combine(root,@".local\flight-test\candidate.txt");
            if(!File.Exists(path))return null;
            return new FlightTest(root,path,File.ReadAllText(path).Trim());
        }
        FlightTest(string root,string path,string pin)
        {
            if(!Regex.IsMatch(pin,@"\A[1-9][0-9]{0,9} [a-f0-9]{40}\z"))
                throw new InvalidDataException("Повреждены данные подготовленного PR.");
            this.root=root;store=Path.GetDirectoryName(path);this.pin=pin;
            Number=pin.Split(' ')[0];Commit=pin.Split(' ')[1];
        }
        internal bool Prepared {
            get {
                if(!File.Exists(Receipt))return false;
                return File.ReadLines(Receipt).FirstOrDefault()==pin;
            }
        }
        void RequireCurrent()
        {
            var now=Read(root);
            if(now==null || now.pin!=pin)throw new InvalidOperationException("Версия PR изменилась. Обновите карточку.");
        }

        static void Run(ProcessStartInfo info,Action<string> log)
        {
            int code=Starter.ExecuteProcess(info,log);
            if(code!=0)throw new InvalidOperationException("Ошибка подготовки PR. Код "+code+". См. вывод.");
        }
        static void CopyFile(string from,string to,string relative)
        {
            var dest=Path.Combine(to,relative);
            if(File.Exists(dest))return;
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Copy(Path.Combine(from,relative),dest);
        }
        void References(string dest)
        {
            // Local calibration data is intentionally absent from the public tree.
            foreach(string sub in new[]{@"assets\combat\digits",@"assets\combat\templates",
                    Lab+@"huge-hud\samples",Lab+@"huge-hud\samples\motion"}){
                foreach(string path in Directory.GetFiles(Path.Combine(root,sub))){
                    if(Regex.IsMatch(path,@"\.(png|jpg)$",RegexOptions.IgnoreCase))
                        CopyFile(root,dest,Path.Combine(sub,Path.GetFileName(path)));
                }
            }
            CopyFile(root,dest,Lab+@"huge-hud\direct\after.png");
            string csv=Lab+@"radial-ocr\rows.csv";
            CopyFile(root,dest,csv);
            foreach(string line in File.ReadLines(Path.Combine(dest,csv)).Skip(1)){
                string image=line.Split(',')[1];
                if(!Regex.IsMatch(image,@"\Aarcs/(?:[a-zA-Z0-9_-]+/)+[a-zA-Z0-9_-]+\.(png|jpg)\z"))
                    throw new InvalidDataException("Неверный путь к эталону Overview.");
                CopyFile(root,dest,image);
            }
            foreach(string file in new[]{@"best\eng.traineddata",@"package\lib\net48\Tesseract.dll",
                                        @"package\x64\leptonica-1.82.0.dll",@"package\x64\tesseract50.dll"})
                CopyFile(root,dest,@"bin\motion-ocr\"+file);
        }
        void Build(string dest,Action<string> log)
        {
            var git=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Git\cmd\git.exe");
            string zip=dest+".zip";
            var info=new ProcessStartInfo(File.Exists(git)?git:"git.exe",
                "archive --format=zip --output=\""+zip+"\" "+Commit){
                WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            log("Исходники "+Title);
            try{Run(info,log);ZipFile.ExtractToDirectory(zip,dest);}
            finally{if(File.Exists(zip))File.Delete(zip);}
            References(dest);
            var catalog=Catalog.Get();
            foreach(string name in new[]{"build-pilot","build-navigator","Run-Senior"}){
                var r=catalog.Single(x=>x.Name==name);
                var mode=name=="Run-Senior"?r.Options.Single(x=>x.Args=="--build-skills"):r.Options.First();
                if(mode.Terminal)throw new InvalidOperationException("Требуется команда сборки.");
                log(r.Command(mode,false));
                Run(Starter.StartInfo(r,mode,false,dest),log);
            }
        }
        // Bind every delivered file to the receipt, including launch scripts and profiles.
        static string[] Manifest(string dir)
        {
            using(var hash=SHA256.Create()){
                return Directory.GetFiles(dir,"*",SearchOption.AllDirectories)
                    .OrderBy(x=>x,StringComparer.Ordinal).Select(path=>{
                        using(var input=File.OpenRead(path))
                            return Convert.ToBase64String(hash.ComputeHash(input))+" "+path.Substring(dir.Length+1);
                    }).ToArray();
            }
        }
        static void Compare(string[] expected,string[] actual)
        {
            if(!expected.SequenceEqual(actual))
                throw new InvalidDataException("Состав или содержимое сборки изменилось. Доставьте PR заново.");
        }
        void Check(string dir,Action<string> log)
        {
            var bin=Path.Combine(dir,"bin");
            var programs=new[]{"EveOS.DirectPilot.*.exe","EveOS.HugeShadow.*.exe","EveOS.Skills-*.exe","EveOS.Navigator.exe"};
            for(int i=0;i<programs.Length;i++){
                var paths=Directory.GetFiles(bin,programs[i],SearchOption.AllDirectories);
                if(paths.Length!=1)throw new InvalidDataException(Servers[i]+" отсутствует или найдены разные версии.");
                Components[i]=paths[0];
            }
            var pilot=Catalog.Get().Single(x=>x.Name=="Start-Astra-Mouse");
            var lines=new List<string>();
            var check=Starter.StartInfo(pilot,pilot.Options.Single(m=>m.Args=="--debug"),true,dir);
            int code=Starter.ExecuteProcess(check,line=>{lock(lines)lines.Add(line.Trim());});
            if(code!=0 || !lines.Any(l=>l.StartsWith("PASS EveOS capture MCP --pilot-capture.") && l.Contains("combat_shadow_async"))){
                foreach(var line in lines.Skip(Math.Max(0,lines.Count-6)))log(line);
                throw new InvalidDataException("Проверка MCP пилота и Shadow не пройдена.");
            }
            for(int i=0;i<Servers.Length;i++){
                int start=lines.IndexOf(Servers[i]);
                string command=start<0?null:lines.Skip(start+1).TakeWhile(l=>!l.StartsWith("eveos_"))
                    .FirstOrDefault(l=>l.StartsWith("command: "));
                if(!String.Equals(command,"command: "+Components[i],StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Путь MCP не совпадает со сборкой PR · "+Servers[i]);
                log("OK  "+Components[i]);
            }
        }
        internal void Prepare(bool deliver,Action<string> log)
        {
            Folder=null;
            using(File.Open(Path.Combine(store,"busy.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
                RequireCurrent();
                string id,dir;
                string[] files;
                if(deliver){
                    // Invalidate the pointer before building. A failed build cannot
                    // silently send the operator to an earlier binary.
                    if(File.Exists(Receipt))File.Delete(Receipt);
                    id=Guid.NewGuid().ToString("N").Substring(0,12);
                    dir=Path.Combine(store,id);
                    if(Directory.Exists(dir))throw new IOException("Каталог сборки уже существует.");
                    Build(dir,log);
                    files=Manifest(dir);
                }else{
                    if(!Prepared)throw new InvalidOperationException("Сначала доставьте выбранную версию.");
                    string[] lines=File.ReadAllLines(Receipt);
                    if(lines.Length<3 || lines[0]!=pin)throw new InvalidDataException("Нет описи файлов для этого PR.");
                    id=lines[1];
                    if(!Regex.IsMatch(id,@"\A[a-f0-9]{12}\z"))throw new InvalidDataException("Ошибка каталога PR.");
                    dir=Path.Combine(store,id);
                    files=lines.Skip(2).ToArray();
                    Compare(files,Manifest(dir));
                }
                Check(dir,log);
                Compare(files,Manifest(dir));
                RequireCurrent();
                if(deliver){
                    string tmp=dir+".tmp";
                    File.WriteAllLines(tmp,new[]{pin,id}.Concat(files));
                    File.Move(tmp,Receipt);
                }
                Folder=dir;
                log("Версия подтверждена  ·  "+Title);
            }
        }
    }
}
