using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
sealed class Store : IDisposable {
    const string Lib="winsqlite3";
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] path,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)] string file,out IntPtr db);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Row(IntPtr arg,int count,IntPtr values,IntPtr names);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_exec(IntPtr db,string sql,Row callback,IntPtr arg,IntPtr error);
    IntPtr db;
    public Store(string file,bool readOnly=false) {
        if(readOnly){
            if(sqlite3_open_v2(Encoding.UTF8.GetBytes(file+"\0"),out db,1,IntPtr.Zero)!=0){
                if(db!=IntPtr.Zero) sqlite3_close(db);
                throw new InvalidOperationException("atlas_unavailable");
            }
            return;
        }
        if(sqlite3_open16(file,out db)!=0) throw new Exception("storage");
        Run("pragma encoding='UTF-8'; pragma busy_timeout=2000; create table if not exists log(id blob primary key,data blob); create table if not exists cache(id blob primary key,data blob);");
    }
    public void Dispose(){sqlite3_close(db);}
    internal static string LookupLabel(string file,string id){
        Map current=null;
        try{
            using(var store=new Store(file,true)){
                foreach(var ev in store.Run("select hex(data) from atlas_events order by rowid"))
                    foreach(Map b in (object[])ev["changes"])
                        if(Equals(b.Get("bookmarkId"),id)) current=b;
                if(current!=null && current.Get("edgeId")!=null){
                    foreach(var e in store.Run("select hex(data) from log"))
                        if(Equals(current["edgeId"],e.Get("edgeId")) && Equals(e.Get("status"),"closed")) { current=null; break; }
                }
            }
        }catch(Exception){throw new InvalidOperationException("atlas_unavailable");}
        if(current==null || current.Get("archivedAt")!=null) throw new InvalidOperationException("atlas_not_active");
        return current.Str("gameLabel");
    }
    // ASCII-only SQL, including the UTF-8 encoded journal. No pilot input in SQL syntax.
    internal static string Literal(string value) {
        return "X'"+BitConverter.ToString(Encoding.UTF8.GetBytes(value)).Replace("-","")+"'";
    }
    public List<Map> Run(string sql) {
        var rows=new List<string>();
        Row read=delegate(IntPtr _,int n,IntPtr values,IntPtr names){
            if(n==1 && sql.StartsWith("select")) rows.Add(Marshal.PtrToStringAnsi(Marshal.ReadIntPtr(values)));
            return 0;
        };
        if(sqlite3_exec(db,sql,read,IntPtr.Zero,IntPtr.Zero)!=0) throw new Exception("storage");
        var result=new List<Map>();
        foreach(string hex in rows){
            if(hex.Length<2) continue;
            byte[] bytes=new byte[hex.Length/2];
            for(int i=0;i<bytes.Length;i++){
                int a=hex[2*i], b=hex[2*i+1];
                bytes[i]=(byte)((a<65?a-48:a-55)*16+(b<65?b-48:b-55));
            }
            result.Add(Json.Parse(Encoding.UTF8.GetString(bytes)).AsMap());
        }
        return result;
    }
    public void Save(bool cache,string id,Map data) {
        Run((cache?"insert or replace into cache":"insert into log")+" values("+Literal(id)+","+Literal(Json.Encode(data))+")");
    }
}
}
