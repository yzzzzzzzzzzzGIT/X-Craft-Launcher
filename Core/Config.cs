using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace XCraft.Core
{
    public class GameDirEntry
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public bool IsBuiltIn { get; set; }
        [System.Web.Script.Serialization.ScriptIgnore]
        public bool IsExpanded { get; set; } = true;
        public override string ToString() => Name + "  ·  " + Path;
    }

    public class InstancePreferences
    {
        public string Name { get; set; } = "";
        public string Icon { get; set; } = "";
        public string JavaPath { get; set; } = "";
        public string WindowTitle { get; set; } = "";
        public InstancePreferences Copy() => (InstancePreferences)MemberwiseClone();
        public bool? Isolation { get; set; }
        public int? GameWindowMode { get; set; }
        public int? WindowWidth { get; set; }
        public int? WindowHeight { get; set; }
        public int? LauncherVisibility { get; set; }
        public int? GamePriority { get; set; }
        public bool? OptimizeMemory { get; set; }
        public bool? GcTuning { get; set; }
        public bool? MultiWarn { get; set; }
        public string MemoryTierName { get; set; } = "";
        public int? MemoryMb { get; set; }
        public string JvmArgs { get; set; } = "";
        public string GameArgs { get; set; } = "";
    }

    public class Config
    {
        public string Theme { get; set; } = "Twilight";
        public int ThemeMode { get; set; }
        public int DarkAppearanceBrightness { get; set; } = 0;
        public int LightAppearanceBrightness { get; set; } = 100;
        public bool ReduceGlassTransparency { get; set; }
        public string BackgroundImagePath { get; set; } = "";
        public string BackgroundVideoPath { get; set; } = "";
        public string HomeBannerImagePath { get; set; } = "";
        public string AboutBannerImagePath { get; set; } = "";
        public string HomeBannerVideoPath { get; set; } = "";
        public string AboutBannerVideoPath { get; set; } = "";
        public bool ReduceMotion { get; set; }
        public int AnimationSpeed { get; set; } = 1;
        public bool AnimatePageTransitions { get; set; } = true;
        public bool SmoothScroll { get; set; } = true;
        public bool ShowBannerArtwork { get; set; } = true;
        public bool AutoJava { get; set; } = true;
        public bool OptimizeMemory { get; set; } = true;
        public string WindowTitle { get; set; } = "";
        public int GameWindowMode { get; set; }
        public int LauncherVisibility { get; set; }
        public int GamePriority { get; set; }

        public string CrashAiEndpoint { get; set; } = "https://ai.yz3.ren/v1";
        public string CrashAiProtectedKey { get; set; }

        public string ReadCrashAiKey()
        {
            if (CrashAiProtectedKey == null) return "xcl";
            if (CrashAiProtectedKey.Length == 0) return "";
            try
            {
                byte[] encrypted = Convert.FromBase64String(CrashAiProtectedKey);
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException)
            {
                return "";
            }
        }

        public void SetCrashAiKey(string key)
        {
            if (key == ReadCrashAiKey()) return;
            CrashAiProtectedKey = key.Length == 0 ? "" : Convert.ToBase64String(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
        }
        public string CrashAiModel { get; set; } = "xcl-1";
        public Dictionary<string, InstancePreferences> InstanceOverrides { get; set; }
            = new Dictionary<string, InstancePreferences>(StringComparer.OrdinalIgnoreCase);

        public InstancePreferences ForInstance(string root, string id)
        {
            InstancePreferences preferences;
            return InstanceOverrides != null && !string.IsNullOrEmpty(root) && !string.IsNullOrEmpty(id)
                && InstanceOverrides.TryGetValue(Path.Combine(root, "versions", id), out preferences)
                ? preferences : null;
        }

        public string GameDir { get; set; } = "";
        // Preserve registrations written by releases that exposed local server management.
        public List<Dictionary<string, object>> LocalServers { get; set; }
        public List<string> BedrockPackages { get; set; } = new List<string>();
        public List<string> ExecutablePluginPackages { get; set; } = new List<string>();
        public string ReferencePluginHostPath { get; set; }
        public List<string> DllPluginPackages { get; set; } = new List<string>();
        public List<ResourceFavorite> ResourceFavorites { get; set; } = new List<ResourceFavorite>();
        public string JavaPath { get; set; } = "";
        public string PlayerName { get; set; } = "Steve";
        public int MaxMemoryMb { get; set; } = 4096;

        /// <summary>自动分配最大内存（清理后空闲 × 档位系数），默认开。</summary>
        public bool AutoMemory { get; set; } = true;

        /// <summary>内存档位：low 0.3 / medium 0.5 / high 0.8，默认中档。</summary>
        public string MemoryTierName { get; set; } = "medium";

        /// <summary>按 Java 大版本追加 G1 参数，默认开（可在高级参数里关掉）。</summary>
        public bool GcTuning { get; set; } = true;

        /// <summary>再启动一个实例时弹「多开提醒」，默认开；关掉只少一次确认，内存照样分摊。</summary>
        public bool MultiWarn { get; set; } = true;

        /// <summary>上次算出的推荐 Xmx（MB），下次启动直接复用。</summary>
        public int CachedXmxMb { get; set; }

        /// <summary>上次计算时用的档位。</summary>
        public string CachedXmxTier { get; set; } = "";

        /// <summary>上次计算时的物理内存总量（MB）；变了就说明换了内存条，需要重算。</summary>
        public int CachedXmxTotalMb { get; set; }
        public int WindowWidth { get; set; } = 854;
        public int WindowHeight { get; set; } = 480;
        public string JvmArgs { get; set; } = "";
        public string GameArgs { get; set; } = "";
        public string SelectedVersion { get; set; } = "";

        /// <summary>版本隔离：每个版本用自己的 gameDir（versions/&lt;id&gt;/），默认开。</summary>
        public bool VersionIsolation { get; set; } = true;
        public int? DefaultIsolationMode { get; set; }

        public int NewIsolationMode => DefaultIsolationMode ?? (VersionIsolation ? 4 : 0);

        public bool IsolateInstance(GameVersion version) => version == null ? VersionIsolation :
            ForInstance(version.Root, version.Id)?.Isolation ??
            ShouldIsolateNew(!string.IsNullOrEmpty(version.Loader), GameVersion.IsPreview(version.Type, version.MinecraftVersion));

        public bool ShouldIsolateNew(bool modded, bool preview)
        {
            switch (NewIsolationMode)
            {
                case 1: return modded;
                case 2: return preview;
                case 3: return modded || preview;
                case 4: return true;
                default: return false;
            }
        }

        /// <summary>游戏目录列表：主目录（启动器同级的 .minecraft）+ 备用（%APPDATA%）+ 自定义。</summary>
        public List<GameDirEntry> GameDirs { get; set; } = new List<GameDirEntry>();
        public List<string> RemovedBuiltInGameDirs { get; set; } = new List<string>();
        public bool CreateLauncherGameDirOnStartup { get; set; }

        /// <summary>上一次启动用的目录，下载时默认选它。</summary>
        public string LastLaunchGameDir { get; set; } = "";

        /// <summary>多个账户：离线 / 微软 / 皮肤站都能加，选一个用。</summary>
        public List<Account> Accounts { get; set; } = new List<Account>();
        public string SelectedAccountId { get; set; } = "";
        public List<LocalSkinEntry> LocalSkins { get; set; } = new List<LocalSkinEntry>();

        /// <summary>微软登录用的 Azure 应用 client_id，默认 XCL 自己的（已过 Mojang AppID 白名单）。</summary>
        public string MicrosoftClientId { get; set; } = MicrosoftAuth.DefaultClientId;

        /// <summary>CurseForge API Key（console.curseforge.com 申请），存于本地配置。</summary>
        public string CurseForgeApiKey { get; set; } = "";

        /// <summary>手动指定源：auto / official / bmclapi / custom。</summary>
        public string MirrorKind { get; set; } = "auto";

        /// <summary>自定义镜像基地址（如 https://mirror.example.com），MirrorKind=custom 时用。</summary>
        public string CustomMirrorBase { get; set; } = "";

        /// <summary>上次测速结果摘要，界面上直接显示，免得每次重测。</summary>
        public string LastBenchText { get; set; } = "";

        /// <summary>上次测速时间（yyyy-MM-dd HH:mm:ss）。</summary>
        public string LastBenchAt { get; set; } = "";

        /// <summary>旧版单账户字段，仅用于迁移。</summary>
        public Account Account { get; set; }

        public Account SelectedAccount
        {
            get
            {
                if (Accounts == null || Accounts.Count == 0) return null;
                return Accounts.FirstOrDefault(a => a.Id == SelectedAccountId) ?? Accounts[0];
            }
        }

        public static string DataDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "X Craft Launcher");

        public static string FilePath => Path.Combine(DataDirectory, "XCraftLauncher.config.json");

        public static Config Load()
        {
            Config cfg = null;
            string legacyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Path.GetFileName(FilePath));
            try
            {
                if (File.Exists(FilePath))
                    cfg = Json.Ser.Deserialize<Config>(File.ReadAllText(FilePath));
                else if (File.Exists(legacyPath))
                {
                    cfg = Json.Ser.Deserialize<Config>(File.ReadAllText(legacyPath));
                    if (cfg != null) MoveLegacyFile(legacyPath, FilePath);
                    if (File.Exists(legacyPath) && File.Exists(FilePath))
                        cfg = Json.Ser.Deserialize<Config>(File.ReadAllText(FilePath));
                }
            }
            catch
            {
                // 配置损坏就用默认值，不阻塞启动
            }

            cfg = cfg ?? new Config();
            cfg.InstanceOverrides = new Dictionary<string, InstancePreferences>(
                cfg.InstanceOverrides ?? new Dictionary<string, InstancePreferences>(), StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(cfg.CrashAiEndpoint) && string.IsNullOrEmpty(cfg.CrashAiModel)
                && string.IsNullOrEmpty(cfg.CrashAiProtectedKey))
            {
                cfg.CrashAiEndpoint = "https://ai.yz3.ren/v1";
                cfg.CrashAiModel = "xcl-1";
                cfg.CrashAiProtectedKey = null;
            }
            cfg.MigrateAccounts();
            if (cfg.LocalSkins == null) cfg.LocalSkins = new List<LocalSkinEntry>();
            foreach (var id in cfg.LocalSkins.Select(entry => entry.Id).Concat(cfg.Accounts.Select(account => account.LocalSkinId)).Distinct())
                AccountAvatarLoader.LocalPath(id);
            cfg.MigrateGameDirs();
            if (string.IsNullOrEmpty(cfg.MicrosoftClientId)) cfg.MicrosoftClientId = MicrosoftAuth.DefaultClientId;
            return cfg;
        }

        /// <summary>主目录 = 启动器同级的 .minecraft；备用 = %APPDATA%\.minecraft。</summary>
        public static string PrimaryGameDir
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".minecraft"); }
        }

        /// <summary>初始化游戏目录列表。主目录可按设置在启动时创建。</summary>
        public void MigrateGameDirs()
            => MigrateGameDirs(PrimaryGameDir, DefaultGameDir());

        internal void MigrateGameDirs(string primary, string backup)
        {
            if (GameDirs == null) GameDirs = new List<GameDirEntry>();
            if (RemovedBuiltInGameDirs == null) RemovedBuiltInGameDirs = new List<string>();

            bool primaryEnabled = !RemovedBuiltInGameDirs.Contains(primary, StringComparer.OrdinalIgnoreCase);
            if (primaryEnabled &&
                GameDirs.All(g => !string.Equals(g.Path, primary, StringComparison.OrdinalIgnoreCase)))
                GameDirs.Insert(0, new GameDirEntry { Name = "主目录（启动器下）", Path = primary, IsBuiltIn = true });

            if (!RemovedBuiltInGameDirs.Contains(backup, StringComparer.OrdinalIgnoreCase) &&
                GameDirs.All(g => !string.Equals(g.Path, backup, StringComparison.OrdinalIgnoreCase)))
                GameDirs.Add(new GameDirEntry { Name = "备用（%APPDATA%）", Path = backup, IsBuiltIn = true });

            foreach (var dir in GameDirs)
            {
                if (string.IsNullOrEmpty(dir.Name)) dir.Name = "自定义";
            }

            if (!string.IsNullOrWhiteSpace(GameDir) &&
                !RemovedBuiltInGameDirs.Contains(GameDir, StringComparer.OrdinalIgnoreCase) &&
                GameDirs.All(g => !string.Equals(g.Path, GameDir, StringComparison.OrdinalIgnoreCase)))
                GameDirs.Add(new GameDirEntry { Name = "自定义", Path = GameDir });
            if (string.IsNullOrWhiteSpace(GameDir) || RemovedBuiltInGameDirs.Contains(GameDir, StringComparer.OrdinalIgnoreCase))
                GameDir = GameDirs.FirstOrDefault()?.Path ?? "";

            if (!CreateLauncherGameDirOnStartup || !primaryEnabled) return;
            try
            {
                Directory.CreateDirectory(primary);
            }
            catch
            {
            }
        }

        /// <summary>把旧版单账户搬进账户列表。</summary>
        public void MigrateAccounts()
        {
            if (Accounts == null) Accounts = new List<Account>();
            foreach (var account in Accounts)
            {
                if (string.IsNullOrEmpty(account.Id)) account.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrEmpty(account.Name)) account.Name = "Steve";
            }

            if (Accounts.Count == 0)
            {
                var legacy = Account;
                if (legacy == null)
                {
                    legacy = new Account
                    {
                        Type = AccountType.Offline,
                        Name = string.IsNullOrWhiteSpace(PlayerName) ? "Steve" : PlayerName,
                        AccessToken = "0"
                    };
                }
                if (string.IsNullOrEmpty(legacy.Id)) legacy.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrEmpty(legacy.Name)) legacy.Name = "Steve";
                Accounts.Add(legacy);
            }

            Account = null;
            if (string.IsNullOrEmpty(SelectedAccountId) ||
                Accounts.All(a => a.Id != SelectedAccountId))
                SelectedAccountId = Accounts[0].Id;
        }

        public void Save() => TrySave();

        internal static void MoveLegacyFile(string source, string destination)
        {
            if (File.Exists(destination) || !File.Exists(source)) return;
            string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Copy(source, temp);
                File.Move(temp, destination);
                File.Delete(source);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal bool TrySave()
        {
            string temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(DataDirectory);
                File.WriteAllText(temp, Json.Ser.Serialize(this));
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                else File.Move(temp, FilePath);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>默认游戏目录：%APPDATA%\.minecraft。</summary>
        public static string DefaultGameDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");
        }

        /// <summary>在常见位置里挑版本数最多的 .minecraft，避免默认目录是空的。</summary>
        public static string AutoDetectGameDir()
        {
            var candidates = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".minecraft")
            };

            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                    candidates.Add(Path.Combine(drive.Name, ".minecraft"));
                    candidates.Add(Path.Combine(drive.Name, "mc", ".minecraft"));
                    candidates.Add(Path.Combine(drive.Name, "Minecraft", ".minecraft"));
                    candidates.Add(Path.Combine(drive.Name, "Games", ".minecraft"));
                }
            }
            catch
            {
            }

            string best = null;
            int bestCount = -1;
            foreach (string dir in candidates)
            {
                if (!Directory.Exists(dir)) continue;
                int count = VersionCount(dir);
                if (count > bestCount)
                {
                    bestCount = count;
                    best = dir;
                }
            }
            return best ?? DefaultGameDir();
        }

        public static int VersionCount(string dir)
        {
            try
            {
                string versions = Path.Combine(dir, "versions");
                return Directory.Exists(versions) ? Directory.GetDirectories(versions).Length : 0;
            }
            catch
            {
                return 0;
            }
        }
    }
}
