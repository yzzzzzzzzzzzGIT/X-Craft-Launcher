using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace XCraft.Core
{
    public class GameVersion
    {
        public string Id { get; set; }
        public string JsonPath { get; set; }
        public string DirPath { get; set; }
        public string Type { get; set; }
        public string ReleaseTime { get; set; }
        public string InheritsFrom { get; set; }
        public int? JavaMajor { get; set; }

        public string SubText
        {
            get
            {
                var parts = new List<string> { TypeName(Type) };
                if (!string.IsNullOrEmpty(ReleaseTime) && ReleaseTime.Length >= 10)
                    parts.Add(ReleaseTime.Substring(0, 10));
                if (!string.IsNullOrEmpty(InheritsFrom))
                    parts.Add("继承 " + InheritsFrom);
                return string.Join(" · ", parts);
            }
        }

        public static string TypeName(string type)
        {
            switch ((type ?? "").ToLowerInvariant())
            {
                case "release": return "正式版";
                case "snapshot": return "快照";
                case "old_beta": return "远古 Beta";
                case "old_alpha": return "远古 Alpha";
                default: return string.IsNullOrEmpty(type) ? "未知" : type;
            }
        }

        public static List<GameVersion> Scan(string mcDir)
        {
            var result = new List<GameVersion>();
            if (string.IsNullOrEmpty(mcDir)) return result;
            string versionsDir = Path.Combine(mcDir, "versions");
            if (!Directory.Exists(versionsDir)) return result;

            foreach (string dir in Directory.GetDirectories(versionsDir))
            {
                string folder = Path.GetFileName(dir);
                string json = Path.Combine(dir, folder + ".json");
                if (!File.Exists(json))
                {
                    string[] found = Directory.GetFiles(dir, "*.json");
                    if (found.Length == 0) continue;
                    json = found[0];
                }

                try
                {
                    var d = Json.ParseFile(json);
                    var v = new GameVersion
                    {
                        Id = Json.GetStr(d, "id") ?? folder,
                        JsonPath = json,
                        DirPath = dir,
                        Type = Json.GetStr(d, "type"),
                        ReleaseTime = Json.GetStr(d, "releaseTime"),
                        InheritsFrom = Json.GetStr(d, "inheritsFrom")
                    };
                    int major = Json.Int(Json.Get(d, "javaVersion.majorVersion"), 0);
                    v.JavaMajor = major > 0 ? (int?)major : null;
                    result.Add(v);
                }
                catch
                {
                    // 单个版本 json 坏了跳过，不影响整体列表
                }
            }

            return result
                .OrderByDescending(v => v.ReleaseTime ?? "")
                .ThenBy(v => v.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
