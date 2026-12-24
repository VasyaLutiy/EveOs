using System;
using System.Linq;
using System.Collections.Generic;
#if NET
using System.Text.Json;
#else
using System.Web.Script.Serialization;
#endif
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace EveOS
{
    static class Json
    {
#if NET
        static object ConvertValue(JsonElement item)
        {
            switch (item.ValueKind)
            {
                case JsonValueKind.Object: return item.EnumerateObject().ToDictionary(p => p.Name, p => ConvertValue(p.Value));
                case JsonValueKind.Array: return item.EnumerateArray().Select(ConvertValue).ToArray();
                case JsonValueKind.String: return item.GetString();
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Number:
                    int n;
                    if (item.TryGetInt32(out n)) return n;
                    return item.GetInt64();
                default: return null;
            }
        }
        public static object Parse(string line)
        {
            using (var doc = JsonDocument.Parse(line)) return ConvertValue(doc.RootElement);
        }
        public static string Encode(object data) { return JsonSerializer.Serialize(data); }
#else
        static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024, RecursionLimit = 32 };
        }
        public static object Parse(string line) { return Serializer().DeserializeObject(line); }
        public static string Encode(object data) { return Serializer().Serialize(data); }
#endif

        public static object Get(this Map m, string name)
        {
            object val;
            return m.TryGetValue(name, out val) ? val : null;
        }
        public static Map AsMap(this object value)
        {
            if (!(value is Map)) throw new ArgumentException("expected_object");
            return (Map)value;
        }
        public static string Str(this Map m, string name, string defaultValue = null)
        {
            if (!m.ContainsKey(name) && defaultValue != null) return defaultValue;
            string s = m.Get(name) as string;
            if (String.IsNullOrWhiteSpace(s) || s.Length > 96) throw new ArgumentException("invalid_" + name);
            return s;
        }
        public static int Num(this Map m, string name, int min, int max, int? fallback = null)
        {
            if (!m.ContainsKey(name) && fallback.HasValue) return fallback.Value;
            object v = m.Get(name);
            if (!(v is int) || (int)v < min || (int)v > max) throw new ArgumentException("invalid_" + name);
            return (int)v;
        }
        public static object[] Items(this Map m, string name, int max)
        {
            var a = m.Get(name) as object[];
            if (a == null || a.Length < 1 || a.Length > max) throw new ArgumentException("invalid_" + name);
            return a;
        }
        public static void Only(this Map m, string fields)
        {
            var names = fields.Split(' ');
            if (m.Keys.Any(k => !names.Contains(k))) throw new ArgumentException("unexpected_field");
        }
    }
}
