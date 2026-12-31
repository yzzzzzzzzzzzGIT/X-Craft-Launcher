using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace XCraft.Core
{
    public class LaunchPlan
    {
        public string JavaPath;
        public string WorkDir;
        public string CommandLine;
        public List<string> Args = new List<string>();
        internal OfflineSkinServer OfflineSkin;
        internal string WindowTitle;
        internal bool MaximizeWindow;
        internal string MinecraftVersion;
        internal string ClientJar;
    }

    public static class Launcher
    {
        private static readonly Dictionary<string, bool> Features = new Dictionary<string, bool>
        {
            { "is_demo_user", false },
            { "has_custom_resolution", false },
            { "has_quick_plays_support", false },
            { "is_quick_play_singleplayer", false },
            { "is_quick_play_multiplayer", false },
            { "is_quick_play_realms", false }
        };

        public static LaunchPlan Build(Config cfg, GameVersion version, string javaPath, Account account, Action<string> log)
        {
            return Build(cfg, version, javaPath, account, log, 0, 0, cfg == null || cfg.GcTuning);
        }

        /// <summary>
        /// xmxOverride &gt; 0 时用调用方算好的 Xmx（自动分配的结果），否则用配置里的手动值；
        /// javaMajor 决定加哪套 GC 参数，gcTuning 为 false 时一个都不加。
        /// </summary>
        public static LaunchPlan Build(Config cfg, GameVersion version, string javaPath, Account account, Action<string> log,
            int xmxOverride, int javaMajor, bool gcTuning)
        {
            return Build(cfg, version, javaPath, account, log, xmxOverride, javaMajor, gcTuning, false);
        }

        /// <summary>
        /// dryRun 只拼参数不落盘：不建目录、不解压 natives，供 --dumpplan 诊断用，
        /// 保证诊断过程碰不到真实游戏目录。
        /// </summary>
        public static LaunchPlan Build(Config cfg, GameVersion version, string javaPath, Account account, Action<string> log,
            int xmxOverride, int javaMajor, bool gcTuning, bool dryRun, int launcherWidth = 0, int launcherHeight = 0)
        {
            if (log == null) log = m => { };
            string mcDir = string.IsNullOrEmpty(version.Root) ? cfg.GameDir : version.Root;
            var preferences = cfg.ForInstance(mcDir, version.Id);
            if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
                throw new FileNotFoundException("还没选到可用的 Java，请点「重新检测」或手动指定 javaw.exe。");

            // 版本隔离：每个版本用自己的 gameDir（PCL 默认行为）
            string gameDir = mcDir;
            if (cfg.IsolateInstance(version))
            {
                gameDir = Path.Combine(mcDir, "versions", version.Id);
                if (!dryRun)
                {
                    try
                    {
                        Directory.CreateDirectory(gameDir);
                    }
                    catch
                    {
                    }
                }
            }

            var spec = VersionSpec.Load(mcDir, version.Id);
            log($"版本 {version.Id}：主类 {spec.MainClass}");
            log($"继承链：{string.Join(" → ", spec.ChainIds)}");

            string librariesDir = Path.Combine(mcDir, "libraries");
            string nativesDir = Path.Combine(version.DirPath, "natives");
            string assetsDir = Path.Combine(mcDir, "assets");
            if (!dryRun)
            {
                Directory.CreateDirectory(nativesDir);
                Directory.CreateDirectory(librariesDir);
            }

            // ---- classpath
            var classpath = new List<string>();
            int missing = 0;
            foreach (var lib in spec.Libraries)
            {
                if (!VersionSpec.IsAllowed(lib, Features)) continue;

                string artifact = VersionSpec.ArtifactPath(lib);
                if (!string.IsNullOrEmpty(artifact))
                {
                    string full = Path.Combine(librariesDir, artifact.Replace('/', '\\'));
                    if (File.Exists(full)) classpath.Add(full);
                    else missing++;
                }

                string classifier = VersionSpec.NativeClassifier(lib);
                if (classifier != null)
                {
                    string nativeRel = VersionSpec.NativeJarPath(lib, classifier);
                    if (string.IsNullOrEmpty(nativeRel)) continue;
                    string nativeJar = Path.Combine(librariesDir, nativeRel.Replace('/', '\\'));
                    if (File.Exists(nativeJar))
                    {
                        if (!dryRun) ExtractNatives(nativeJar, nativesDir, lib, log);
                    }
                    else missing++;
                }
            }

            string jarId = spec.JarId ?? version.Id;
            string clientJar = Path.Combine(mcDir, "versions", jarId, jarId + ".jar");
            if (File.Exists(clientJar)) classpath.Add(clientJar);
            else
            {
                missing++;
                log($"警告：缺少客户端 jar（{clientJar}），通常需要重新安装该版本。");
            }

            if (classpath.Count == 0)
                throw new InvalidDataException("classpath 为空：libraries 目录里没有可用的库文件，请先安装该版本。");
            if (missing > 0) log($"提示：{missing} 个库文件缺失，游戏可能启动失败（可在后续的下载功能里补齐）。");

            string classpathText = string.Join(";", classpath.Distinct());

            // ---- assets
            string assetsId = spec.AssetsId ?? "legacy";
            var assetIndex = spec.AssetIndex;
            string indexId = Json.GetStr(assetIndex, "id") ?? assetsId;
            string indexFile = Path.Combine(assetsDir, "indexes", indexId + ".json");
            string gameAssets = Path.Combine(assetsDir, "objects");
            if (File.Exists(indexFile))
            {
                var index = Json.ParseFile(indexFile);
                if (Json.Bool(Json.Get(index, "virtual")))
                {
                    gameAssets = Path.Combine(assetsDir, "virtual", indexId);
                    if (!dryRun)
                        BuildVirtualAssets(indexFile, Path.Combine(assetsDir, "objects"), gameAssets, log);
                }
            }
            else
            {
                log($"提示：缺少资源索引 {indexId}.json，材质/音效可能不全。");
            }

            // ---- log4j 配置
            var logConfigId = Json.GetStr(spec.Logging, "client.file.id");
            string logConfigPath = string.IsNullOrEmpty(logConfigId)
                ? null
                : Path.Combine(assetsDir, "log_configs", logConfigId);

            // ---- 占位符
            string playerName = account != null && !string.IsNullOrEmpty(account.Name)
                ? account.Name
                : cfg.PlayerName;
            string uuid = account != null && !string.IsNullOrEmpty(account.UuidNoDash)
                ? account.UuidNoDash
                : OfflineUuid(playerName);
            string accessToken = account != null && !string.IsNullOrEmpty(account.AccessToken)
                ? account.AccessToken
                : "0";
            string userType = account == null || account.Type == AccountType.Offline
                ? "legacy"
                : (account.Type == AccountType.Microsoft ? "msa" : "mojang");

            int windowMode = preferences?.GameWindowMode ?? cfg.GameWindowMode;
            int gameWidth = Math.Max(1, windowMode == 1 ? (preferences?.WindowWidth ?? cfg.WindowWidth)
                : windowMode == 3 && launcherWidth > 0 ? launcherWidth : 854);
            int gameHeight = Math.Max(1, windowMode == 1 ? (preferences?.WindowHeight ?? cfg.WindowHeight)
                : windowMode == 3 && launcherHeight > 0 ? launcherHeight : 480);
            var map = new Dictionary<string, string>
            {
                { "auth_player_name", playerName },
                { "version_name", version.Id },
                { "game_directory", gameDir },
                { "assets_root", assetsDir },
                { "game_assets", gameAssets },
                { "assets_index_name", indexId },
                { "auth_uuid", uuid },
                { "auth_access_token", accessToken },
                { "access_token", accessToken },
                { "auth_session", accessToken },
                { "clientid", "" },
                { "auth_xuid", "" },
                { "user_type", userType },
                { "version_type", spec.Type ?? "release" },
                { "natives_directory", nativesDir },
                { "library_directory", librariesDir },
                { "classpath", classpathText },
                { "classpath_separator", ";" },
                { "launcher_name", "XCraftLauncher" },
                { "launcher_version", "1.1.1" },
                { "resolution_width", gameWidth.ToString() },
                { "resolution_height", gameHeight.ToString() },
                { "user_properties", "{}" }
            };

            // ---- JVM 参数
            int xmx = xmxOverride > 0 ? xmxOverride : Math.Max(512, cfg.MaxMemoryMb);
            bool java32 = JavaFinder.Is32Bit(javaPath);
            if (java32 && xmx > MemoryTuner.MaxXmx32BitMb)
            {
                log($"注意：{javaPath} 是 32 位 Java，堆上限约 1.5G，-Xmx 从 {xmx} MB 压到 {MemoryTuner.MaxXmx32BitMb} MB。");
            }
            xmx = MemoryTuner.ClampXmx(xmx, java32);
            if (xmx != xmxOverride && xmxOverride > 0)
                log($"-Xmx 已从 {xmxOverride} MB 调整为 {xmx} MB（JVM 能起的范围）。");
            var args = new List<string>();
            args.AddRange(MemoryTuner.MemoryArgs(xmx, javaMajor, gcTuning));
            args.Add("-Dfile.encoding=UTF-8");
            args.Add("-Dlog4j2.formatMsgNoLookups=true");
            args.Add("-Dminecraft.launcher.brand=XCraftLauncher");
            args.Add("-Dminecraft.launcher.version=1.1.1");
            // 多开识别标记：重启启动器后靠命令行里的这个参数认回自己拉起的实例
            args.Add(MultiInstance.MarkerPrefix + version.Id);

            if (!string.IsNullOrEmpty(logConfigPath) && File.Exists(logConfigPath))
                args.Add("-Dlog4j.configurationFile=" + logConfigPath);

            int jvmTokens = 0;
            foreach (object token in spec.JvmArgs)
            {
                string value = TokenValue(token);
                if (value == null) continue;
                args.Add(Expand(value, map));
                jvmTokens++;
            }
            if (jvmTokens == 0)
            {
                // 极老版本没有 arguments 块，手工补最小 JVM 参数
                args.Add("-Djava.library.path=" + nativesDir);
                args.Add("-cp");
                args.Add(classpathText);
            }
            else
            {
                // 老版本 json 的 -cp 可能没带引号，这里不重复补
            }

            // ---- 皮肤站：authlib-injector
            if (account != null && account.Type == AccountType.Authlib && !string.IsNullOrEmpty(account.SkinApiRoot))
            {
                string injectorPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "authlib-injector.jar");
                try
                {
                    if (!File.Exists(injectorPath))
                        SkinSiteAuth.EnsureInjectorAsync(injectorPath, log).GetAwaiter().GetResult();
                    string prefetched = SkinSiteAuth.PrefetchAsync(account.SkinApiRoot).GetAwaiter().GetResult();
                    args.Add("-javaagent:" + injectorPath + "=" + account.SkinApiRoot);
                    args.Add("-Dauthlibinjector.side=client");
                    args.Add("-Dauthlibinjector.yggdrasil.prefetched=" + prefetched);
                    log("已挂载 authlib-injector：" + account.SkinApiName);
                }
                catch (Exception ex)
                {
                    log("authlib-injector 准备失败，皮肤可能显示不出来：" + ex.Message);
                }
            }

            AddUserArgs(args, cfg.JvmArgs);
            AddUserArgs(args, preferences?.JvmArgs);

            // ---- 主类与游戏参数
            args.Add(spec.MainClass);

            int gameTokens = 0;
            foreach (object token in spec.GameArgs)
            {
                string value = TokenValue(token);
                if (value == null) continue;
                args.Add(Expand(value, map));
                gameTokens++;
            }
            if (gameTokens == 0)
            {
                args.AddRange(new[]
                {
                    "--username", playerName,
                    "--version", version.Id,
                    "--gameDir", gameDir,
                    "--assetsDir", assetsDir,
                    "--assetIndex", indexId,
                    "--uuid", uuid,
                    "--accessToken", accessToken,
                    "--userType", userType,
                    "--versionType", spec.Type ?? "release",
                    "--width", gameWidth.ToString(),
                    "--height", gameHeight.ToString()
                });
            }

            if ((windowMode == 1 || windowMode == 3) && !args.Contains("--width"))
                args.AddRange(new[] { "--width", gameWidth.ToString() });
            if ((windowMode == 1 || windowMode == 3) && !args.Contains("--height"))
                args.AddRange(new[] { "--height", gameHeight.ToString() });
            if (windowMode == 2) args.Add("--fullscreen");
            AddUserArgs(args, cfg.GameArgs);
            AddUserArgs(args, preferences?.GameArgs);

            var plan = new LaunchPlan
            {
                JavaPath = javaPath,
                WorkDir = gameDir,
                MinecraftVersion = version.MinecraftVersion,
                ClientJar = clientJar,
                WindowTitle = string.IsNullOrWhiteSpace(preferences?.WindowTitle) ? cfg.WindowTitle : preferences.WindowTitle,
                MaximizeWindow = windowMode == 4,
                Args = args,
                CommandLine = Quote(javaPath) + " " + string.Join(" ", args.Select(Quote))
            };
            return plan;
        }

        internal static void AttachOfflineSkin(LaunchPlan plan, Account account, Action<string> log)
        {
            string path = AccountAvatarLoader.LocalPath(account?.LocalSkinId);
            if (account?.Type != AccountType.Offline || path == null) return;
            try
            {
                string injectorPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "authlib-injector.jar");
                SkinSiteAuth.EnsureInjectorAsync(injectorPath, log).GetAwaiter().GetResult();
                byte[] skin = AccountAvatarLoader.ReadLocal(path);
                string id = string.IsNullOrEmpty(account.UuidNoDash) ? OfflineUuid(account.Name) : account.UuidNoDash;
                var server = new OfflineSkinServer(account.Name, id, account.SlimSkin, skin);
                plan.OfflineSkin = server;
                plan.Args.InsertRange(0, new[]
                {
                    "-javaagent:" + injectorPath + "=" + server.Address,
                    "-Dauthlibinjector.side=client",
                    "-Dauthlibinjector.yggdrasil.prefetched=" + server.Prefetched
                });
                plan.CommandLine = Quote(plan.JavaPath) + " " + string.Join(" ", plan.Args.Select(Quote));
                log?.Invoke("已启用离线账号自定义皮肤。");
            }
            catch (Exception ex)
            {
                plan.OfflineSkin?.Dispose();
                plan.OfflineSkin = null;
                log?.Invoke("无法加载离线皮肤，本次使用默认皮肤：" + ex.Message);
            }
        }

        internal static void PrepareFirstLaunchOptions(LaunchPlan plan)
        {
            string path = Path.Combine(plan.WorkDir, "options.txt");
            if (File.Exists(path)) return;

            bool legacyLanguage = JdkInstaller.ParseMc(plan.MinecraftVersion, out int major, out int minor, out _)
                && major == 1 && minor < 11;
            string options = "lang:" + (legacyLanguage ? "zh_CN" : "zh_cn") + "\nonboardAccessibility:false\n";
            int dataVersion = ReadDataVersion(plan.ClientJar);
            if (dataVersion > 0) options = "version:" + dataVersion + "\n" + options;
            string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(staging, options, new UTF8Encoding(false));
                File.Move(staging, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                // 另一个启动流程可能已经创建了同一目录的配置。
            }
            finally
            {
                File.Delete(staging);
            }
        }

        private static int ReadDataVersion(string clientJar)
        {
            if (!File.Exists(clientJar)) return 0;
            try
            {
                using (var jar = ZipFile.OpenRead(clientJar))
                {
                    var version = jar.GetEntry("version.json");
                    if (version == null) return 0;
                    using (var reader = new StreamReader(version.Open()))
                        return Json.Int(Json.Get(Json.ParseText(reader.ReadToEnd()), "world_version"));
                }
            }
            catch (IOException) { return 0; }
            catch (InvalidDataException) { return 0; }
            catch (ArgumentException) { return 0; }
        }

        public static Process Start(LaunchPlan plan, Action<string> log, Action<int, int> onExited)
        {
            // 先把最终命令行落盘：java.exe 的弹框里看不到参数，只能靠这份日志对
            string logFile = LaunchLog.Write(plan, "由「启动游戏」触发的真实启动");
            if (log != null && logFile != null) log("启动命令行已写入 " + logFile);

            var psi = new ProcessStartInfo
            {
                FileName = plan.JavaPath,
                Arguments = string.Join(" ", plan.Args.Select(Quote)),
                WorkingDirectory = plan.WorkDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.OutputDataReceived += (s, e) => { if (e.Data != null) log(e.Data); };
            process.ErrorDataReceived += (s, e) => { if (e.Data != null) log(e.Data); };
            process.Exited += (s, e) =>
            {
                plan.OfflineSkin?.Dispose();
                int code = 0;
                try { code = process.ExitCode; } catch { }
                LaunchLog.Append(logFile, "[" + DateTime.Now.ToString("HH:mm:ss") + "] 进程退出，退出码 " + code);
                onExited(process.Id, code);
            };

            try
            {
                PrepareFirstLaunchOptions(plan);
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (plan.MaximizeWindow || !string.IsNullOrWhiteSpace(plan.WindowTitle))
                    _ = ApplyWindowOptionsAsync(process, plan);
                return process;
            }
            catch
            {
                plan.OfflineSkin?.Dispose();
                process.Dispose();
                throw;
            }
        }

        private static async System.Threading.Tasks.Task ApplyWindowOptionsAsync(Process process, LaunchPlan plan)
        {
            try
            {
                for (int attempt = 0; attempt < 240; attempt++)
                {
                    process.Refresh();
                    if (process.HasExited) return;
                    IntPtr window = process.MainWindowHandle;
                    if (window != IntPtr.Zero)
                    {
                        if (plan.MaximizeWindow) NativeMethods.ShowWindowAsync(window, 3);
                        if (!string.IsNullOrWhiteSpace(plan.WindowTitle))
                            NativeMethods.SendMessageTimeout(window, 0x000C, IntPtr.Zero, plan.WindowTitle, 2, 1000, out _);
                        return;
                    }
                    await System.Threading.Tasks.Task.Delay(500).ConfigureAwait(false);
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        // ---------------------------------------------------------------- 工具

        private static void ExtractNatives(string jarPath, string nativesDir, Dictionary<string, object> lib, Action<string> log)
        {
            var excludes = new List<string>();
            var excludeArr = Json.GetArr(lib, "extract.exclude");
            if (excludeArr != null)
                foreach (object e in excludeArr) excludes.Add(Json.Str(e) ?? "");

            try
            {
                using (var zip = ZipFile.OpenRead(jarPath))
                {
                    foreach (var entry in zip.Entries)
                    {
                        string name = entry.FullName;
                        if (string.IsNullOrEmpty(name) || name.EndsWith("/", StringComparison.Ordinal)) continue;
                        if (name.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)) continue;
                        if (excludes.Any(x => !string.IsNullOrEmpty(x) && name.StartsWith(x, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        string dest = Path.Combine(nativesDir, name.Replace('/', '\\'));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        entry.ExtractToFile(dest, true);
                    }
                }
            }
            catch (Exception ex)
            {
                log("解压 natives 失败：" + jarPath + " → " + ex.Message);
            }
        }

        private static void BuildVirtualAssets(string indexFile, string objectsDir, string virtualDir, Action<string> log)
        {
            try
            {
                var index = Json.ParseFile(indexFile);
                var objects = Json.GetObj(index, "objects");
                if (objects == null) return;
                foreach (var kv in objects)
                {
                    string hash = Json.GetStr(kv.Value, "hash");
                    if (string.IsNullOrEmpty(hash) || hash.Length < 2) continue;
                    string src = Path.Combine(objectsDir, hash.Substring(0, 2), hash);
                    if (!File.Exists(src)) continue;
                    string dst = Path.Combine(virtualDir, kv.Key.Replace('/', '\\'));
                    if (File.Exists(dst)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(src, dst, true);
                }
                log("已建立旧版资源虚拟目录：" + virtualDir);
            }
            catch (Exception ex)
            {
                log("建立虚拟资源目录失败：" + ex.Message);
            }
        }

        private static string TokenValue(object token)
        {
            if (token is string s) return s;
            var rule = Json.Obj(token);
            if (rule == null) return null;
            if (!VersionSpec.IsAllowed(rule, Features)) return null;
            object value = Json.Get(rule, "value");
            if (value is string single) return single;
            var arr = value as object[];
            if (arr == null) return null;
            return string.Join(" ", arr.Select(Json.Str).Where(x => x != null));
        }

        private static string Expand(string token, Dictionary<string, string> map)
        {
            if (token.IndexOf("${", StringComparison.Ordinal) < 0) return token;
            foreach (var kv in map)
                token = token.Replace("${" + kv.Key + "}", kv.Value ?? "");
            // 没认识的占位符一律清空，避免把 ${xxx} 原样塞给游戏
            return System.Text.RegularExpressions.Regex.Replace(token, @"\$\{[^}]*\}", "");
        }

        private static void AddUserArgs(List<string> args, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (string part in raw.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                args.Add(part);
        }

        /// <summary>
        /// 按 Windows 命令行规则加引号：整段包引号时，内部的反斜杠要成对翻倍（否则会吃掉结尾引号），
        /// 内部的引号要写成 \"。路径以反斜杠结尾（如 C:\dir\）是这里最容易出事的情况。
        /// </summary>
        public static string Quote(string value)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            if (value.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return value;

            var sb = new StringBuilder(value.Length + 8);
            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == '\\')
                {
                    int run = 0;
                    while (i < value.Length && value[i] == '\\')
                    {
                        run++;
                        i++;
                    }
                    i--;
                    sb.Append('\\', i == value.Length - 1 ? run * 2 : run);   // 结尾反斜杠成对，别吃掉收尾引号
                }
                else if (value[i] == '"')
                {
                    sb.Append("\\\"");
                }
                else
                {
                    sb.Append(value[i]);
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static string OfflineUuid(string playerName)
        {
            using (var md5 = MD5.Create())
            {
                byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes("OfflinePlayer:" + playerName));
                hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
                hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
                string hex = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                return hex.Substring(0, 8) + hex.Substring(8, 4) + hex.Substring(12, 4)
                     + hex.Substring(16, 4) + hex.Substring(20, 12);
            }
        }
    }
}
