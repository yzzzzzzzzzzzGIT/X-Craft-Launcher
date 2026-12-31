using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace XCraft.Core
{
    internal sealed class LauncherPluginManifest
    {
        public int ApiVersion { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public List<string> Operations { get; set; }
        public string Label => Name + " · " + Version;
    }

    internal sealed class LauncherPluginEntry
    {
        public string Path { get; set; }
        public bool Enabled { get; set; }
        public LauncherPluginManifest Manifest { get; set; }
        public string Label => Manifest.Label + (Enabled ? "" : "（已停用）");
    }

    internal sealed class LauncherApiRequest
    {
        public string PluginId { get; set; }
        public string Operation { get; set; }
    }

    internal static class LauncherPlugins
    {
        internal static string DirectoryPath => Path.Combine(Config.DataDirectory, "Plugins");
        internal static readonly IReadOnlyDictionary<string, string> Operations = new Dictionary<string, string>
        {
            ["launcher.info"] = "读取 XCL 版本及 API 版本",
            ["instances.list"] = "读取本地实例名称、游戏版本及加载器",
            ["instance.selected"] = "读取当前实例名称、游戏版本及加载器",
            ["worlds.list"] = "读取当前实例的 Java 版存档名称",
            ["resources.favorites"] = "读取本地收藏标题和项目链接"
        };

        internal static LauncherPluginManifest Read(string path)
        {
            var info = new FileInfo(path);
            if (info.Length > 32 * 1024) throw new InvalidDataException("插件清单超过 32 KB。");
            var plugin = Json.Ser.Deserialize<LauncherPluginManifest>(File.ReadAllText(path));
            if (plugin == null || plugin.ApiVersion != 1 || !Regex.IsMatch(plugin.Id ?? "", @"\A[a-z0-9][a-z0-9._-]{2,63}\z") ||
                string.IsNullOrWhiteSpace(plugin.Name) || plugin.Name.Length > 80 ||
                !Version.TryParse(plugin.Version, out _) || plugin.Operations == null || plugin.Operations.Count == 0 ||
                plugin.Operations.Any(operation => operation == null || !Operations.ContainsKey(operation)) ||
                plugin.Operations.Distinct(StringComparer.Ordinal).Count() != plugin.Operations.Count)
                throw new InvalidDataException("无效的插件清单，或该插件要求当前 XCL 不支持的操作。");
            return plugin;
        }

        internal static List<LauncherPluginEntry> List()
        {
            if (!Directory.Exists(DirectoryPath)) return new List<LauncherPluginEntry>();
            var result = new List<LauncherPluginEntry>();
            foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.json").OrderBy(path => path))
            {
                try
                {
                    var manifest = Read(path);
                    bool enabled = Path.GetFileName(path).Equals(manifest.Id + ".json", StringComparison.OrdinalIgnoreCase);
                    if (enabled || Path.GetFileName(path).Equals(manifest.Id + ".disabled.json", StringComparison.OrdinalIgnoreCase))
                        result.Add(new LauncherPluginEntry { Path = path, Enabled = enabled, Manifest = manifest });
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                    ex is InvalidOperationException)
                {
                    AppLog.Warn("无法加载插件清单：" + Path.GetFileName(path));
                }
            }
            return result;
        }

        internal static void Install(LauncherPluginManifest manifest)
        {
            Directory.CreateDirectory(DirectoryPath);
            string enabled = Path.Combine(DirectoryPath, manifest.Id + ".json");
            string disabled = Path.Combine(DirectoryPath, manifest.Id + ".disabled.json");
            if (File.Exists(enabled) || File.Exists(disabled)) throw new IOException("已安装同 ID 的插件。请先移除旧版。");
            string temporary = enabled + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, Json.Ser.Serialize(manifest), new UTF8Encoding(false));
                File.Move(temporary, enabled);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal static void Toggle(LauncherPluginEntry entry)
        {
            string filename = entry.Manifest.Id + (entry.Enabled ? ".disabled.json" : ".json");
            File.Move(entry.Path, Path.Combine(DirectoryPath, filename));
        }

        internal static int RunRequest(string requestPath)
        {
            string responsePath = Path.GetFullPath(requestPath) + ".response.json";
            string response;
            int exitCode;
            try
            {
                if (new FileInfo(requestPath).Length > 16 * 1024) throw new InvalidDataException("API 请求文件超过 16 KB。");
                var request = Json.Ser.Deserialize<LauncherApiRequest>(File.ReadAllText(requestPath));
                var plugin = List().FirstOrDefault(entry => entry.Enabled &&
                    string.Equals(entry.Manifest.Id, request?.PluginId, StringComparison.OrdinalIgnoreCase));
                if (plugin == null || !plugin.Manifest.Operations.Contains(request.Operation))
                    throw new InvalidOperationException("为该插件启用并授权请求的 API 操作后再调用。");
                var config = Config.Load();
                var current = string.IsNullOrEmpty(config.GameDir) ? null : GameVersion.Scan(config.GameDir)
                    .FirstOrDefault(instance => string.Equals(instance.Id, config.SelectedVersion, StringComparison.OrdinalIgnoreCase));
                response = Invoke(request.Operation, config, current);
                exitCode = 0;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is InvalidDataException)
            {
                response = Json.Ser.Serialize(new { ApiVersion = 1, Error = ex.Message });
                exitCode = 1;
            }
            try
            {
                using (var stream = new FileStream(responsePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false))) writer.Write(response);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return 2; }
            return exitCode;
        }

        internal static string Invoke(string operation, Config config, GameVersion selected)
        {
            object Describe(GameVersion instance) => instance == null ? null : new
            {
                Name = instance.DisplayName, instance.Id, instance.MinecraftVersion, instance.Loader
            };
            object data;
            switch (operation)
            {
                case "launcher.info":
                    data = new { Name = "X Craft Launcher", Version = typeof(LauncherPlugins).Assembly.GetName().Version.ToString(3), ApiVersion = 1 };
                    break;
                case "instances.list": data = config.GameDirs.Where(dir => Directory.Exists(dir.Path))
                    .SelectMany(dir => GameVersion.Scan(dir.Path)).Select(Describe).ToArray(); break;
                case "instance.selected": data = Describe(selected); break;
                case "worlds.list":
                    string saves = selected == null ? null : Path.Combine(
                        InstanceExporter.InstanceDir(selected.Root, selected.Id, config.IsolateInstance(selected)), "saves");
                    data = Directory.Exists(saves) ? Directory.EnumerateDirectories(saves).Where(WorldBackup.IsWorld)
                        .Select(Path.GetFileName).ToArray() : Array.Empty<string>();
                    break;
                case "resources.favorites": data = config.ResourceFavorites?.Select(item => new { item.Title, item.Url }).ToArray(); break;
                default: throw new InvalidOperationException("API 操作未注册。");
            }
            return Json.Ser.Serialize(new { ApiVersion = 1, Operation = operation, Data = data });
        }
    }
}
