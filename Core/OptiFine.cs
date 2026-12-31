using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XCraft.Core
{
    public class OptiFineVersion
    {
        public string McVersion;
        public string Type;
        public string Patch;
        public string FileName;
        public string ForgeRequirement;
        public string DisplayName;
        public bool IsPreview;
        public bool ForgeUnsupported;

        public string DownloadUrl => OptiFine.DownloadUrl(McVersion, Type, Patch);

        /// <summary>版本目录名，跟 OptiFine 安装器自己生成的一致。</summary>
        public string VersionId => OptiFine.VersionIdOf(this);

        public override string ToString() => DisplayName ?? (McVersion + " " + Type + " " + Patch);
    }

    public class OptiFineJarInfo
    {
        public bool IsOptiFine;
        public int ClassMajor;
        public int JavaMajor = 8;
        public string EmbeddedVersionJson;
        public string EmbeddedVersionId;
        public string Error;

        /// <summary>jar 里自带 version.json 就能直接解包，不用跑 java 安装器。</summary>
        public bool CanUnpack => IsOptiFine && !string.IsNullOrEmpty(EmbeddedVersionJson);
    }

    public enum OptiFineRoute
    {
        Unpacked,
        RanInstaller,
        Degraded
    }

    public class OptiFineInstallResult
    {
        public OptiFineRoute Route;
        public string VersionId;
        public string Message;
        public readonly List<string> Log = new List<string>();

        public string RouteText
        {
            get
            {
                switch (Route)
                {
                    case OptiFineRoute.Unpacked: return "解包合并";
                    case OptiFineRoute.RanInstaller: return "运行安装器";
                    default: return "手动安装";
                }
            }
        }
    }

    /// <summary>
    /// OptiFine 处理，照 PCL 的两条路走：
    /// 1) jar 里带 version.json → 直接解包、复制库、写版本 json（不跑 java）；
    /// 2) 只有 optifine/Installer.class → 按 class 版本选 java，跑 <c>-cp jar optifine.Installer</c> 让官方安装器落地；
    /// 3) 两条都不行（没 java / 安装器报错）→ 返回手动安装提示，不假装装上了。
    /// Forge + OptiFine 组合时把 TweakClass 从 OptiFineTweaker 换成 OptiFineForgeTweaker（PCL 同款修正）。
    /// </summary>
    public static class OptiFine
    {
        public const string VersionListUrl = "https://bmclapi2.bangbang93.com/optifine/versionList";
        public const string DownloadBase = "https://bmclapi2.bangbang93.com/optifine/";
        private const string InstallerClassEntry = "optifine/Installer.class";

        public static List<OptiFineVersion> FetchList()
        {
            for (int attempt = 0; ; attempt++)
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                {
                    try
                    {
                        string json = Downloader.GetStringWithHeaderAsync(VersionListUrl, "Connection", "close", timeout.Token)
                            .GetAwaiter().GetResult();
                        return ParseList(json);
                    }
                    catch (Exception ex) when (attempt == 0 &&
                        (ex is OperationCanceledException || ex is System.Net.Http.HttpRequestException)) { }
                    catch (OperationCanceledException)
                    {
                        throw new IOException("获取 OptiFine 版本列表超时。");
                    }
                }
            }
        }

        public static List<OptiFineVersion> ParseList(string json)
        {
            var list = new List<OptiFineVersion>();
            object[] array;
            try
            {
                array = Json.Arr(Json.Ser.DeserializeObject(json));
            }
            catch
            {
                return list;
            }
            if (array == null) return list;

            foreach (object raw in array)
            {
                var node = Json.Obj(raw);
                if (node == null) continue;
                string mc = Json.GetStr(node, "mcversion");
                string type = Json.GetStr(node, "type");
                string patch = Json.GetStr(node, "patch");
                if (string.IsNullOrEmpty(mc) || string.IsNullOrEmpty(type) || string.IsNullOrEmpty(patch)) continue;

                string forge = Json.GetStr(node, "forge") ?? "";
                forge = forge.Replace("Forge ", "").Replace("#", "").Trim();
                if (forge.IndexOf("N/A", StringComparison.OrdinalIgnoreCase) >= 0) forge = null;

                var version = new OptiFineVersion
                {
                    McVersion = mc,
                    Type = type,
                    Patch = patch,
                    FileName = Json.GetStr(node, "filename"),
                    ForgeRequirement = forge,
                    ForgeUnsupported = forge == null,
                    IsPreview = patch.IndexOf("pre", StringComparison.OrdinalIgnoreCase) >= 0
                };
                version.DisplayName = (mc + " " + type.Replace("HD_U", "").Replace("_", " ").Trim() + " " + patch).Trim();
                list.Add(version);
            }
            return list;
        }

        public static List<OptiFineVersion> FilterForGame(IEnumerable<OptiFineVersion> versions, string mcVersion)
        {
            if (versions == null) return new List<OptiFineVersion>();
            if (string.IsNullOrEmpty(mcVersion))
                return versions.ToList();
            return versions.Where(v => string.Equals(v.McVersion, mcVersion, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        public static string DownloadUrl(string mcVersion, string type, string patch)
        {
            if (string.IsNullOrEmpty(mcVersion) || string.IsNullOrEmpty(type)) return null;
            string url = DownloadBase + Uri.EscapeDataString(mcVersion) + "/" +
                         Uri.EscapeDataString(type) + "/" + Uri.EscapeDataString(patch ?? "");
            return url.TrimEnd('/');
        }

        public static string VersionIdOf(OptiFineVersion version)
        {
            if (version == null) return null;
            string tail = (version.Type + "_" + version.Patch).Replace(" ", "_").Replace(".0 ", " ");
            return version.McVersion + "-OptiFine_" + tail;
        }

        /// <summary>class 文件 major → 需要的 Java 大版本（PCL 的 44 偏移）。</summary>
        public static int JavaMajorOfClassMajor(int classMajor)
        {
            int java = classMajor - 44;
            return java < 8 ? 8 : java;
        }

        /// <summary>读 jar 里的 optifine/Installer.class 头 8 字节，顺手看有没有自带 version.json。</summary>
        public static OptiFineJarInfo Inspect(string jarPath)
        {
            var info = new OptiFineJarInfo();
            if (!File.Exists(jarPath))
            {
                info.Error = "文件不存在";
                return info;
            }

            try
            {
                using (var zip = ZipFile.OpenRead(jarPath))
                {
                    foreach (var entry in zip.Entries)
                    {
                        string name = entry.FullName.Replace('\\', '/');
                        if (string.Equals(name, "version.json", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(name, "optifine/version.json", StringComparison.OrdinalIgnoreCase))
                        {
                            using (var stream = entry.Open())
                            using (var reader = new StreamReader(stream, Encoding.UTF8))
                                info.EmbeddedVersionJson = reader.ReadToEnd();
                        }
                    }

                    var installer = zip.GetEntry(InstallerClassEntry);
                    if (installer == null)
                    {
                        info.Error = "没有 " + InstallerClassEntry;
                        info.IsOptiFine = false;
                        return info;
                    }

                    info.IsOptiFine = true;
                    using (var stream = installer.Open())
                    {
                        var header = new byte[8];
                        int read = 0;
                        while (read < 8)
                        {
                            int n = stream.Read(header, read, 8 - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        if (read < 8)
                        {
                            info.Error = "Installer.class 长度不足";
                            return info;
                        }
                        if (header[0] != 0xCA || header[1] != 0xFE || header[2] != 0xBA || header[3] != 0xBE)
                        {
                            info.Error = "Installer.class 文件头无效";
                            return info;
                        }
                        info.ClassMajor = header[6] * 256 + header[7];
                    }
                    info.JavaMajor = JavaMajorOfClassMajor(info.ClassMajor);
                }
            }
            catch (Exception ex)
            {
                info.Error = ex.Message;
                return info;
            }

            if (!string.IsNullOrEmpty(info.EmbeddedVersionJson))
            {
                try
                {
                    info.EmbeddedVersionId = Json.GetStr(Json.ParseText(info.EmbeddedVersionJson), "id");
                }
                catch
                {
                }
            }
            return info;
        }

        /// <summary>Forge 版本要求：OptiFine 清单里写 "36.2.34" 就比版本串，写 "36" 就比 revision。</summary>
        public static bool FitsForge(OptiFineVersion version, string forgeVersion)
        {
            if (version == null || version.ForgeUnsupported) return false;
            if (string.IsNullOrEmpty(version.ForgeRequirement)) return true;
            if (string.IsNullOrEmpty(forgeVersion)) return false;

            string required = version.ForgeRequirement.Trim();
            string actual = forgeVersion.Trim();
            string gamePrefix = version.McVersion + "-";
            if (!string.IsNullOrEmpty(version.McVersion) && actual.StartsWith(gamePrefix, StringComparison.OrdinalIgnoreCase))
                actual = actual.Substring(gamePrefix.Length).Split('-')[0];
            if (required.Contains(".")) return string.Equals(required, actual, StringComparison.OrdinalIgnoreCase);

            if (Version.TryParse(actual, out var parsed))
            {
                int revision = parsed.Revision >= 0 ? parsed.Revision : parsed.Build;
                return revision >= 0 && string.Equals(required, revision.ToString(), StringComparison.Ordinal);
            }
            return false;
        }

        /// <summary>
        /// Forge + OptiFine：json 里写成 optifine.OptiFineTweaker 的话 Forge 认不到，统一换成 Forge 版 tweaker。
        /// </summary>
        public static string FixForgeTweakClass(string json)
        {
            if (string.IsNullOrEmpty(json)) return json;
            if (json.IndexOf("OptiFineForgeTweaker", StringComparison.Ordinal) >= 0) return json;
            if (json.IndexOf("optifine.OptiFineTweaker", StringComparison.Ordinal) < 0) return json;
            return json.Replace("optifine.OptiFineTweaker", "optifine.OptiFineForgeTweaker");
        }

        public static bool HasForge(string versionJsonPath)
        {
            if (!File.Exists(versionJsonPath)) return false;
            var node = Json.ParseFile(versionJsonPath);
            var libs = Json.GetArr(node, "libraries");
            if (libs == null) return false;
            foreach (object raw in libs)
            {
                string name = Json.GetStr(Json.Obj(raw), "name") ?? "";
                if (name.IndexOf("net.minecraftforge:forge", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("net.minecraftforge:fmlloader", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            string mainClass = Json.GetStr(node, "mainClass") ?? "";
            return mainClass.IndexOf("forge", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string ManualHint(string jarPath, string mcVersion)
        {
            return "OptiFine 没装成，可以手动装：\r\n" +
                   "1) 用 java -jar \"" + (jarPath ?? "OptiFine_xxx.jar") + "\" 打开官方安装器，点 Install；\r\n" +
                   "2) 它会在 .minecraft/versions 下生成一个 " + (mcVersion ?? "版本") + "-OptiFine_xxx 目录；\r\n" +
                   "3) 回到启动器刷新版本列表，选那个版本启动即可；\r\n" +
                   "4) Forge 玩家注意 OptiFine 版本要和 Forge 对得上（清单里有要求版本）。";
        }

        public static OptiFineRoute PlanRoute(OptiFineJarInfo info, string javaPath)
        {
            if (info == null || !info.IsOptiFine) return OptiFineRoute.Degraded;
            if (info.CanUnpack) return OptiFineRoute.Unpacked;
            return string.IsNullOrEmpty(javaPath) ? OptiFineRoute.Degraded : OptiFineRoute.RanInstaller;
        }

        /// <summary>下载 + 落地。返回实际走的路线和版本 id，界面上如实显示。</summary>
        public static async Task<OptiFineInstallResult> InstallAsync(string mcDir, string baseVersionId,
            OptiFineVersion version, string javaPath, Action<string> log, Action<double, string> progress,
            CancellationToken ct)
        {
            var result = new OptiFineInstallResult();
            Action<string> say = text =>
            {
                result.Log.Add(text);
                log?.Invoke(text);
            };

            if (string.IsNullOrEmpty(mcDir) || !Directory.Exists(mcDir))
                throw new DirectoryNotFoundException("游戏目录不存在：" + mcDir);
            if (version == null)
                throw new InvalidOperationException("没有选中 OptiFine 版本。");

            string cacheDir = Path.Combine(mcDir, "cache", "optifine");
            Directory.CreateDirectory(cacheDir);
            string jarName = string.IsNullOrEmpty(version.FileName)
                ? "OptiFine_" + version.McVersion + "_" + version.Type + "_" + version.Patch + ".jar"
                : version.FileName;
            string jarPath = Path.Combine(cacheDir, jarName);

            if (!File.Exists(jarPath))
            {
                progress?.Invoke(5, "下载 OptiFine " + version.DisplayName);
                say("下载 " + version.DownloadUrl);
                await Downloader.DownloadAsync(version.DownloadUrl, jarPath,
                    (done, total) =>
                    {
                        if (total > 0) progress?.Invoke(5 + done * 60.0 / total, "下载 " + jarName);
                    }, ct).ConfigureAwait(false);
            }
            else
            {
                say("复用已下载的 " + jarName);
            }

            var info = Inspect(jarPath);
            if (!info.IsOptiFine)
            {
                result.Route = OptiFineRoute.Degraded;
                result.Message = "这个 jar 不是 OptiFine 安装器（" + (info.Error ?? "缺少 optifine/Installer.class") + "）。\r\n" +
                                 ManualHint(jarPath, version.McVersion);
                return result;
            }

            progress?.Invoke(70, "OptiFine 安装器 class 版本 " + info.ClassMajor + "（要 Java " + info.JavaMajor + "+）");

            if (info.CanUnpack)
            {
                string id = Unpack(mcDir, baseVersionId, version, jarPath, info, say);
                result.Route = OptiFineRoute.Unpacked;
                result.VersionId = id;
                result.Message = "已解包合并成版本 " + id + (HasForge(Path.Combine(mcDir, "versions", baseVersionId ?? "", (baseVersionId ?? "") + ".json")) ? "（已按 Forge 组合修正 TweakClass）" : "");
                progress?.Invoke(100, "完成");
                return result;
            }

            if (string.IsNullOrEmpty(javaPath))
            {
                result.Route = OptiFineRoute.Degraded;
                result.Message = "这个 OptiFine jar 没自带 version.json，得跑官方安装器，但没找到 Java " +
                                 info.JavaMajor + " 以上。\r\n" + ManualHint(jarPath, version.McVersion);
                return result;
            }

            string produced = await RunInstallerAsync(mcDir, jarPath, info, javaPath, say, progress, ct)
                .ConfigureAwait(false);
            if (string.IsNullOrEmpty(produced))
            {
                result.Route = OptiFineRoute.Degraded;
                result.Message = "官方安装器跑完了但没在 versions 下生成目录。\r\n" + ManualHint(jarPath, version.McVersion);
                return result;
            }

            result.Route = OptiFineRoute.RanInstaller;
            result.VersionId = produced;
            result.Message = "安装器生成了版本 " + produced;

            string producedJson = Path.Combine(mcDir, "versions", produced, produced + ".json");
            if (File.Exists(producedJson))
            {
                string original = File.ReadAllText(producedJson);
                string fixedJson = FixForgeTweakClass(original);
                if (!ReferenceEquals(original, fixedJson) && !string.Equals(original, fixedJson, StringComparison.Ordinal))
                {
                    File.WriteAllText(producedJson, fixedJson, new UTF8Encoding(false));
                    say("已把 TweakClass 换成 OptiFineForgeTweaker");
                }
            }

            progress?.Invoke(100, "完成");
            return result;
        }

        private static async Task<string> RunInstallerAsync(string mcDir, string jarPath, OptiFineJarInfo info,
            string javaPath, Action<string> say, Action<double, string> progress, CancellationToken ct)
        {
            var before = ListVersionDirs(mcDir);
            string args = "-Duser.home=\"" + mcDir.TrimEnd('\\', '/') + "\" -cp \"" + jarPath + "\" optifine.Installer";
            if (ShouldAddExports(javaPath))
                args = "--add-exports cpw.mods.bootstraplauncher/cpw.mods.bootstraplauncher=ALL-UNNAMED " + args;

            say("运行安装器：" + javaPath + " " + args);
            var psi = new ProcessStartInfo
            {
                FileName = javaPath,
                Arguments = args,
                WorkingDirectory = mcDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            try
            {
                psi.EnvironmentVariables["appdata"] = mcDir;
            }
            catch
            {
            }

            using (var process = new Process { StartInfo = psi })
            {
                process.OutputDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) say(e.Data.Trim()); };
                process.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) say(e.Data.Trim()); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                int tick = 0;
                while (!process.WaitForExit(500))
                {
                    ct.ThrowIfCancellationRequested();
                    tick += 500;
                    progress?.Invoke(Math.Min(95, 70 + tick / 900.0), "OptiFine 安装器运行中…");
                }
                process.WaitForExit();
                if (process.ExitCode != 0)
                    say("安装器退出码 " + process.ExitCode);
            }

            await Task.FromResult(0).ConfigureAwait(false);
            var after = ListVersionDirs(mcDir);
            var added = after.Where(dir => !before.Contains(dir)).ToList();
            return added.FirstOrDefault(dir => dir.IndexOf("OptiFine", StringComparison.OrdinalIgnoreCase) >= 0)
                   ?? added.FirstOrDefault();
        }

        private static bool ShouldAddExports(string javaPath)
        {
            try
            {
                var found = JavaFinder.FindAll(null) ?? new List<JavaEntry>();
                var match = found.FirstOrDefault(j =>
                    string.Equals(j.Path, javaPath, StringComparison.OrdinalIgnoreCase));
                return match == null || match.Major >= 9;
            }
            catch
            {
                return true;
            }
        }

        private static List<string> ListVersionDirs(string mcDir)
        {
            try
            {
                string dir = Path.Combine(mcDir, "versions");
                if (!Directory.Exists(dir)) return new List<string>();
                return Directory.GetDirectories(dir).Select(Path.GetFileName).ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        /// <summary>解包路线：自带 version.json 就直接写成版本，库指向本地 jar。</summary>
        private static string Unpack(string mcDir, string baseVersionId, OptiFineVersion version, string jarPath,
            OptiFineJarInfo info, Action<string> say)
        {
            string json = info.EmbeddedVersionJson;
            string id = info.EmbeddedVersionId;
            if (string.IsNullOrEmpty(id)) id = VersionIdOf(version);
            if (id.IndexOf("OptiFine", StringComparison.OrdinalIgnoreCase) < 0)
                id = (baseVersionId ?? version.McVersion) + "-OptiFine_" + version.Patch;
            id = ModpackInstaller.SanitizeName(id).Replace(' ', '_');

            Dictionary<string, object> node;
            try
            {
                node = Json.ParseText(json);
            }
            catch
            {
                node = new Dictionary<string, object>();
            }
            if (node == null) node = new Dictionary<string, object>();

            if (!node.ContainsKey("id")) node["id"] = id;
            if (!node.ContainsKey("inheritsFrom") && !string.IsNullOrEmpty(version.McVersion))
                node["inheritsFrom"] = version.McVersion;

            // 把 OptiFine 本体塞进 libraries，路径按 maven 布局摆好
            string libraryVersion = version.Type + "_" + version.Patch;
            string libDir = Path.Combine(mcDir, "libraries", "optifine", "OptiFine", libraryVersion);
            Directory.CreateDirectory(libDir);
            string libJar = Path.Combine(libDir, "OptiFine-" + libraryVersion + ".jar");
            if (!string.Equals(Path.GetFullPath(libJar), Path.GetFullPath(jarPath), StringComparison.OrdinalIgnoreCase))
                File.Copy(jarPath, libJar, true);

            var libraries = Json.Arr(node.ContainsKey("libraries") ? node["libraries"] : null);
            bool hasOptiFine = libraries != null && libraries.Any(raw =>
            {
                string name = Json.GetStr(Json.Obj(raw), "name") ?? "";
                return name.IndexOf("optifine", StringComparison.OrdinalIgnoreCase) >= 0;
            });
            if (!hasOptiFine)
            {
                var list = libraries == null ? new List<object>() : libraries.ToList();
                list.Add(new Dictionary<string, object>
                {
                    { "name", "optifine:OptiFine:" + libraryVersion }
                });
                node["libraries"] = list;
            }

            string jsonText = Json.Ser.Serialize(node);
            if (HasForge(Path.Combine(mcDir, "versions", baseVersionId ?? "", (baseVersionId ?? "") + ".json")))
                jsonText = FixForgeTweakClass(jsonText);

            string targetDir = Path.Combine(mcDir, "versions", id);
            Directory.CreateDirectory(targetDir);
            string targetJson = Path.Combine(targetDir, id + ".json");
            File.WriteAllText(targetJson, jsonText, new UTF8Encoding(false));
            say("写入版本 json：" + targetJson);
            return id;
        }
    }
}
