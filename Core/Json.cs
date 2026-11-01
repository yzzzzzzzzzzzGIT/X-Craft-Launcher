using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace XCraft.Core
{
    /// <summary>
    /// 极简 JSON 读取层：JavaScriptSerializer + 路径取值。
    /// 注意：嵌套数组/对象会反成 ArrayList / Dictionary&lt;string,object&gt;，这里统一归一化。
    /// </summary>
    internal static class Json
    {
        internal static readonly JavaScriptSerializer Ser = new JavaScriptSerializer
        {
            MaxJsonLength = int.MaxValue,
            RecursionLimit = 256
        };

        internal static Dictionary<string, object> ParseFile(string path)
        {
            return Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
        }

        internal static Dictionary<string, object> Obj(object value)
        {
            if (value is Dictionary<string, object> dict) return dict;
            if (value is IDictionary map)
            {
                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (DictionaryEntry entry in map)
                    result[Convert.ToString(entry.Key, CultureInfo.InvariantCulture)] = entry.Value;
                return result;
            }
            return null;
        }

        internal static object[] Arr(object value)
        {
            if (value is object[] array) return array;
            if (value is IList list)
            {
                var result = new object[list.Count];
                list.CopyTo(result, 0);
                return result;
            }
            return null;
        }

        internal static string Str(object value) => value == null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);

        internal static bool Bool(object value) => value is bool b && b;

        internal static int Int(object value, int fallback = 0)
        {
            if (value == null) return fallback;
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        internal static long Long(object value, long fallback = 0)
        {
            if (value == null) return fallback;
            try { return Convert.ToInt64(value, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        internal static Dictionary<string, object> ParseText(string text)
        {
            return Ser.Deserialize<Dictionary<string, object>>(text);
        }

        /// <summary>按 "a.b.0.c" 路径取节点（数字段表示数组下标），任何一层缺失返回 null。</summary>
        internal static object Get(object node, string path)
        {
            if (node == null || string.IsNullOrEmpty(path)) return node;
            object cur = node;
            foreach (string seg in path.Split('.'))
            {
                var dict = cur as Dictionary<string, object>;
                if (dict != null)
                {
                    if (!dict.TryGetValue(seg, out cur)) return null;
                    continue;
                }

                int index;
                var list = cur as System.Collections.IList;
                if (list != null && int.TryParse(seg, out index) && index >= 0 && index < list.Count)
                {
                    cur = list[index];
                    continue;
                }

                return null;
            }
            return cur;
        }

        internal static Dictionary<string, object> GetObj(object node, string path) => Obj(Get(node, path));

        internal static object[] GetArr(object node, string path) => Arr(Get(node, path));

        internal static string GetStr(object node, string path) => Str(Get(node, path));
    }
}
