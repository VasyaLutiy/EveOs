using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace EveOS.Starter
{
    // A reference to a particular local EXE, independent of the current Git checkout and trial PR.
    internal sealed class PilotVersion
    {
        internal readonly string Title,Details;
        internal readonly bool Verified;

        PilotVersion(string title,string details,bool verified=false)
        {
            Title=title;Details=details;Verified=verified;
        }

        internal static PilotVersion Read(string root)
        {
            string exe=Path.Combine(root,@"bin\EveOS.DirectPilot.Profile.v4.exe");
            string retry="Нажмите «Обновить из dev», чтобы собрать и проверить версию.\n"+exe;
            try {
                if(!File.Exists(exe))return new PilotVersion("DirectPilot не собран",retry);
                if(!File.Exists(exe+".build"))return new PilotVersion("DirectPilot · версия неизвестна",retry);
                var data=File.ReadAllLines(exe+".build");
                if(data.Length!=4 || !Regex.IsMatch(data[0],"^[0-9a-f]{40}$") ||
                   !Regex.IsMatch(data[1],"^[0-9a-f]{40}$") || !Regex.IsMatch(data[2],"^(-|[0-9]{1,10})$"))
                    return new PilotVersion("DirectPilot · нет данных о сборке",retry);
                string hash;
                using(var sha=SHA256.Create())
                using(var file=File.OpenRead(exe))
                    hash=BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
                if(data[3]!=hash)return new PilotVersion("DirectPilot · файл изменён",retry);
                var code=data[2]=="-"?data[1].Substring(0,7):"PR #"+data[2];
                return new PilotVersion("✓ dev "+data[0].Substring(0,7)+"  ·  код "+code,
                    "DirectPilot · файл проверен по SHA-256\nСборка dev "+data[0]+
                    "\nПоследнее изменение src или build-pilot.cmd\n"+data[1]+" · "+code+
                    "\n"+exe+"\nSHA-256 "+hash,true);
            } catch(Exception e) {
                return new PilotVersion("DirectPilot · ошибка проверки",e.Message+"\n"+retry);
            }
        }
    }
}
