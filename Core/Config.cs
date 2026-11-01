using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace XCraft.Core
{
    public class GameDirEntry
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public bool IsBuiltIn { get; set; }
        public override string ToString() => Name + "  ·  " + Path;
    }

    public class Config
    {
        public string GameDir { get; set; } = "";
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

        /// <summary>游戏目录列表：主目录（启动器同级的 .minecraft）+ 备用（%APPDATA%）+ 自定义。</summary>
        public List<GameDirEntry> GameDirs { get; set; } = new List<GameDirEntry>();

        /// <summary>上一次启动用的目录，下载时默认选它。</summary>
        public string LastLaunchGameDir { get; set; } = "";

        /// <summary>多个账户：离线 / 微软 / 皮肤站都能加，选一个用。</summary>
        public List<Account> Accounts { get; set; } = new List<Account>();
        public string SelectedAccountId { get; set; } = "";

        /// <summary>微软登录用的 Azure 应用 client_id（默认 PCL 同款，可改成自己注册的）。</summary>
        public string MicrosoftClientId { get; set; } = MicrosoftAuth.DefaultClientId;

        /// <summary>CurseForge API Key（console.curseforge.com 申请），不显示在界面里。</summary>
        public string CurseForgeApiKey { get; set; } = "";

        /// <summary>自动选最快下载源（测速 3 次取中位数，缓存 30 分钟），默认开。</summary>
        public bool AutoSelectFastestSource { get; set; } = true;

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

        public static string FilePath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "XCraftLauncher.config.json");

        public static Config Load()
        {
            Config cfg = null;
            try
            {
                if (File.Exists(FilePath))
                    cfg = Json.Ser.Deserialize<Config>(File.ReadAllText(FilePath));
            }
            catch
            {
                // 配置损坏就用默认值，不阻塞启动
            }

            cfg = cfg ?? new Config();
            cfg.MigrateAccounts();
            cfg.MigrateGameDirs();
            if (string.IsNullOrEmpty(cfg.MicrosoftClientId)) cfg.MicrosoftClientId = MicrosoftAuth.DefaultClientId;
            return cfg;
        }

        /// <summary>主目录 = 启动器同级的 .minecraft；备用 = %APPDATA%\.minecraft。</summary>
        public static string PrimaryGameDir
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".minecraft"); }
        }

        /// <summary>初始化游戏目录列表，并保证主目录存在。</summary>
        public void MigrateGameDirs()
        {
            if (GameDirs == null) GameDirs = new List<GameDirEntry>();

            string primary = PrimaryGameDir;
            string backup = DefaultGameDir();

            if (GameDirs.All(g => !string.Equals(g.Path, primary, StringComparison.OrdinalIgnoreCase)))
                GameDirs.Insert(0, new GameDirEntry { Name = "主目录（启动器下）", Path = primary, IsBuiltIn = true });

            if (GameDirs.All(g => !string.Equals(g.Path, backup, StringComparison.OrdinalIgnoreCase)))
                GameDirs.Add(new GameDirEntry { Name = "备用（%APPDATA%）", Path = backup, IsBuiltIn = true });

            foreach (var dir in GameDirs)
            {
                if (string.IsNullOrEmpty(dir.Name)) dir.Name = "自定义";
            }

            if (string.IsNullOrWhiteSpace(GameDir)) GameDir = primary;
            if (GameDirs.All(g => !string.Equals(g.Path, GameDir, StringComparison.OrdinalIgnoreCase)))
                GameDirs.Add(new GameDirEntry { Name = "自定义", Path = GameDir });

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

        public void Save()
        {
            try
            {
                File.WriteAllText(FilePath, Json.Ser.Serialize(this));
            }
            catch
            {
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
