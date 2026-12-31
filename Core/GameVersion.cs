using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace XCraft.Core
{
    public class GameVersion : INotifyPropertyChanged
    {
        private static readonly HashSet<string> AprilFoolsVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "2.0", "2.0_blue", "2.0_red", "2.0_purple",
            "15w14a", "1.rv-pre1", "3D Shareware v1.34", "20w14infinite", "20w14∞",
            "22w13oneblockatatime", "23w13a_or_b", "24w14potato", "25w14craftmine", "26w14a"
        };

        public string Root { get; set; }
        public string RootLabel { get; set; }
        public GameDirEntry RootGroup { get; set; }
        private string _customName;
        public event PropertyChangedEventHandler PropertyChanged;
        public string CustomName
        {
            get => _customName;
            set
            {
                if (_customName == value) return;
                _customName = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TargetLabel)));
            }
        }
        public string Loader { get; set; }
        public string MinecraftVersion => BaseVersionId ?? InheritsFrom ?? MetadataVersionId ?? Id;
        internal string BaseVersionId { get; set; }
        public string DisplayName => string.IsNullOrWhiteSpace(CustomName) ? Id : CustomName;
        public string TargetLabel => DisplayName + "  ·  " + RootLabel;

        private string MetadataVersionId { get; set; }

        private string _customIcon;
        public string CustomIcon
        {
            get => _customIcon;
            set
            {
                if (_customIcon == value) return;
                _customIcon = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconPath)));
            }
        }
        public string IconPath
        {
            get
            {
                if (string.IsNullOrWhiteSpace(CustomIcon)) return IconFor(Type, Loader, InheritsFrom ?? MetadataVersionId ?? Id);
                if (new[] { "vanilla", "fabric", "forge", "neoforge", "snapshot", "legacy" }.Contains(CustomIcon))
                    return "pack://application:,,,/Assets/Instances/" + CustomIcon + ".png";
                return File.Exists(CustomIcon) && Uri.TryCreate(CustomIcon, UriKind.Absolute, out var uri) && uri.IsFile
                    ? uri.AbsoluteUri : IconFor(Type, Loader, InheritsFrom ?? MetadataVersionId ?? Id);
            }
        }

        public static bool IsPreview(string type, string versionId)
            => !string.Equals(type, "release", StringComparison.OrdinalIgnoreCase) || AprilFoolsVersions.Contains(versionId);

        public static string IconFor(string type, string loader = null, string versionId = null)
        {
            string icon;
            switch (type?.ToLowerInvariant())
            {
                case "snapshot":
                    icon = "snapshot";
                    break;
                case "old_beta":
                case "old_alpha":
                    icon = "legacy";
                    break;
                default:
                    if (AprilFoolsVersions.Contains(versionId))
                        icon = "snapshot";
                    else
                    {
                        switch (loader)
                        {
                            case "Fabric": icon = "fabric"; break;
                            case "Forge": icon = "forge"; break;
                            case "NeoForge": icon = "neoforge"; break;
                            default: icon = "vanilla"; break;
                        }
                    }
                    break;
            }
            return "pack://application:,,,/Assets/Instances/" + icon + ".png";
        }

        internal static string FindLoader(Dictionary<string, object> node, out string loaderVersion)
        {
            loaderVersion = null;
            var libraries = Json.GetArr(node, "libraries");
            if (libraries == null) return null;
            foreach (object library in libraries)
            {
                string name = Json.GetStr(Json.Obj(library), "name") ?? "";
                string loader = name.StartsWith("net.fabricmc:fabric-loader:", StringComparison.OrdinalIgnoreCase) ? "Fabric"
                    : name.IndexOf("quilt-loader", StringComparison.OrdinalIgnoreCase) >= 0 ? "Quilt"
                    : name.StartsWith("net.neoforged:", StringComparison.OrdinalIgnoreCase) ? "NeoForge"
                    : name.StartsWith("net.minecraftforge:forge:", StringComparison.OrdinalIgnoreCase) ||
                      name.StartsWith("net.minecraftforge:fmlloader:", StringComparison.OrdinalIgnoreCase) ? "Forge" : null;
                if (loader == null) continue;
                loaderVersion = name.Split(':').Last();
                return loader;
            }
            return null;
        }

        public string Id { get; set; }
        public string JsonPath { get; set; }
        public string DirPath { get; set; }
        public string Type { get; set; }
        public string ReleaseTime { get; set; }
        public string InheritsFrom { get; set; }
        public int? JavaMajor { get; set; }

        public string EditionLabel => AprilFoolsVersions.Contains(MinecraftVersion) ? "愚人节" : TypeName(Type);

        public string SubText
        {
            get
            {
                var parts = new List<string> { Loader ?? TypeName(Type) };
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
                        Id = folder,
                        MetadataVersionId = Json.GetStr(d, "id"),
                        BaseVersionId = Json.GetStr(d, "xcraftBaseVersion"),
                        Root = mcDir,
                        Loader = FindLoader(d, out _),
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
