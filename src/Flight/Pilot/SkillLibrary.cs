using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Collections.Generic;

namespace EveOS
{
    // Only <root>/<name>/SKILL.md selects the next version. The cache is addressed
    // by content, never by a "current" pointer. A running turn holds its selection.
    sealed class SkillLibrary
    {
        internal static readonly string Root=Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory,"..","pilot","skills"));
        internal readonly string Folder;
        readonly string cache;
        readonly Dictionary<string,string> selected=new Dictionary<string,string>();
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        internal SkillLibrary(string folder)
        {
            Folder=Path.GetFullPath(folder);
            cache=Path.Combine(String.Equals(Folder,Root,StringComparison.OrdinalIgnoreCase)
                ?AppDomain.CurrentDomain.BaseDirectory:Path.GetDirectoryName(Folder),"skill-revisions");
        }
        internal static bool ValidName(string name)
        {
            return name!=null && name.Length<=64 && Regex.IsMatch(name,@"\Aeve-[a-z0-9]+(?:-[a-z0-9]+)*\z");
        }
        static void Require(bool ok,string reason)
        {
            if(!ok)throw new InvalidDataException(reason);
        }
        static string DirectoryAt(string path,bool create)
        {
            if(create)Directory.CreateDirectory(path);
            Require((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))==
                FileAttributes.Directory,"unsafe_directory");
            return path;
        }
        internal static string Digest(byte[] data)
        {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
        }
        internal static void Validate(string name,byte[] data)
        {
            Require(data.Length<=65536,"file_too_large");
            var text=Utf8.GetString(data).TrimStart('\uFEFF').Replace("\r\n","\n");
            int end=text.IndexOf("\n---\n",StringComparison.Ordinal);
            Require(ValidName(name) && text.StartsWith("---\n",StringComparison.Ordinal) &&
                end>4 && text.IndexOf('\0')<0 && !String.IsNullOrWhiteSpace(text.Substring(end+5)),"invalid_skill");
            var head=text.Substring(4,end-4);
            var names=Regex.Matches(head,@"(?m)^name:[ \t]*([^\n]+)$");
            Require(names.Count==1 && names[0].Groups[1].Value.Trim()==name &&
                Regex.IsMatch(head,@"(?m)^description:[ \t]*\S"),"invalid_skill_header");
        }
        internal string Source(string name,bool create=false)
        {
            Require(ValidName(name),"invalid_skill_name");
            DirectoryAt(Path.GetDirectoryName(Folder),false);
            DirectoryAt(Folder,false);
            var dir=Path.Combine(Folder,name);
            var path=Path.Combine(dir,"SKILL.md");
            Require(create || File.Exists(path),"skill_missing");
            DirectoryAt(dir,create);
            return path;
        }
        internal static byte[] Read(string name,string path)
        {
            Require((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0,"unsafe_file");
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){
                Require(stream.Length<=65536,"file_too_large");
                var data=new byte[(int)stream.Length];
                for(int offset=0;offset<data.Length;){
                    int n=stream.Read(data,offset,data.Length-offset);
                    if(n==0)throw new EndOfStreamException();
                    offset+=n;
                }
                Validate(name,data);
                return data;
            }
        }
        internal FileStream WriteLock()
        {
            var path=Path.Combine(DirectoryAt(cache,true),"publish.lock");
            if(File.Exists(path))Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,"unsafe_file");
            return new FileStream(path,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        }
        internal string Archive(string name,byte[] data)
        {
            Validate(name,data);
            var id=Digest(data);
            var parent=DirectoryAt(Path.Combine(DirectoryAt(cache,true),name),true);
            var dir=DirectoryAt(Path.Combine(parent,id),true);
            string path=Path.Combine(dir,"SKILL.md");
            if(!File.Exists(path)){
                var temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
                try{
                    using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        f.Write(data,0,data.Length);
                    try{File.Move(temp,path);}
                    catch(IOException){if(!File.Exists(path))throw;}
                }finally{if(File.Exists(temp))File.Delete(temp);}
            }
            Require(Digest(Read(name,path))==id,"skill_changed");
            return path;
        }
        internal string Resolve(string name)
        {
            string path;
            if(!selected.TryGetValue(name,out path)){
                path=Archive(name,Read(name,Source(name)));
                selected.Add(name,path);
            }else ReadSnapshot(name,path);
            return path;
        }
        internal static string ReadSnapshot(string name,string path)
        {
            string dir=Path.GetDirectoryName(path);
            string id=Path.GetFileName(dir);
            Require(ValidName(name) && Path.GetFileName(path)=="SKILL.md" &&
                Path.GetFileName(Path.GetDirectoryName(dir))==name &&
                Regex.IsMatch(id,@"\A[A-F0-9]{64}\z"),"skill_changed");
            DirectoryAt(Path.GetDirectoryName(Path.GetDirectoryName(dir)),false);
            DirectoryAt(Path.GetDirectoryName(dir),false);
            DirectoryAt(dir,false);
            var data=Read(name,path);
            Require(Digest(data)==id,"skill_changed");
            return Utf8.GetString(data).TrimStart('\uFEFF');
        }
    }
}
