using System;
using System.IO;
using System.Text.RegularExpressions;

namespace EveOS
{
    static class LogFiles
    {
        internal static readonly Regex Segment=new Regex(@"^eveos-[0-9]{8}T[0-9]{9}Z-([a-f0-9]{32})-[0-9]{6}\.jsonl$",
            RegexOptions.CultureInvariant);
        internal static string DirectoryPath
        {
            get
            {
                string root=Environment.GetEnvironmentVariable("LOCALAPPDATA");
                if (String.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root))
                    root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(root,"EveOS","Logs");
            }
        }
    }
}
