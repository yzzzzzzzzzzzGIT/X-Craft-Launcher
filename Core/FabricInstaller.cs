using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    /// <summary>Fabric 安装：拿 meta 的 loader profile，落成 inheritsFrom 子版本并补齐库。</summary>
    public static class FabricInstaller
    {
        private const string MetaBase = "https://meta.fabricmc.net/v2/versions/loader/";

        public class LoaderInfo
        {
            public string Version { get; set; }
            public bool Stable { get; set; }
            public string Display => Version + (Stable ? "" : "（测试）");
            public override string ToString() => Display;
        }

        public static List<LoaderInfo> FetchLoaders(string gameVersion)
        {
            var list = new List<LoaderInfo>();
            string text = Downloader.GetString(MetaBase + Uri.EscapeDataString(gameVersion));
            var array = Json.Arr(Json.Ser.DeserializeObject(text));
            if (array == null) return list;

            foreach (object raw in array)
            {
                var node = Json.Obj(raw);
                string version = Json.GetStr(node, "loader.version");
                if (string.IsNullOrEmpty(version)) continue;
                list.Add(new LoaderInfo { Version = version, Stable = Json.Bool(Json.Get(node, "loader.stable")) });
            }
            return list;
        }

        public static async Task<string> InstallAsync(string mcDir, string gameVersion, string loaderVersion,
            Action<string> log, Action<double, string> progress, CancellationToken ct)
        {
            string profileUrl = $"{MetaBase}{Uri.EscapeDataString(gameVersion)}/{Uri.EscapeDataString(loaderVersion)}/profile/json";
            log($"获取 Fabric {loaderVersion} 的 profile");
            string text = await Downloader.GetStringAsync(profileUrl).ConfigureAwait(false);
            var node = Json.ParseText(text);

            string id = $"{gameVersion}-Fabric {loaderVersion}";
            string versionDir = Path.Combine(mcDir, "versions", id);
            if (File.Exists(Path.Combine(versionDir, id + ".json")))
                throw new InvalidOperationException($"版本 {id} 已经存在，不覆盖（要重装先手动删掉那个版本目录）。");

            Directory.CreateDirectory(versionDir);
            File.WriteAllText(Path.Combine(versionDir, id + ".json"), text);
            progress(20, "profile 已保存");

            var libraries = Json.GetArr(node, "libraries");
            int total = libraries?.Length ?? 0;
            int done = 0;
            if (libraries != null)
            {
                foreach (object raw in libraries)
                {
                    ct.ThrowIfCancellationRequested();
                    var lib = Json.Obj(raw);
                    string name = Json.GetStr(lib, "name");
                    string baseUrl = Json.GetStr(lib, "url") ?? "https://maven.fabricmc.net/";
                    string relative = VersionSpec.MavenToPath(name);
                    if (string.IsNullOrEmpty(relative)) continue;

                    string dest = Path.Combine(mcDir, "libraries", relative.Replace('/', '\\'));
                    done++;
                    if (File.Exists(dest) && new FileInfo(dest).Length > 0)
                    {
                        progress(20 + 70.0 * done / Math.Max(1, total), $"{done}/{total} 个库");
                        continue;
                    }

                    await Downloader.DownloadAsync(baseUrl.TrimEnd('/') + "/" + relative, dest, null, ct).ConfigureAwait(false);
                    progress(20 + 70.0 * done / Math.Max(1, total), $"{done}/{total} 个库");
                }
            }

            progress(100, "完成");
            log($"Fabric {loaderVersion} 已安装为 {id}");
            return id;
        }

        /// <summary>只取 profile（含 libraries / mainClass / arguments），不落版本目录。</summary>
        public static async Task<Dictionary<string, object>> FetchProfileAsync(string gameVersion, string loaderVersion,
            CancellationToken ct)
        {
            string profileUrl = $"{MetaBase}{Uri.EscapeDataString(gameVersion)}/{Uri.EscapeDataString(loaderVersion)}/profile/json";
            string text = await Downloader.GetStringAsync(profileUrl, null, ct).ConfigureAwait(false);
            return Json.ParseText(text);
        }

        /// <summary>把 profile 里声明的库下载到 libraries/。</summary>
        public static async Task DownloadLibrariesAsync(string mcDir, Dictionary<string, object> profile,
            Action<double, string> progress, Action<string> log, CancellationToken ct)
        {
            var libraries = Json.GetArr(profile, "libraries");
            int total = libraries?.Length ?? 0;
            int done = 0;
            if (libraries == null) return;

            foreach (object raw in libraries)
            {
                ct.ThrowIfCancellationRequested();
                var lib = Json.Obj(raw);
                string name = Json.GetStr(lib, "name");
                string baseUrl = Json.GetStr(lib, "url") ?? "https://maven.fabricmc.net/";
                string relative = VersionSpec.MavenToPath(name);
                if (string.IsNullOrEmpty(relative)) continue;

                string dest = Path.Combine(mcDir, "libraries", relative.Replace('/', '\\'));
                done++;
                if (!File.Exists(dest) || new FileInfo(dest).Length == 0)
                {
                    await Downloader.DownloadAsync(baseUrl.TrimEnd('/') + "/" + relative, dest, null, ct)
                        .ConfigureAwait(false);
                }
                if (progress != null && total > 0) progress(100.0 * done / total, $"{done}/{total} 个库");
            }
        }
    }
}
