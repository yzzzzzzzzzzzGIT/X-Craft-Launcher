using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using XCraft.Themes;

namespace XCraft.Core
{
    /// <summary>
    /// 无副作用自检：构造假的 .mrpack / CF 包 / 客户端压缩包、假版本目录，
    /// 跑解析、覆写落地、依赖闭包、完整性检查、classpath 拼装。用 <c>--selftest=&lt;目录&gt;</c> 触发。
    /// </summary>
    public static class SelfTest
    {
        private static readonly List<string> Lines = new List<string>();
        private static int _fail;
        private static int _pass;

        public static int Run(string workDir, string logPath)
        {
            _fail = 0;
            _pass = 0;
            Lines.Clear();

            string root = null;
            try
            {
                Directory.CreateDirectory(workDir);
                root = Path.Combine(workDir, "selftest-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(root);

                TestMrpack(root);
                TestMrpackNested(root);
                TestCurseForgeZip(root);
                TestPlainClientZip(root);
                TestDependencies();
                TestIntegrityAndClasspath(root);
                TestGameDirectoryCreation(root);
                TestModScan(root);
                TestExport(root);
                TestCrash(root);
                TestJavaRequirement();
                TestLan(root);
                TestMemory(root);
                TestMulti(root);
                TestMemoryDisplay(root);
                TestPackExport(root);
                TestSourceBench();
                TestModrinthDetailApi();
                TestOptiFine(root);
                TestTaskProgress();
                TestResourceMerge();
                TestResourcePaging();
                TestInstanceResources(root);
                TestLoaderReplacementCommit(root);
                TestAccountSkinCache();
                TestCapeRequests();
                TestConfigMigration(root);
                TestLiquidGlass();
                TestResourceListFormat();
                TestCategoryRules();
                TestModCombinationFilter();
                TestSourceFilter();
                TestZhNames();
                TestAppLog(root);
                TestWorldBackup(root);
                TestExperimentalTools(root);
            }
            catch (Exception ex)
            {
                Fail("自检崩溃", ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                Lines.Add("");
                Lines.Add(string.Format("=== 结果：{0} 通过，{1} 失败 ===", _pass, _fail));
                if (root != null) TryDelete(root);
            }

            Write(logPath);
            return _fail == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------ 用例

        private static void TestExperimentalTools(string root)
        {
            string dir = Path.Combine(root, "experimental");
            Directory.CreateDirectory(dir);
            var topics = HelpLibrary.Read();
            Ok("教程内置于程序并按难度排列", topics.Count >= 12 && topics.Select(topic => topic.Level).Distinct()
                .SequenceEqual(Enumerable.Range(0, HelpLibrary.Levels.Length)) &&
                topics.All(topic => topic.Steps.Count >= 2), topics.Count + " 篇");

            string plugin = Path.Combine(dir, "plugin.json");
            File.WriteAllText(plugin, "{\"ApiVersion\":1,\"Id\":\"test.example\",\"Name\":\"示例\",\"Version\":\"1.0\",\"Operations\":[\"launcher.info\"]}");
            var declared = LauncherPlugins.Read(plugin);
            string api = LauncherPlugins.Invoke(declared.Operations.Single(), new Config(), null);
            Ok("声明式插件清单与 API 响应", declared.Id == "test.example" && api.Contains("X Craft Launcher"), declared.Name);
            File.WriteAllText(plugin, File.ReadAllText(plugin).Replace("launcher.info", "unknown"));
            bool rejected = false;
            try { LauncherPlugins.Read(plugin); } catch (InvalidDataException) { rejected = true; }
            Ok("插件拒绝未注册方法", rejected, "unknown");
            string nativePackage = Path.Combine(dir, "native.xclplugin");
            MakeZip(nativePackage, new Dictionary<string, string>
            {
                ["plugin.json"] = "{\"id\":\"test.native\",\"entry\":\"sample.exe\"," +
                    "\"permissions\":[\"instances.read\",\"launch.modify\"]}",
                ["sample.exe"] = "manifest fixture"
            });
            var native = ExecutablePlugin.Inspect(nativePackage);
            Ok("EXE 插件只批准受支持的读取权限", native.Entry == "sample.exe" &&
                native.SupportedPermissions.SequenceEqual(new[] { "instances.read" }), native.Id);
            string dllPackage = Path.Combine(dir, "reference.xclplugin");
            MakeZip(dllPackage, new Dictionary<string, string>
            {
                ["plugin.json"] = "{\"id\":\"test.reference\",\"entry\":\"plugin.dll\",\"version\":\"1.0.0\",\"permissions\":[\"instances.read\"]}",
                ["plugin.dll"] = "manifest fixture"
            });
            var workerPlugin = ExecutablePlugin.Inspect(dllPackage);
            Ok("参考版 DLL 插件识别入口和授权", workerPlugin.IsDll &&
                workerPlugin.SupportedPermissions.SequenceEqual(new[] { "instances.read" }), workerPlugin.Id);

            string package = Path.Combine(dir, "preview.msix");
            MakeZip(package, new Dictionary<string, string>
            {
                ["AppxManifest.xml"] = "<Package xmlns=\"urn:test\"><Identity Name=\"Microsoft.MinecraftWindowsBeta\" " +
                    "Version=\"1.0.0.0\" ProcessorArchitecture=\"x64\" /></Package>"
            });
            var installer = BedrockLibrary.ReadInstaller(package);
            Ok("基岩版安装包识别渠道和版本", installer.Label == "Preview · 1.0.0.0 · x64", installer.Label);
            var installed = BedrockLibrary.ParsePackages("[{\"Family\":\"Microsoft.MinecraftUWP_test\",\"Application\":\"App\",\"Version\":\"1.0\"}]");
            Ok("基岩版注册信息解析", installed.Count == 1 && installed[0].Channel == "正式版", installed.Single().Label);
            var history = BedrockLibrary.ParseHistory("{\"articles\":[" +
                "{\"title\":\"Bedrock Edition 26.1\",\"html_url\":\"https://feedback.minecraft.net/hc/en-us/articles/123\"}," +
                "{\"title\":\"Minecraft Java\",\"html_url\":\"https://feedback.minecraft.net/hc/en-us/articles/789\"}," +
                "{\"title\":\"Bedrock Edition 26.2\",\"html_url\":\"https://example.invalid/item\"}]," +
                "\"next_page\":\"next\"}", false, 2);
            Ok("基岩版历史过滤 Java 和非官方链接", history.Items.Count == 1 && history.NextOffset == 3, history.Items.Single().Title);
            Ok("安装包限定到商店分发 HTTPS 域", BedrockLibrary.IsStoreDownload(new Uri("https://tlu.dl.delivery.mp.microsoft.com/path")) &&
                !BedrockLibrary.IsStoreDownload(new Uri("https://delivery.mp.microsoft.com.example.invalid/path")) &&
                !BedrockLibrary.IsStoreDownload(new Uri("http://tlu.dl.delivery.mp.microsoft.com/path")), "Store CDN");
            var historical = BedrockHistoricalCatalog.ParseCatalog("[[\"1.16.0.2\",\"8ecef46e-e8be-473c-bfe3-db35ef3c173d\",0]," +
                "[\"1.20.30.22\",\"add1c794-7d42-4c02-b3eb-b7d3a9f5bfd9\",2],[\"broken\",\"bad\",0]]");
            Ok("基岩版历史目录按版本排序并验证标识", historical.Count == 2 && historical[0].Channel == 2 &&
                historical[1].Name == "1.16.0.2", historical[0].Label);
            var releaseRecord = BedrockHistoricalCatalog.ParseFileInfo("{\"binaries\":{\"arch\":{\"x64\":{\"appx\":{" +
                "\"file_name\":\"Microsoft.MinecraftUWP_1.16.2.0_x64__8wekyb3d8bbwe.Appx\",\"file_size\":299815320," +
                "\"file_hash\":\"" + new string('a', 64) + "\",\"revision\":1}}}}}", "x64");
            Ok("历史目录定位签名包版本和架构", releaseRecord.Entry.Size == 299815320 &&
                releaseRecord.Entry.PackageVersion.ToString() == "1.16.2.0", releaseRecord.Entry.Architecture);
            var historicalUrls = BedrockHistoricalCatalog.ReadFileLocations("<Package><FileLocation><Url>http://tlu.dl.delivery.mp.microsoft.com/one</Url>" +
                "<FileDigest>legacy-file</FileDigest></FileLocation><FileLocation><Url>https://example.invalid/two</Url>" +
                "<FileDigest>untrusted</FileDigest></FileLocation></Package>");
            Ok("旧版公开分发只接受 Microsoft 对应域名", historicalUrls.Count == 1 &&
                BedrockLibrary.IsHistoricalDelivery(historicalUrls[0].Url), historicalUrls[0].Url.Host);

            string workspaceFile = Path.Combine(dir, "options.txt");
            File.WriteAllText(workspaceFile, "a=1\r\nb=2\r\n", new UTF8Encoding(true));
            var workbench = new WorkbenchDocument(workspaceFile);
            bool showsDiff = WorkbenchDocument.Diff(workbench.Text, "a=1\nb=3\n").Contains("- b=2");
            workbench.Apply("a=1\nb=3\n");
            bool applied = File.ReadAllText(workspaceFile) == "a=1\r\nb=3\r\n" && File.Exists(workbench.BackupPath);
            workbench.Undo();
            Ok("AI 工作台差异、备份和撤销", showsDiff && applied && File.ReadAllText(workspaceFile) == "a=1\r\nb=2\r\n" &&
                File.ReadAllBytes(workspaceFile)[0] == 0xef, "保留 UTF-8 BOM 与 CRLF");
            File.WriteAllText(workspaceFile, "external");
            rejected = false;
            try { workbench.Apply("proposal"); } catch (IOException) { rejected = true; }
            Ok("AI 工作台拒绝覆盖外部更新", rejected && File.ReadAllText(workspaceFile) == "external", "external");
            string secondFile = Path.Combine(dir, "pack.mcmeta");
            File.WriteAllText(secondFile, "original");
            var project = new WorkbenchProject(new[] { workspaceFile, secondFile });
            var drafts = project.ParseDraft("{\"plan\":[\"同步配置\"],\"files\":[" +
                "{\"id\":1,\"text\":\"first\"},{\"id\":2,\"text\":\"second\"}]}", out var steps);
            string savedTask = Path.Combine(dir, "task.xcltask");
            File.WriteAllText(savedTask, Json.Ser.Serialize(new WorkbenchSavedTask
            {
                Task = "同步配置", Plan = steps.Single(),
                Files = drafts.Select(item => new WorkbenchSavedFile
                {
                    Path = item.Key.Path, Original = item.Key.Text, Draft = item.Value, Include = true
                }).ToList()
            }));
            var resumed = WorkbenchSavedTask.Load(savedTask);
            Ok("AI 项目任务保存所选文件和草稿", resumed.Files.Count == 2 &&
                resumed.Files.All(file => file.Include) && resumed.Files.Any(file => file.Path == secondFile && file.Draft == "second"), resumed.Task);
            project.Apply(drafts);
            bool batchApplied = File.ReadAllText(workspaceFile) == "first" && File.ReadAllText(secondFile) == "second";
            project.Undo();
            Ok("AI 项目任务跨文件应用并撤销", batchApplied && steps.SequenceEqual(new[] { "同步配置" }) &&
                File.ReadAllText(workspaceFile) == "external" && File.ReadAllText(secondFile) == "original", "两份本地文本");
            rejected = false;
            try { project.ParseDraft("{\"files\":[{\"id\":3,\"text\":\"injected\"}]}", out _); }
            catch (InvalidDataException) { rejected = true; }
            Ok("AI 项目任务拒绝越过用户选择的文件", rejected, "未知文件 ID");

            var name = new NbtTag { Name = "LevelName", Type = NbtType.String, Value = "测试\0🌎" };
            var rootTag = new NbtTag { Type = NbtType.Compound, Name = "", Value = new List<NbtTag> { name } };
            string level = Path.Combine(dir, "level.dat");
            using (var stream = new GZipStream(File.Create(level), CompressionMode.Compress)) NbtDocument.WriteTree(stream, rootTag);
            var nbt = new NbtDocument(level);
            bool original = Equals(nbt.Root.Child("LevelName").Value, name.Value);
            nbt.Root.Child("LevelName").Edit("已修改");
            string savedBackup = nbt.SaveCopy(level);
            Ok("Java NBT 修改、原编码与备份", original && Equals(new NbtDocument(level).Root.Child("LevelName").Value, "已修改") &&
                Equals(new NbtDocument(savedBackup).Root.Child("LevelName").Value, name.Value), "gzip 与 Java modified UTF-8");

            var packed = new long[37];
            packed[0] = 129;
            var worldSurface = new NbtTag { Name = "WORLD_SURFACE", Type = NbtType.Longs, Value = packed };
            var heightmaps = new NbtTag { Name = "Heightmaps", Type = NbtType.Compound, Value = new List<NbtTag> { worldSurface } };
            var version = new NbtTag { Name = "DataVersion", Type = NbtType.Int, Value = 3465 };
            var chunk = new NbtTag { Name = "", Type = NbtType.Compound, Value = new List<NbtTag> { heightmaps, version } };
            string region = Path.Combine(dir, "region");
            Directory.CreateDirectory(region);
            using (var bytes = new MemoryStream())
            {
                NbtDocument.WriteTree(bytes, chunk);
                using (var file = new BinaryWriter(File.Create(Path.Combine(region, "r.-1.0.mca"))))
                {
                    file.BaseStream.SetLength(3 * 4096);
                    file.BaseStream.Position = 31 * 4;
                    file.Write(new byte[] { 0, 0, 2, 1 });
                    file.BaseStream.Position = 8192;
                    int size = (int)bytes.Length + 1;
                    file.Write(new byte[] { (byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size, 3 });
                    file.Write(bytes.ToArray());
                }
            }
            var map = WorldHeightmap.Render(dir, "", -1, 0, 1, CancellationToken.None);
            int edge = map.Image.PixelWidth;
            Ok("Anvil 二维地图读取负坐标区块", map.Chunks == 1 && map.Unreadable == 0 &&
                map.Elevation[(0 - map.OriginZ) * edge + (-16 - map.OriginX)] == 64, "(-16, 64, 0)");
        }

        private static void TestWorldBackup(string root)
        {
            string saves = Path.Combine(root, "world-backup", "saves");
            string world = Path.Combine(saves, "Original");
            Directory.CreateDirectory(Path.Combine(world, "region"));
            File.WriteAllText(Path.Combine(world, "level.dat"), "level");
            File.WriteAllText(Path.Combine(world, "session.lock"), "lock");
            File.WriteAllText(Path.Combine(world, "region", "r.0.0.mca"), "region");
            string zip = Path.Combine(root, "world-backup.zip");
            WorldBackup.Export(world, zip);
            WorldBackup.Import(zip, saves, "Restored");
            string restored = Path.Combine(saves, "Restored");
            Ok("世界备份与新目录导入", File.ReadAllText(Path.Combine(restored, "level.dat")) == "level" &&
                File.ReadAllText(Path.Combine(restored, "region", "r.0.0.mca")) == "region", restored);
            Ok("世界备份排除运行锁", !File.Exists(Path.Combine(restored, "session.lock")), "session.lock");
            bool rejected = false;
            try { WorldBackup.Import(zip, saves, "Original"); }
            catch (IOException) { rejected = true; }
            Ok("导入世界保留已有同名存档", rejected && File.ReadAllText(Path.Combine(world, "level.dat")) == "level", world);
            string unsafeZip = Path.Combine(root, "unsafe-world.zip");
            MakeZip(unsafeZip, new Dictionary<string, string> { { "world/level.dat", "level" }, { "world/../escape.txt", "unsafe" } });
            rejected = false;
            try { WorldBackup.Import(unsafeZip, saves, "Unsafe"); }
            catch (InvalidDataException) { rejected = true; }
            Ok("世界导入拒绝越界路径", rejected && !Directory.Exists(Path.Combine(saves, "Unsafe")), "world/../escape.txt");
        }

        private static void TestMrpack(string root)
        {
            string dir = Path.Combine(root, "mrpack");
            string pack = Path.Combine(dir, "Fancy Pack (fabric).mrpack");

            var index = @"{
  ""formatVersion"": 1,
  ""game"": ""minecraft"",
  ""versionId"": ""1.0.0"",
  ""name"": ""测试整合包"",
  ""files"": [
    { ""path"": ""mods/jei.jar"", ""hashes"": { ""sha1"": ""1111111111111111111111111111111111111111"" },
      ""fileSize"": 10, ""downloads"": [ ""https://example.invalid/jei.jar"" ], ""env"": { ""client"": ""required"" } },
    { ""path"": ""mods/server-only.jar"", ""hashes"": { ""sha1"": ""2222222222222222222222222222222222222222"" },
      ""downloads"": [ ""https://example.invalid/s.jar"" ], ""env"": { ""client"": ""unsupported"" } },
    { ""path"": ""config/optional.json"", ""hashes"": { ""sha1"": ""3333333333333333333333333333333333333333"" },
      ""downloads"": [ ""https://example.invalid/o.json"" ], ""env"": { ""client"": ""optional"" } }
  ],
  ""dependencies"": { ""minecraft"": ""1.21.1"", ""fabric-loader"": ""0.16.5"" }
}";

            MakeZip(pack, new Dictionary<string, string>
            {
                { "modrinth.index.json", index },
                { "overrides/mods/embedded.jar", "jar" },
                { "overrides/config/test.toml", "x=1" },
                { "client-overrides/config/client.toml", "y=2" }
            });

            ModpackInfo info = ModpackInstaller.Analyze(pack);
            Ok("mrpack 识别", info.Kind == ModpackKind.Modrinth, info.KindName);
            Ok("mrpack 游戏版本", info.GameVersion == "1.21.1", info.GameVersion);
            Ok("mrpack 加载器", info.Loader == LoaderKind.Fabric && info.LoaderVersion == "0.16.5", info.LoaderText);
            Ok("mrpack 跳过 server-only 文件", info.Files.Count == 2, info.Files.Count + " / 声明 " + info.DeclaredFiles);
            Ok("mrpack 认出 overrides", info.HasOverrides && info.HasClientOverrides,
                string.Format("overrides={0} client-overrides={1}", info.HasOverrides, info.HasClientOverrides));
            Ok("mrpack 文件名清洗", ModpackInstaller.SanitizeName(info.Name) == "测试整合包",
                ModpackInstaller.SanitizeName(info.Name));

            // 覆写落地
            string instance = Path.Combine(dir, "instances", "inst1");
            using (var zip = ZipFile.OpenRead(pack))
            {
                ModpackInstaller.ExtractPrefix(zip, info.BaseFolder + "overrides/", instance,
                    CancellationToken.None, null, null);
                ModpackInstaller.ExtractPrefix(zip, info.BaseFolder + "client-overrides/", instance,
                    CancellationToken.None, null, null);
            }
            Ok("mrpack 覆写文件落地",
                File.Exists(Path.Combine(instance, "mods", "embedded.jar")) &&
                File.Exists(Path.Combine(instance, "config", "test.toml")) &&
                File.Exists(Path.Combine(instance, "config", "client.toml")),
                instance);
            Ok("路径穿越拦截", !ModpackInstaller.IsInside(instance, Path.Combine(instance, "..", "evil.txt")),
                "…/../evil.txt 被拦");
        }

        private static void TestMrpackNested(string root)
        {
            string dir = Path.Combine(root, "nested");
            string pack = Path.Combine(dir, "nested.mrpack");
            MakeZip(pack, new Dictionary<string, string>
            {
                {
                    "MyPack/modrinth.index.json",
                    @"{ ""name"": ""嵌套包"", ""files"": [], ""dependencies"": { ""minecraft"": ""1.20.1"", ""forge"": ""47.2.0"" } }"
                },
                { "MyPack/overrides/config/a.toml", "a=1" }
            });

            ModpackInfo info = ModpackInstaller.Analyze(pack);
            Ok("嵌套目录识别", info.Kind == ModpackKind.Modrinth && info.BaseFolder == "MyPack/",
                info.KindName + " base=" + info.BaseFolder);
            Ok("嵌套包 Forge 依赖", info.Loader == LoaderKind.Forge && info.LoaderVersion == "47.2.0", info.LoaderText);
            Ok("嵌套包 overrides 前缀", info.HasOverrides, info.BaseFolder + "overrides/");
        }

        private static void TestCurseForgeZip(string root)
        {
            string dir = Path.Combine(root, "cf");
            string pack = Path.Combine(dir, "cf-pack.zip");
            MakeZip(pack, new Dictionary<string, string>
            {
                {
                    "manifest.json",
                    @"{ ""name"": ""CF 测试包"", ""minecraft"": { ""version"": ""1.20.1"",
                         ""modLoaders"": [ { ""id"": ""forge-47.2.0"", ""primary"": true } ] },
                       ""files"": [ { ""projectID"": 238222, ""fileID"": 4500000, ""required"": true } ] }"
                },
                { "overrides/config/cf.toml", "cf=1" }
            });

            ModpackInfo info = ModpackInstaller.Analyze(pack);
            Ok("CurseForge 识别", info.Kind == ModpackKind.CurseForge, info.KindName);
            Ok("CurseForge 版本", info.GameVersion == "1.20.1", info.GameVersion);
            Ok("CurseForge 加载器", info.Loader == LoaderKind.Forge && info.LoaderVersion == "47.2.0", info.LoaderText);
            Ok("CurseForge 文件清单", info.Files.Count == 1 && info.Files[0].CurseForgeProjectId == 238222,
                info.Files.Count + " 项");
            Ok("CurseForge overrides", info.HasOverrides, info.BaseFolder + "overrides/");
        }

        private static void TestPlainClientZip(string root)
        {
            string dir = Path.Combine(root, "plain");
            string pack = Path.Combine(dir, "client.zip");
            MakeZip(pack, new Dictionary<string, string>
            {
                { "versions/1.16.5/1.16.5.json", @"{ ""id"": ""1.16.5"", ""mainClass"": ""net.minecraft.client.main.Main"" }" },
                { "mods/foo.jar", "jar" }
            });

            ModpackInfo info = ModpackInstaller.Analyze(pack);
            Ok("客户端压缩包识别", info.Kind == ModpackKind.PlainClient, info.KindName);
            Ok("客户端压缩包版本", info.ClientVersionId == "1.16.5", info.ClientVersionId ?? "null");

            string mc = Path.Combine(dir, "mc");
            var installed = ModpackInstaller.InstallAsync(pack, info, mc, null, false, null,
                    m => Lines.Add("    " + m), (p, t) => { }, CancellationToken.None)
                .GetAwaiter().GetResult();
            Ok("客户端压缩包落地",
                System.IO.File.Exists(Path.Combine(mc, "versions", "1.16.5", "1.16.5.json")) &&
                System.IO.File.Exists(Path.Combine(mc, "mods", "foo.jar")),
                "解压到 " + mc + "，版本 " + installed.VersionId);
        }

        private static void TestDependencies()
        {
            var roots = new List<ResolvedFile>
            {
                MakeFile("A", "A.jar", "B"),
                MakeFile("B", "B.jar", "C"),
                MakeFile("C", "C.jar", null)
            };
            roots[2].Dependencies.Add(new ModDependency { ProjectId = "D", Type = "optional" });
            roots[2].Dependencies.Add(new ModDependency { ProjectId = "A", Type = "required" });

            var pool = new Dictionary<string, ResolvedFile>(StringComparer.OrdinalIgnoreCase)
            {
                { "A", MakeFile("A", "A.jar", null) },
                { "B", MakeFile("B", "B.jar", null) },
                { "C", MakeFile("C", "C.jar", null) },
                { "D", MakeFile("D", "D.jar", null) }
            };
            Func<string, ResolvedFile> resolver = id =>
            {
                ResolvedFile f;
                return pool.TryGetValue(id, out f) ? f : null;
            };

            var required = ModInstaller.ExpandDependencies(roots, resolver, false, null);
            var withOptional = ModInstaller.ExpandDependencies(roots, resolver, true, null);

            Ok("依赖闭包（required）", required.Count == 3, required.Count + " 个：" +
                string.Join(",", required.Select(f => f.ProjectId)));
            Ok("依赖闭包（含 optional）", withOptional.Count == 4, withOptional.Count + " 个");
            Ok("依赖环不死循环", required.Select(f => f.ProjectId).Distinct().Count() == required.Count, "无重复");
            Ok("子目录（Mod）", ModInstaller.SubDirOf("mod") == "mods" &&
                                 ModInstaller.SubDirOf("shader") == "shaderpacks" &&
                                 ModInstaller.SubDirOf("datapack") == "datapacks", "mods / shaderpacks / datapacks");
            Ok("版本隔离路径",
                ModInstaller.TargetDir(@"C:\mc", "mod", true, "1.21.1-Fabric") ==
                @"C:\mc\versions\1.21.1-Fabric\mods" &&
                ModInstaller.TargetDir(@"C:\mc", "mod", false, "1.21.1") == @"C:\mc\mods",
                "隔离开 → versions/<id>/mods");
        }

        private static void TestGameDirectoryCreation(string root)
        {
            string primary = Path.Combine(root, "portable", ".minecraft");
            string backup = Path.Combine(root, "fallback", ".minecraft");
            var config = Json.Ser.Deserialize<Config>("{}");
            config.MigrateGameDirs(primary, backup);
            Ok("启动默认不创建 .minecraft",
                !Directory.Exists(primary) && !Directory.Exists(backup) && config.GameDir == primary,
                "安装时仍可选主目录");

            config.CreateLauncherGameDirOnStartup = true;
            config.MigrateGameDirs(primary, backup);
            Ok("开启时创建主目录", Directory.Exists(primary) && !Directory.Exists(backup), "仅主目录");

            string local = Path.Combine(primary, "local.txt");
            File.WriteAllText(local, "test");
            config.CreateLauncherGameDirOnStartup = false;
            config.MigrateGameDirs(primary, backup);
            Ok("关闭时保留已有主目录", File.Exists(local), "保留本地文件");
        }

        private static void TestIntegrityAndClasspath(string root)
        {
            string mc = Path.Combine(root, "mc");
            string versionId = "1.21.1-selftest";
            string versionDir = Path.Combine(mc, "versions", versionId);
            Directory.CreateDirectory(versionDir);

            var json = @"{
  ""id"": """ + versionId + @""",
  ""type"": ""release"",
  ""mainClass"": ""net.minecraft.client.main.Main"",
  ""assets"": ""selftest"",
  ""assetIndex"": { ""id"": ""selftest"", ""url"": ""https://example.invalid/index.json"" },
  ""libraries"": [
    { ""name"": ""com.example:lib-a:1.0"", ""downloads"": { ""artifact"": {
        ""path"": ""com/example/lib-a/1.0/lib-a-1.0.jar"", ""url"": ""https://example.invalid/a.jar"", ""size"": 1 } } },
    { ""name"": ""com.example:lib-b:1.0"", ""downloads"": { ""artifact"": {
        ""path"": ""com/example/lib-b/1.0/lib-b-1.0.jar"", ""url"": ""https://example.invalid/b.jar"", ""size"": 1 } } }
  ],
  ""arguments"": {
    ""jvm"": [ ""-Djava.library.path=${natives_directory}"", ""-cp"", ""${classpath}"" ],
    ""game"": [ ""--username"", ""${auth_player_name}"", ""--version"", ""${version_name}"" ]
  }
}";
            File.WriteAllText(Path.Combine(versionDir, versionId + ".json"), json);

            string libA = Path.Combine(mc, "libraries", "com", "example", "lib-a", "1.0", "lib-a-1.0.jar");
            Directory.CreateDirectory(Path.GetDirectoryName(libA));
            File.WriteAllText(libA, "jar");

            IntegrityReport report = VersionIntegrity.Check(mc, versionId, true, false);
            Ok("完整性：缺库计数", report.MissingLibraries == 1 && report.TotalLibraries == 2,
                report.Summary);
            Ok("完整性：缺 jar / 索引", report.MissingClientJar && report.MissingAssetIndex, report.Summary);
            Ok("完整性：修复任务", report.Jobs.Count == 2, report.Jobs.Count + " 个待补文件（库 + 索引）");

            // 补齐后应只剩 jar / 索引缺失
            string libB = Path.Combine(mc, "libraries", "com", "example", "lib-b", "1.0", "lib-b-1.0.jar");
            Directory.CreateDirectory(Path.GetDirectoryName(libB));
            File.WriteAllText(libB, "jar");
            VersionSpec spec = VersionSpec.Load(mc, versionId);
            Ok("版本 json 解析", spec.MainClass == "net.minecraft.client.main.Main" && spec.Libraries.Count == 2,
                spec.MainClass);

            string fakeJava = Path.Combine(root, "javaw.exe");
            File.WriteAllText(fakeJava, "");

            var cfg = new Config
            {
                GameDir = mc,
                MaxMemoryMb = 2048,
                VersionIsolation = true,
                JvmArgs = "",
                GameArgs = ""
            };
            var version = new GameVersion { Id = versionId, DirPath = versionDir, Type = "release" };
            LaunchPlan plan = Launcher.Build(cfg, version, fakeJava, null, m => { });

            bool hasLibA = plan.CommandLine.IndexOf("lib-a-1.0.jar", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasMain = plan.Args.Contains("net.minecraft.client.main.Main");
            bool isolated = plan.WorkDir.Replace('/', '\\').EndsWith(@"versions\" + versionId, StringComparison.OrdinalIgnoreCase);
            Ok("classpath 拼装", hasLibA, "命令行含 lib-a-1.0.jar");
            Ok("主类进参数", hasMain, "net.minecraft.client.main.Main");
            Ok("版本隔离 gameDir", isolated, plan.WorkDir);

            string optionsPath = Path.Combine(plan.WorkDir, "options.txt");
            Launcher.PrepareFirstLaunchOptions(plan);
            var firstOptions = File.ReadAllLines(optionsPath);
            Ok("首次启动选项", firstOptions.Contains("lang:zh_cn") && firstOptions.Contains("onboardAccessibility:false"),
                "简体中文，直接进入主菜单");
            string customOptions = "lang:ja_jp\nonboardAccessibility:true\n";
            File.WriteAllText(optionsPath, customOptions);
            Launcher.PrepareFirstLaunchOptions(plan);
            Ok("保留已有游戏选项", File.ReadAllText(optionsPath) == customOptions, "未覆盖玩家设置");

            LaunchPlan autoPlan = Launcher.Build(cfg, version, fakeJava, null, m => { }, 6144, 21, true);
            Ok("自动内存进命令行",
                autoPlan.Args.Contains("-Xmx6144M") && autoPlan.Args.Contains("-XX:+ParallelRefProcEnabled"),
                "-Xmx6144M + Java 17+ 那套 G1 参数");
            LaunchPlan manualNoGc = Launcher.Build(cfg, version, fakeJava, null, m => { }, 0, 8, false);
            Ok("手动值 + 关 GC",
                manualNoGc.Args.Contains("-Xmx2048M") && !manualNoGc.Args.Any(a => a.StartsWith("-XX:+")),
                "回落到配置里的 2048 MB，无任何 -XX 开关");

            string localSha1 = ModpackInstaller.Sha1Of(Path.Combine(versionDir, versionId + ".json"));
            string detail1;
            var same = VersionIntegrity.CompareJsonSha1(mc, versionId, localSha1, out detail1);
            string detail2;
            var diff = VersionIntegrity.CompareJsonSha1(mc, versionId,
                "deadbeefdeadbeefdeadbeefdeadbeefdeadbeef", out detail2);
            Ok("版本更新检测（一致）", same == VersionState.Current, detail1);
            Ok("版本更新检测（不一致 → 建议重装）", diff == VersionState.Outdated, detail2);
        }

        // ------------------------------------------------------------ 本轮新增用例

        private static void TestModScan(string root)
        {
            string dir = Path.Combine(root, "modscan");
            string mods = Path.Combine(dir, "mods");
            Directory.CreateDirectory(mods);

            MakeZip(Path.Combine(mods, "fabric-api-0.90.0.jar"), new Dictionary<string, string>
            {
                {
                    "fabric.mod.json",
                    @"{ ""id"": ""fabric-api"", ""name"": ""Fabric API"", ""version"": ""0.90.0+1.20.1"",
                        ""depends"": { ""minecraft"": ""1.20.1"" } }"
                },
                { "META-INF/MANIFEST.MF", "Manifest-Version: 1.0" }
            });

            MakeZip(Path.Combine(mods, "jei-1.20.1.jar"), new Dictionary<string, string>
            {
                {
                    "META-INF/mods.toml",
                    "modLoader=\"javafml\"\nloaderVersion=\"[47,)\"\n[[mods]]\nmodId=\"jei\"\nversion=\"15.2.0.27\"\ndisplayName=\"Just Enough Items\"\n[[dependencies.jei]]\n    modId=\"minecraft\"\n    versionRange=\"[1.20.1,1.21)\"\n    mandatory=true\n"
                }
            });

            MakeZip(Path.Combine(mods, "oldmod.jar"), new Dictionary<string, string>
            {
                { "mcmod.info", @"[ { ""modid"": ""oldmod"", ""name"": ""Old Mod"", ""version"": ""1.0"", ""mcversion"": ""1.12.2"" } ]" }
            });

            System.IO.File.WriteAllText(Path.Combine(mods, "broken.jar"), "not a zip at all");

            var list = ModScanner.Scan(mods);
            Ok("模组扫描数量", list.Count == 4, list.Count + " 个 jar（含一个坏 jar）");

            InstalledMod fabric = list.FirstOrDefault(m => m.FileName.StartsWith("fabric-api"));
            Ok("Fabric 元数据", fabric != null && fabric.Name == "Fabric API" &&
                                fabric.Version == "0.90.0+1.20.1" && fabric.Loader == "Fabric" &&
                                fabric.RequiresMc == "1.20.1",
                fabric == null ? "null" : fabric.Name + " / " + fabric.Version + " / " + fabric.RequiresMc);

            InstalledMod forge = list.FirstOrDefault(m => m.FileName.StartsWith("jei"));
            Ok("Forge mods.toml 元数据", forge != null && forge.Name == "Just Enough Items" &&
                                        forge.Version == "15.2.0.27" && forge.Loader == "Forge",
                forge == null ? "null" : forge.Name + " / " + forge.Version);

            InstalledMod old = list.FirstOrDefault(m => m.FileName.StartsWith("oldmod"));
            Ok("mcmod.info 元数据", old != null && old.Name == "Old Mod" && old.RequiresMc == "1.12.2",
                old == null ? "null" : old.Name + " / " + old.RequiresMc);

            InstalledMod broken = list.FirstOrDefault(m => m.FileName.StartsWith("broken"));
            Ok("坏 jar 不崩", broken != null && !string.IsNullOrEmpty(broken.Note), broken?.Note ?? "null");

            string disabledPath;
            bool off = ModScanner.SetEnabled(fabric, false, out disabledPath);
            var afterDisable = ModScanner.Scan(mods);
            InstalledMod disabled = afterDisable.FirstOrDefault(m => m.FileName.StartsWith("fabric-api"));
            Ok("禁用 = 改扩展名 .disabled",
                off && disabledPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) &&
                System.IO.File.Exists(disabledPath) && disabled != null && !disabled.Enabled,
                disabledPath);

            bool back = ModScanner.SetEnabled(disabled, true, out disabledPath);
            Ok("重新启用", back && System.IO.File.Exists(disabledPath) && !disabledPath.EndsWith(".disabled"),
                disabledPath);

            bool deleted = ModScanner.Delete(forge);
            Ok("删除模组", deleted && !System.IO.File.Exists(forge.FilePath) &&
                          ModScanner.Scan(mods).Count == 3, "删掉 jei 后剩 3 个");

            string modsDir = ModScanner.ModsDir(dir);
            Ok("mods 目录解析", modsDir == Path.Combine(dir, "mods"), modsDir);
        }

        private static void TestExport(string root)
        {
            string mc = Path.Combine(root, "export-mc");
            string vid = "1.20.1-forge-47";
            string vdir = Path.Combine(mc, "versions", vid);
            Directory.CreateDirectory(vdir);

            System.IO.File.WriteAllText(Path.Combine(vdir, vid + ".json"),
                @"{ ""id"": """ + vid + @""", ""inheritsFrom"": ""1.20.1"",
                     ""libraries"": [ { ""name"": ""net.minecraftforge:forge:1.20.1-47.2.0"" },
                                      { ""name"": ""net.minecraft:client:1.20.1"" } ] }");
            System.IO.File.WriteAllText(Path.Combine(vdir, vid + ".jar"), "jar");

            Directory.CreateDirectory(Path.Combine(vdir, "mods"));
            System.IO.File.WriteAllText(Path.Combine(vdir, "mods", "a.jar"), "ja");
            System.IO.File.WriteAllText(Path.Combine(vdir, "mods", "b.jar.disabled"), "jb");

            Directory.CreateDirectory(Path.Combine(vdir, "config"));
            System.IO.File.WriteAllText(Path.Combine(vdir, "config", "x.toml"), "x=1");
            System.IO.File.WriteAllText(Path.Combine(vdir, "options.txt"), "fov:0.5");

            Directory.CreateDirectory(Path.Combine(vdir, "saves", "world"));
            System.IO.File.WriteAllText(Path.Combine(vdir, "saves", "world", "level.dat"), "dat");
            Directory.CreateDirectory(Path.Combine(vdir, "resourcepacks"));
            System.IO.File.WriteAllText(Path.Combine(vdir, "resourcepacks", "p.zip"), "zip");

            string zipPath = Path.Combine(root, "export", "inst.zip");
            var options = new ExportOptions();
            ExportResult result = InstanceExporter.Export(mc, vid, true, zipPath, options, null);
            var entries = InstanceExporter.ListEntries(zipPath);

            Ok("导出条目数一致", result.EntryCount == entries.Count && entries.Count >= 6,
                result.EntryCount + " 条：" + string.Join(", ", entries));
            Ok("导出含版本 json", entries.Contains("versions/" + vid + "/" + vid + ".json"), vid + ".json");
            Ok("导出含 mods（含 .disabled）",
                entries.Count(e => e.StartsWith("versions/" + vid + "/mods/", StringComparison.Ordinal)) == 2,
                string.Join(", ", entries.Where(e => e.Contains("/mods/"))));
            Ok("导出含 config", entries.Contains("versions/" + vid + "/config/x.toml"), "config/x.toml");
            Ok("导出含 manifest", entries.Contains("xcraft-export.json"), "xcraft-export.json");
            Ok("未勾存档就不含存档", !entries.Any(e => e.Contains("/saves/")), "saves 已排除");
            Ok("未勾资源包就不含资源包", !entries.Any(e => e.Contains("/resourcepacks/")), "resourcepacks 已排除");

            string loaderVersion, gameVersion;
            string loader = InstanceExporter.DescribeLoader(mc, vid, out loaderVersion, out gameVersion);
            Ok("加载器识别", loader == "Forge" && loaderVersion == "1.20.1-47.2.0" && gameVersion == "1.20.1",
                string.Format("{0} {1} / MC {2}", loader, loaderVersion, gameVersion));

            options.IncludeSaves = true;
            options.IncludeResourcePacks = true;
            ExportResult withSaves = InstanceExporter.Export(mc, vid, true,
                Path.Combine(root, "export", "inst-full.zip"), options, null);
            var entries2 = InstanceExporter.ListEntries(withSaves.Path);
            Ok("勾上存档 / 资源包后条目增加",
                entries2.Contains("versions/" + vid + "/saves/world/level.dat") &&
                entries2.Contains("versions/" + vid + "/resourcepacks/p.zip") &&
                withSaves.EntryCount == result.EntryCount + 2,
                result.EntryCount + " → " + withSaves.EntryCount);

            Ok("实例目录（隔离）", InstanceExporter.InstanceDir(mc, vid, true) == vdir &&
                                  InstanceExporter.InstanceDir(mc, vid, false) == mc,
                "隔离开 → versions/<id>");
        }

        private static void TestCrash(string root)
        {
            var memory = CrashAnalyzer.AnalyzeText(null,
                "Exception in thread \"main\" java.lang.OutOfMemoryError: Java heap space\n", null);
            Ok("崩溃判定：内存不足", memory.TopTitle == "内存不足", memory.TopTitle);

            var missing = CrashAnalyzer.AnalyzeText(null,
                "Missing or unsupported mandatory dependencies:\n\tMod ID: 'cloth-config', Requested by: 'modmenu'\n\tabc",
                null);
            Ok("崩溃判定：缺前置", missing.TopTitle == "缺少前置或与游戏版本不匹配",
                missing.TopTitle + " / 依据 " + missing.Findings[0].Detail);

            var javaOld = CrashAnalyzer.AnalyzeText(null,
                "Caused by: java.lang.UnsupportedClassVersionError: net/minecraft/client/main/Main " +
                "has been compiled by a more recent version of the Java Runtime (class file version 61.0)", null);
            Ok("崩溃判定：Java 版本不符", javaOld.TopTitle == "Java 版本太低（模组要求更高）", javaOld.TopTitle);

            var conflict = CrashAnalyzer.AnalyzeText(null,
                "Incompatible mods found!\n\tMod 'create' requires 'flywheel' version 0.6.x\n\tat net.fabricmc\n", null);
            Ok("崩溃判定：模组冲突", conflict.TopTitle == "模组之间不兼容",
                conflict.TopTitle + " / 依据 " + conflict.Findings[0].Detail);

            var gl = CrashAnalyzer.AnalyzeText(null,
                "[Render thread/INFO] GLFW error 65542: The driver does not appear to support OpenGL\n", null);
            Ok("崩溃判定：GL 初始化失败", gl.TopTitle.Contains("GL 初始化失败"), gl.TopTitle);

            var modCrash = CrashAnalyzer.AnalyzeText(null,
                "[Server thread/ERROR] Caught exception from create\njava.lang.NullPointerException\n", null);
            Ok("崩溃判定：某个模组崩了", modCrash.TopTitle == "某个模组导致游戏崩溃",
                modCrash.TopTitle + " / 依据 " + modCrash.Findings[0].Detail);

            var dup = CrashAnalyzer.AnalyzeText(null,
                "[main/WARN] Found a duplicate mod jei-15.2.0.27.jar at mods, mods\n", null);
            Ok("崩溃判定：模组重复", dup.TopTitle == "模组重复安装", dup.TopTitle);

            var hs = CrashAnalyzer.AnalyzeText(null, null,
                "# There is insufficient memory for the Java Runtime Environment to continue.\n" +
                "# The system is out of physical RAM or swap space\n");
            Ok("崩溃判定：虚拟机日志内存不足", hs.TopTitle == "内存不足", hs.TopTitle);

            var none = CrashAnalyzer.AnalyzeText(null, null, null);
            Ok("没有日志时给出说明", !none.HasSource && none.Text.Contains("没找到"), none.TopTitle);

            // 走真实目录：写一个 crash-reports + latest.log 再分析
            string instance = Path.Combine(root, "crash-inst");
            Directory.CreateDirectory(Path.Combine(instance, "crash-reports"));
            Directory.CreateDirectory(Path.Combine(instance, "logs"));
            System.IO.File.WriteAllText(Path.Combine(instance, "crash-reports", "crash-2026-10-29.txt"),
                "---- Minecraft Crash Report ----\nDescription: Rendering overlay\n" +
                "java.lang.OutOfMemoryError: Java heap space\n");
            System.IO.File.WriteAllText(Path.Combine(instance, "logs", "latest.log"),
                "[12:00:00] [main/INFO]: Loading 42 mods\n");
            var fromDir = CrashAnalyzer.Analyze(instance, root);
            Ok("崩溃分析：目录收集", fromDir.HasSource && fromDir.Sources.Count >= 2 &&
                                    fromDir.TopTitle == "内存不足",
                string.Join("、", fromDir.Sources) + " → " + fromDir.TopTitle);
            Ok("崩溃报告清单", CrashAnalyzer.ListCrashFiles(instance, root).Count == 1, "1 个 crash-report");
        }

        private static void TestJavaRequirement()
        {
            Ok("Java 要求：1.21.1 → 21", JdkInstaller.RequiredMajor("1.21.1") == 21,
                JdkInstaller.RequiredMajor("1.21.1").ToString());
            Ok("Java 要求：1.20.6 → 21", JdkInstaller.RequiredMajor("1.20.6") == 21,
                JdkInstaller.RequiredMajor("1.20.6").ToString());
            Ok("Java 要求：1.20.1 → 17", JdkInstaller.RequiredMajor("1.20.1") == 17,
                JdkInstaller.RequiredMajor("1.20.1").ToString());
            Ok("Java 要求：1.17.1 → 16", JdkInstaller.RequiredMajor("1.17.1") == 16,
                JdkInstaller.RequiredMajor("1.17.1").ToString());
            Ok("Java 要求：1.7.10 → 8", JdkInstaller.RequiredMajor("1.7.10") == 8,
                JdkInstaller.RequiredMajor("1.7.10").ToString());

            var pool = new List<JavaEntry>
            {
                new JavaEntry { Path = "j8", Major = 8 },
                new JavaEntry { Path = "j17", Major = 17 },
                new JavaEntry { Path = "j21", Major = 21 }
            };
            bool tooOld;
            Ok("Java 选择：精确匹配", JdkInstaller.Choose(pool, 17, out tooOld)?.Path == "j17",
                JdkInstaller.Choose(pool, 17, out tooOld)?.Path);
            Ok("Java 选择：取最小的更高版本", JdkInstaller.Choose(pool, 19, out tooOld)?.Path == "j21",
                JdkInstaller.Choose(pool, 19, out tooOld)?.Path);

            tooOld = false;
            var weak = JdkInstaller.Choose(new List<JavaEntry> { new JavaEntry { Path = "j8", Major = 8 } }, 17, out tooOld);
            Ok("Java 选择：只有低版本时标 tooOld", weak?.Path == "j8" && tooOld, "tooOld=" + tooOld);

            Ok("Java 选择：空列表", JdkInstaller.Choose(new List<JavaEntry>(), 17, out tooOld) == null, "null");
            Ok("Java 安装目录命名", JdkInstaller.JavaHomeFor(21).EndsWith(Path.Combine("runtime", "jdk21")),
                JdkInstaller.JavaHomeFor(21));
        }

        private static void TestLan(string root)
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            Ok("端口探测：监听中", LanHelper.Probe("127.0.0.1", port, 800), "端口 " + port);
            listener.Stop();
            Ok("端口探测：已关闭", !LanHelper.Probe("127.0.0.1", port, 400), "端口 " + port + " 连不上");
            Ok("本机 IPv4 列表非空", LanHelper.LocalIpv4().Count > 0, string.Join("、", LanHelper.LocalIpv4()));

            string instance = Path.Combine(root, "lan-inst");
            Directory.CreateDirectory(Path.Combine(instance, "logs"));
            System.IO.File.WriteAllText(Path.Combine(instance, "logs", "latest.log"),
                "[12:00:00] [Server thread/INFO]: Started serving on 54321\n");
            Ok("从 latest.log 认端口", LanHelper.DetectLanPort(instance) == 54321,
                (LanHelper.DetectLanPort(instance) ?? 0).ToString());

            string props = Path.Combine(root, "lan-props");
            Directory.CreateDirectory(props);
            System.IO.File.WriteAllText(Path.Combine(props, "server.properties"),
                "server-port=25566\nmotd=hi\n");
            Ok("从 server.properties 认端口", LanHelper.DetectLanPort(props) == 25566,
                (LanHelper.DetectLanPort(props) ?? 0).ToString());

            LanHint hint = LanHelper.Describe(instance);
            Ok("局域网提示成文", hint.HasPort && hint.Lines.Count >= 3, hint.Lines.Count + " 行");
        }

        // ------------------------------------------------------------ 内存：档位算法 / 持久化 / GC / 清理汇总

        private static void TestMemory(string root)
        {
            // ---- 档位算法：freeMB × 系数，向下取整到 4 的倍数
            int[] frees = { 4096, 8192, 16384 };
            MemoryTier[] tiers = { MemoryTier.Low, MemoryTier.Medium, MemoryTier.High };
            string[] names = { "低档", "中档", "高档" };

            for (int t = 0; t < tiers.Length; t++)
            {
                for (int f = 0; f < frees.Length; f++)
                {
                    int free = frees[f];
                    double factor = MemoryTuner.Factor(tiers[t]);
                    long expected = (long)Math.Floor(free * factor / 4.0) * 4;   // floor(free×系数/4)*4
                    int actual = MemoryTuner.XmxFromFree(free, tiers[t]);
                    Ok(string.Format("内存算法 {0} MB × {1}", free, names[t]), actual == expected,
                        string.Format("预期 {0}，实际 {1}（系数 {2}）", expected, actual, factor.ToString("0.0")));
                }
            }

            // ---- 下限 1024 与上限不超过 freeMB
            bool floored1;
            int tiny = MemoryTuner.XmxFromFree(1024, MemoryTier.Low, out floored1);
            Ok("内存下限：1024×低档兜到 1024", tiny == 1024 && floored1, "1024×0.3=307.2 → 1024");

            bool floored2;
            int edge = MemoryTuner.XmxFromFree(2048, MemoryTier.Medium, out floored2);
            Ok("内存下限：2048×中档正好 1024 不兜底", edge == 1024 && !floored2, "2048×0.5=1024");

            bool floored3;
            int capped = MemoryTuner.XmxFromFree(800, MemoryTier.Low, out floored3);
            Ok("内存上限：800 MB 时不超空闲本身", capped == 800 && floored3, "800×0.3=240 → 下限 1024 被 free 压回 800");

            bool floored4;
            int normal = MemoryTuner.XmxFromFree(16384, MemoryTier.High, out floored4);
            Ok("内存上限：高档正常路径不兜底", normal == 13104 && !floored4, "16384×0.8=13107.2 → 13104");

            // ---- 配置持久化：档位 / 物理内存不变就复用上次结果
            var cfg = new Config { AutoMemory = true, MemoryTierName = "medium" };
            MemoryPlan first = MemoryTuner.Recommend(cfg, 8192, 16384);
            Ok("配置持久化：首次算 8192×0.5 并写入", first.XmxMb == 4096 && !first.Reused && cfg.CachedXmxMb == 4096,
                "Xmx " + first.XmxMb + " MB，缓存档位 " + cfg.CachedXmxTier);

            MemoryPlan second = MemoryTuner.Recommend(cfg, 3000, 16384);
            Ok("配置持久化：同档位同物理内存复用", second.Reused && second.XmxMb == 4096,
                "这次可用只有 3000 MB，仍沿用 4096 MB");

            cfg.MemoryTierName = "high";
            MemoryPlan third = MemoryTuner.Recommend(cfg, 8192, 16384);
            Ok("配置持久化：档位变了重算", !third.Reused && third.XmxMb == 6552,
                "8192×0.8=6553.6 → 6552");

            MemoryPlan fourth = MemoryTuner.Recommend(cfg, 12000, 32768);
            Ok("配置持久化：物理内存变了重算", !fourth.Reused && fourth.XmxMb == 9600
                && cfg.CachedXmxTotalMb == 32768,
                string.Format("实际 Xmx {0}、reused {1}、缓存 {2}/{3}/{4}（12000×0.8=9600）",
                    fourth.XmxMb, fourth.Reused, cfg.CachedXmxMb, cfg.CachedXmxTier, cfg.CachedXmxTotalMb));

            // ---- GC 参数按 Java 大版本分支
            List<string> gc8 = MemoryTuner.GcArgs(8);
            List<string> gc17 = MemoryTuner.GcArgs(17);
            List<string> gc21 = MemoryTuner.GcArgs(21);
            Ok("GC 参数 Java 8",
                gc8.Count == 2 && gc8.Contains("-XX:+UseG1GC") && gc8.Contains("-XX:MaxGCPauseMillis=50")
                && !gc8.Contains("-XX:+ParallelRefProcEnabled"), string.Join(" ", gc8));
            Ok("GC 参数 Java 17",
                gc17.Count == 5 && gc17.Contains("-XX:+ParallelRefProcEnabled")
                && gc17.Contains("-XX:+DisableExplicitGC") && gc17.Contains("-XX:G1ReservePercent=20")
                && !gc17.Contains("-XX:G1NewSizePercent=20"), string.Join(" ", gc17));
            Ok("GC 参数 Java 21 与 17 同套",
                string.Join(" ", gc21) == string.Join(" ", gc17), string.Join(" ", gc21));

            string cmd8 = string.Join(" ", MemoryTuner.MemoryArgs(6144, 8, true));
            string cmd21 = string.Join(" ", MemoryTuner.MemoryArgs(6144, 21, true));
            Ok("命令行 Java 8 / 21 不同", cmd8 != cmd21 && cmd8.Contains("-Xmx6144M") && cmd8.Contains("-Xms3072M"),
                "8：" + cmd8);
            string cmdOff = string.Join(" ", MemoryTuner.MemoryArgs(6144, 21, false));
            Ok("关掉 GC 后只留 -Xmx/-Xms",
                !cmdOff.Contains("UseG1GC") && cmdOff.Contains("-Xmx6144M"), cmdOff);

            // ---- 清理汇总：假进程列表，不真清
            long mb = 1024L * 1024L;
            var samples = new List<ProcSample>
            {
                new ProcSample { Pid = 100, Name = "a", BeforeBytes = 100 * mb, AfterBytes = 40 * mb, Cleaned = true },
                new ProcSample { Pid = 200, Name = "b", BeforeBytes = 60 * mb, AfterBytes = 10 * mb, Cleaned = true },
                new ProcSample { Pid = 300, Name = "c", BeforeBytes = 20 * mb, AfterBytes = 25 * mb, Cleaned = true },
                new ProcSample { Pid = 400, Name = "d", BeforeBytes = 5 * mb, AfterBytes = 0, Cleaned = false }
            };
            CleanSummary summary = MemoryCleaner.Summarize(samples);
            Ok("清理汇总：释放量", summary.ReleasedMb == 110,
                summary.ReleasedMb + " MB（100→40 与 60→10 累加，20→25 变大的不计）");
            Ok("清理汇总：进程计数",
                summary.Processes == 4 && summary.Cleaned == 3 && summary.Skipped == 1,
                summary.Processes + " 个进程 / 清掉 " + summary.Cleaned + " / 跳过 " + summary.Skipped);
            CleanSummary empty = MemoryCleaner.Summarize(new List<ProcSample>());
            Ok("清理汇总：空列表安全", empty.ReleasedMb == 0 && empty.Processes == 0, "0 个进程、0 MB");

            int totalPhys = MemoryCleaner.TotalMb();
            int freePhys = MemoryCleaner.FreeMb();
            Ok("物理内存可读", totalPhys > 0 && freePhys >= 0 && freePhys <= totalPhys,
                string.Format("总共 {0} MB，可用 {1} MB", totalPhys, freePhys));
        }

        // ------------------------------------------------------------ 多开（全程假进程，不启动游戏）

        private static void TestMulti(string root)
        {
            MemoryTier[] tiers = { MemoryTier.Low, MemoryTier.Medium, MemoryTier.High };
            string[] names = { "低档", "中档", "高档" };

            // ---- 分摊算法：N=0/1/2/3 × 三档，Xmx = floor((单实例/(N+1))/4)*4，下限 1024
            for (int t = 0; t < tiers.Length; t++)
            {
                int single = MemoryTuner.XmxFromFree(16384, tiers[t]);
                for (int n = 0; n <= 3; n++)
                {
                    SharePlan plan = MultiInstance.Share(single, n);
                    long expected = (long)Math.Floor((double)single / (n + 1) / 4.0) * 4;
                    if (expected < MultiInstance.MinXmxMb) expected = MultiInstance.MinXmxMb;
                    Ok(string.Format("分摊 {0}：单实例 {1} MB ÷ {2} 份", names[t], single, n + 1),
                        plan.XmxMb == expected && plan.Slots == n + 1,
                        string.Format("预期 {0}，实际 {1}（原始 {2}）", expected, plan.XmxMb, plan.RawMb));
                }
            }

            SharePlan floored = MultiInstance.Share(2048, 3);
            Ok("分摊下限：2048 ÷ 4 份兜到 1024", floored.XmxMb == 1024 && floored.Floored && floored.RawMb == 512,
                floored.Describe());

            SharePlan tiny = MultiInstance.Share(512, 0);
            Ok("分摊：单实例值不足 1024 也抬到 1024", tiny.XmxMb == 1024 && tiny.SingleMb == 1024,
                "输入 512 → " + tiny.Describe());

            SharePlan rounded = MultiInstance.Share(5002, 1);
            Ok("分摊：向下取整到 4 的倍数", rounded.XmxMb == 2500 && !rounded.Floored,
                "5002 ÷ 2 = 2501 → " + rounded.XmxMb);

            // ---- 标记识别：命令行里带/不带 -Dxcraft.instance=
            string javaLine = "\"C:\\jdk17\\bin\\javaw.exe\" -Xmx4096M -Dfile.encoding=UTF-8 "
                + "-Dxcraft.instance=1.21.1-Fabric net.fabricmc.loader.impl.launch.knot.KnotClient --version 1.21.1";
            string markerId;
            Ok("标记识别：普通命令行", MultiInstance.TryParseMarker(javaLine, out markerId)
                && markerId == "1.21.1-Fabric", "版本 id = " + markerId);
            Ok("标记识别：顺带读出 -Xmx", MultiInstance.ParseXmx(javaLine) == 4096, "4096 MB");

            string quotedLine = "\"javaw.exe\" \"-Dxcraft.instance=My Pack 1.20\" -Xmx2G -cp a.jar Main";
            string quotedId;
            Ok("标记识别：版本 id 带空格（引号包裹）",
                MultiInstance.TryParseMarker(quotedLine, out quotedId) && quotedId == "My Pack 1.20",
                "版本 id = " + quotedId);
            Ok("标记识别：-Xmx2G 换算成 2048", MultiInstance.ParseXmx(quotedLine) == 2048, "2048 MB");

            string otherLine = "\"javaw.exe\" -Xmx2048M -Dminecraft.launcher.brand=other -cp a.jar Main";
            string otherId;
            Ok("标记识别：别的启动器的进程不算",
                !MultiInstance.TryParseMarker(otherLine, out otherId) && otherId == null, "无标记 → 不算实例");
            string brokenId;
            Ok("标记识别：标记没有值不算",
                !MultiInstance.TryParseMarker("\"javaw.exe\" -Dxcraft.instance= -cp a.jar Main", out brokenId),
                "空值被拒");
            Ok("标记常量与启动参数一致", MultiInstance.MarkerPrefix == "-Dxcraft.instance=",
                MultiInstance.MarkerPrefix);

            // ---- 实例判定：java/javaw + 带标记 + 版本 id 对得上 + 不是启动器自己
            var procs = new List<ProcCommandLine>
            {
                new ProcCommandLine { Pid = 7001, Name = "javaw.exe", CommandLine = "\"javaw.exe\" -Dxcraft.instance=1.21.1 -Xmx4096M Main", StartTime = DateTime.Now.AddMinutes(-10) },
                new ProcCommandLine { Pid = 7002, Name = "javaw.exe", CommandLine = "\"javaw.exe\" -Dxcraft.instance=1.20.1-Forge -Xmx2048M Main", StartTime = DateTime.Now.AddMinutes(-3) },
                new ProcCommandLine { Pid = 7003, Name = "javaw.exe", CommandLine = "\"javaw.exe\" -cp b.jar SomeOtherMain" },
                new ProcCommandLine { Pid = 0, Name = "javaw.exe", CommandLine = "\"javaw.exe\" -Dxcraft.instance=bad Main" }
            };
            List<RunningInstance> found = MultiInstance.Classify(procs);
            Ok("实例判定：只认带标记且 PID 有效的",
                found.Count == 2 && found.Any(i => i.VersionId == "1.21.1")
                && found.Any(i => i.VersionId == "1.20.1-Forge"),
                found.Count + " 个：" + string.Join("、", found.Select(i => i.VersionId).ToArray()));
            Ok("实例判定：Xmx 与开始时间能带回来",
                found[0].XmxMb == 4096 && found[0].StartTime != DateTime.MinValue,
                found[0].Describe());

            // 新增：启动器自己不算实例
            var withSelf = new List<ProcCommandLine>(procs)
            {
                new ProcCommandLine { Pid = 6100, Name = "XCraftLauncher.exe",
                    CommandLine = "\"XCraftLauncher.exe\" \"-Dxcraft.instance=1.21.1\"" }
            };
            List<RunningInstance> noSelf = MultiInstance.Classify(withSelf, 6100, null);
            Ok("多开判定：启动器自身 PID 被排除",
                noSelf.Count == 2 && !noSelf.Any(i => i.Pid == 6100),
                noSelf.Count + " 个，自己 6100 没算进去");

            // 新增：版本 id 必须对得上才算「当前版本在跑」
            List<RunningInstance> sameVer = MultiInstance.Classify(procs, 6100, "1.21.1");
            Ok("多开判定：版本 id 对不上不算当前版本",
                sameVer.Count == 1 && sameVer[0].Pid == 7001,
                sameVer.Count + " 个（要 1.21.1）：" + string.Join("、", sameVer.Select(i => i.Pid.ToString()).ToArray()));

            // 新增：标记必须自己是一个 token，藏在别的参数值里不算
            string looseId;
            bool looseMarked = MultiInstance.TryParseMarker(
                "\"javaw.exe\" -Dfoo=bar-Dxcraft.instance=1.21.1 -cp a.jar Main", out looseId);
            Ok("多开判定：标记藏在别的参数值里不算",
                !looseMarked && looseId == null,
                looseMarked ? "误判成 " + looseId : "没有 token 边界就拒绝");

            // 新增：非 java 进程名不算（哪怕命令行里带标记）
            List<RunningInstance> notJava = MultiInstance.Classify(new List<ProcCommandLine>
            {
                new ProcCommandLine { Pid = 7004, Name = "notepad.exe",
                    CommandLine = "\"notepad.exe\" \"-Dxcraft.instance=1.21.1\"" }
            }, 0, null);
            Ok("多开判定：非 java 进程不算实例", notJava.Count == 0, notJava.Count + " 个");

            // ---- 运行中列表：同步 / 退出移除 / 去重
            var registry = new InstanceRegistry();
            Func<RunningInstance, bool> verify = local =>
                procs.Any(p => p.Pid == local.Pid && MultiInstance.IsGameProcess(p, 6100, local.VersionId));

            MultiInstance.Sync(registry, found, pid => true, verify);
            Ok("列表同步：探测到两个实例", registry.Count == 2, registry.Count + " 个");

            MultiInstance.Sync(registry, found.Where(i => i.Pid == 7001).ToList(), pid => true, verify);
            Ok("列表同步：探测有延迟时不丢在跑的实例", registry.Count == 2,
                "只探测到 7001，另一个靠命令行复核留下");

            MultiInstance.Sync(registry, found.Where(i => i.Pid == 7001).ToList(), pid => pid == 7001, verify);
            Ok("实例退出后从列表移除",
                registry.Count == 1 && registry.Snapshot()[0].Pid == 7001,
                "7002 已退出 → " + registry.Count + " 个");

            bool removed = registry.RemovePid(7001);
            Ok("Exited 回调按 PID 移除", removed && registry.Count == 0, "剩 " + registry.Count + " 个");

            // 新增：PID 被复用（进程还活着但命令行已经不是我们的游戏）→ 清掉幽灵条目
            registry.Add(new RunningInstance { Pid = 7009, VersionId = "1.21.1" });
            var reused = new List<ProcCommandLine>
            {
                new ProcCommandLine { Pid = 7009, Name = "notepad.exe", CommandLine = "\"notepad.exe\" C:\\a.txt" }
            };
            MultiInstance.Sync(registry, MultiInstance.Classify(reused, 6100, null), pid => true,
                local => reused.Any(p => p.Pid == local.Pid
                                         && MultiInstance.IsGameProcess(p, 6100, local.VersionId)));
            Ok("多开判定：PID 被复用后不再算实例", registry.Count == 0,
                "进程还在但命令行不对 → 清掉，剩 " + registry.Count + " 个");

            registry.Add(new RunningInstance { Pid = 8001, VersionId = "a" });
            registry.Add(new RunningInstance { Pid = 8001, VersionId = "a" });
            Ok("列表去重：同 PID 只留一条", registry.Count == 1, registry.Count + " 个");

            // ---- 警告触发条件与会话内的「不再提醒」
            var state = new MultiLaunchState();
            bool first = state.ShouldWarn(true, 0);
            state.OnLaunched();
            state.OnLaunched();
            bool afterLaunches = state.ShouldWarn(true, 0);
            Ok("多开判定：没有实例在跑就不弹（本次会话启动过也不弹）", !first && !afterLaunches,
                "first=" + first + " 启动过 2 次仍为 " + afterLaunches);
            Ok("多开判定：有 1 个真实例就弹", new MultiLaunchState().ShouldWarn(true, 1), "N=1");
            Ok("警告：已有实例在跑就弹", state.ShouldWarn(true, 2), "N=2");

            state.SuppressedThisSession = true;
            Ok("「本次不再提醒」：勾上后不再弹", !state.ShouldWarn(true, 3), "N=3 仍然静默");

            var newSession = new MultiLaunchState();
            bool configHasNoSuchField = !typeof(Config).GetProperties().Any(p =>
                p.Name.IndexOf("Remind", StringComparison.OrdinalIgnoreCase) >= 0
                || p.Name.IndexOf("Suppress", StringComparison.OrdinalIgnoreCase) >= 0);
            Ok("「本次不再提醒」只活本次会话、不写配置",
                newSession.ShouldWarn(true, 3) && configHasNoSuchField,
                "新会话重新提醒，Config 里没有这类字段");

            var offCfg = new Config { AutoMemory = true, MultiWarn = false };
            Ok("多开警告关掉就不弹", !new MultiLaunchState().ShouldWarn(offCfg.MultiWarn, 3), "MultiWarn=false");

            SharePlan offShare = MultiInstance.Share(8192, 3);
            Ok("多开警告关掉仍然分摊内存", offShare.Slots == 4 && offShare.XmxMb == 2048,
                "8192 ÷ 4 份 = " + offShare.XmxMb + " MB");

            // 新增：无实例时不做除法，完整单实例值
            SharePlan idle = MultiInstance.Share(8192, 0);
            Ok("多开判定：无实例时用完整单实例值", idle.Slots == 1 && idle.XmxMb == 8192,
                idle.Describe());
        }

        // ------------------------------------------------------------ 参数栏内存显示（唯一入口）

        private static void TestMemoryDisplay(string root)
        {
            // ---- 无实例：显示值 = 单实例值，文案带来源
            MemoryDisplayResult idle = MemoryDisplay.Resolve(4096, 0);
            Ok("显示值：无实例时 = 单实例值（不除 N+1）",
                idle.XmxMb == 4096 && idle.Slots == 1 && !idle.Divided && idle.SingleMb == 4096,
                "4096 → " + idle.XmxMb + " MB（" + idle.Tag + "）");
            Ok("显示文案：无实例标注「单实例」",
                idle.Text == "-Xmx 4096 MB（单实例）", idle.Text);

            // ---- 1 个模拟实例：按 2 份分摊
            MemoryDisplayResult busy = MemoryDisplay.Resolve(4096, 1);
            Ok("显示值：有 1 个实例时 = 分摊值",
                busy.XmxMb == 2048 && busy.Slots == 2 && busy.Divided,
                "4096 ÷ 2 = " + busy.XmxMb + " MB");
            Ok("显示文案：有实例标注「2 实例分摊」",
                busy.Text == "-Xmx 2048 MB（2 实例分摊）", busy.Text);

            // ---- 假探针：1 条带标记的 javaw，判定成 1 个实例
            string line = "\"C:\\jdk17\\bin\\javaw.exe\" -Xmx2048M -Dxcraft.instance=1.21.1-Fabric "
                          + "net.fabricmc.loader.impl.launch.knot.KnotClient";
            var probed = new List<ProcCommandLine>
            {
                new ProcCommandLine { Pid = 4242, Name = "javaw.exe", CommandLine = line, StartTime = DateTime.Now }
            };
            MemoryDisplayResult detected = MemoryDisplay.Detect(new Config { AutoMemory = false, MaxMemoryMb = 4096 },
                "1.21.1-Fabric", 999999, probed, null);
            Ok("探测判定：1 个假实例 → 显示分摊值",
                detected.RunningCount == 1 && detected.XmxMb == 2048
                && detected.Instances.Count == 1 && detected.Instances[0].Pid == 4242,
                "PID 4242 → " + detected.Text);

            // ---- 探测失败：按 0 个实例处理，绝不沿用旧计数
            MemoryDisplayResult failed = MemoryDisplay.Detect(new Config { AutoMemory = false, MaxMemoryMb = 4096 },
                "1.21.1-Fabric", 999999, probed, "WMI 不可用");
            Ok("探测失败：按没有实例处理，显示回单实例值",
                failed.RunningCount == 0 && failed.XmxMb == 4096 && failed.ProbeError == "WMI 不可用",
                failed.Text + "（" + failed.ProbeError + "）");

            // ---- 判定日志：扫到几个实例、各自 PID、最终显示值
            string logDir = Path.Combine(root, "memdisplay");
            string logFile = MemoryDisplay.WriteLog(logDir, "1.21.1-Fabric", 999999, detected);
            string text = "";
            try { text = logFile == null ? "" : File.ReadAllText(logFile); }
            catch { }
            Ok("显示值日志：落 multi-*.log 且带 PID 与显示值",
                !string.IsNullOrEmpty(logFile) && File.Exists(logFile)
                && logFile.EndsWith(".log") && text.Contains("--- 显示值 ---")
                && text.Contains("4242") && text.Contains("-Xmx 2048 MB（2 实例分摊）"),
                logFile == null ? "(没写出来)" : Path.GetFileName(logFile));
        }

        // ------------------------------------------------------------ 联网检查（不下载正文）

        /// <summary>真实查一次 Modrinth：验证依赖字段解析与依赖闭包，只拿元数据不下载 jar。</summary>
        public static int RunNetwork(string workDir, string logPath)
        {
            _fail = 0;
            _pass = 0;
            Lines.Clear();
            Lines.Add("=== 联网检查（只取元数据，不下载文件） ===");
            try
            {
                Directory.CreateDirectory(workDir);

                var versions = Modrinth.ListVersions("jei", "1.21.1", "fabric");
                Ok("Modrinth 列版本（jei / 1.21.1 / fabric）", versions.Count > 0,
                    versions.Count + " 个，最新 " + (versions.Count > 0 ? versions[0].VersionNumber : "-"));

                ModVersion pick = Modrinth.PickVersion(versions);
                Ok("取到主文件", pick != null && !string.IsNullOrEmpty(pick.FileName),
                    pick == null ? "null" : pick.FileName);
                Ok("sha1 解析", pick != null && !string.IsNullOrEmpty(pick.Sha1),
                    pick == null ? "null" : pick.Sha1);

                if (pick != null)
                {
                    string deps = pick.Dependencies.Count == 0
                        ? "无前置"
                        : string.Join(",", pick.Dependencies.Select(d => d.ProjectId + ":" + d.Type));
                    Ok("依赖字段解析", true, deps);

                    var root = ModInstaller.FromVersion(pick, "JEI", workDir);
                    var log = new List<string>();
                    var files = ModInstaller.ExpandDependencies(new[] { root },
                        ModInstaller.ModrinthResolver("1.21.1", "fabric", workDir, m => log.Add(m)),
                        false, m => log.Add(m));
                    Ok("依赖闭包（真实查询）", files.Count >= 1,
                        files.Count + " 个：" + string.Join(", ", files.Select(f => f.FileName)));
                    Ok("落点目录", ModInstaller.TargetDir(workDir, "mod", true, "1.21.1-Fabric") ==
                                  Path.Combine(workDir, "versions", "1.21.1-Fabric", "mods"),
                        ModInstaller.TargetDir(workDir, "mod", true, "1.21.1-Fabric"));

                    var byHash = Modrinth.VersionsByHashes(new List<string> { pick.Sha1 });
                    ModVersion hit;
                    byHash.TryGetValue(pick.Sha1, out hit);
                    Ok("按 sha1 反查 Modrinth 项目", hit != null && hit.ProjectId == pick.ProjectId,
                        hit == null ? "没查到" : hit.ProjectId + " / " + hit.VersionNumber);
                }

                var jdks = JdkInstaller.ListAdoptium(21);
                Ok("Adoptium 列 JDK 21", jdks.Count > 0,
                    jdks.Count + " 个" + (jdks.Count > 0 ? "，最新 " + jdks[0].Name : ""));
                Ok("Adoptium 包带下载地址", jdks.Count > 0 && !string.IsNullOrEmpty(jdks[0].Url) && jdks[0].Size > 0,
                    jdks.Count > 0 ? jdks[0].FileName + "（" + ExportResult.SizeText(jdks[0].Size) + "）" : "-");

                var components = JdkInstaller.ListMojang();
                Ok("Mojang 运行时组件清单", components.Count >= 3,
                    string.Join("、", components.Select(c => c.Component + "=" + c.Major)));
            }
            catch (Exception ex)
            {
                Fail("联网检查崩溃", ex.GetType().Name + ": " + ex.Message);
            }

            Lines.Add("");
            Lines.Add(string.Format("=== 结果：{0} 通过，{1} 失败 ===", _pass, _fail));
            Write(logPath);
            return _fail == 0 ? 0 : 1;
        }

        /// <summary>真下载一次（小文件）到临时目录，验证 sha1 校验与版本隔离落点。</summary>
        public static int RunDownload(string workDir, string logPath)
        {
            _fail = 0;
            _pass = 0;
            Lines.Clear();
            Lines.Add("=== 下载链路检查（下到临时目录，测完由调用方删除） ===");
            string mcDir = Path.Combine(workDir, "dl-mc");
            try
            {
                Directory.CreateDirectory(mcDir);
                var versions = Modrinth.ListVersions("jei", "1.21.1", "fabric");
                ModVersion pick = Modrinth.PickVersion(versions);
                if (pick == null) throw new InvalidOperationException("查不到 jei 的文件");

                var root = ModInstaller.FromVersion(pick, "JEI", null);
                var summary = ModInstaller.InstallAsync("mod", new[] { root }, mcDir, "1.21.1", "fabric",
                        true, "1.21.1-Fabric", false,
                        (p, t) => { }, m => Lines.Add("  · " + m), CancellationToken.None)
                    .GetAwaiter().GetResult();

                string mods = Path.Combine(mcDir, "versions", "1.21.1-Fabric", "mods");
                var files = Directory.Exists(mods) ? Directory.GetFiles(mods) : new string[0];
                Ok("批量下载 + 依赖", summary.Downloaded >= 2 && files.Length == summary.Downloaded,
                    string.Format("下载 {0}，跳过 {1}，目录里 {2} 个文件", summary.Downloaded, summary.Skipped, files.Length));
                Ok("版本隔离落点", Directory.Exists(mods), mods);
                Ok("sha1 校验通过（无 .xcltmp 残留）",
                    files.All(f => !f.EndsWith(".xcltmp", StringComparison.OrdinalIgnoreCase)),
                    string.Join(", ", files.Select(Path.GetFileName)));

                // 再跑一次：应该全部跳过（文件已在且 sha1 匹配）
                var again = ModInstaller.DownloadAllAsync(
                        files.Select(f => new ResolvedFile
                        {
                            DestDir = mods,
                            FileName = Path.GetFileName(f),
                            Url = "https://example.invalid/" + Path.GetFileName(f),
                            Sha1 = ModpackInstaller.Sha1Of(f)
                        }),
                        (p, t) => { }, null, CancellationToken.None).GetAwaiter().GetResult();
                Ok("重复下载跳过", again.Skipped == files.Length && again.Downloaded == 0,
                    string.Format("跳过 {0}/{1}", again.Skipped, files.Length));
            }
            catch (Exception ex)
            {
                Fail("下载检查崩溃", ex.GetType().Name + ": " + ex.Message);
            }

            Lines.Add("");
            Lines.Add(string.Format("=== 结果：{0} 通过，{1} 失败 ===", _pass, _fail));
            Write(logPath);
            return _fail == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------ 工具

        private static ResolvedFile MakeFile(string projectId, string fileName, string dependency)
        {
            var file = new ResolvedFile
            {
                ProjectId = projectId,
                FileName = fileName,
                Url = "https://example.invalid/" + fileName,
                Sha1 = "0000000000000000000000000000000000000000",
                DestDir = "."
            };
            if (dependency != null)
                file.Dependencies.Add(new ModDependency { ProjectId = dependency, Type = "required" });
            return file;
        }

        // ------------------------------------------------------------ 导出格式

        private static string ReadEntry(string zipPath, string name)
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var entry = zip.GetEntry(name);
                if (entry == null) return null;
                using (var stream = entry.Open())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
        }

        private static void TestPackExport(string root)
        {
            string baseDir = Path.Combine(root, "packexport");
            string mcDir = Path.Combine(baseDir, "mc");
            string versionId = "1.21.1-neoforge-test";
            string instDir = Path.Combine(mcDir, "versions", versionId);
            Directory.CreateDirectory(Path.Combine(instDir, "mods"));
            Directory.CreateDirectory(Path.Combine(instDir, "config"));

            File.WriteAllText(Path.Combine(instDir, versionId + ".json"),
                "{\"id\":\"" + versionId + "\",\"inheritsFrom\":\"1.21.1\"," +
                "\"mainClass\":\"cpw.mods.bootstraplauncher.BootstrapLauncher\"," +
                "\"libraries\":[{\"name\":\"net.neoforged:neoforge:21.1.80\"}]}", Encoding.UTF8);
            File.WriteAllText(Path.Combine(instDir, "config", "test.toml"), "x=1", Encoding.UTF8);

            string knownJar = Path.Combine(instDir, "mods", "jei.jar");
            string localJar = Path.Combine(instDir, "mods", "local-only.jar");
            File.WriteAllBytes(knownJar, Encoding.UTF8.GetBytes("known-jei-payload"));
            File.WriteAllBytes(localJar, Encoding.UTF8.GetBytes("only-on-my-disk"));

            string sha1 = PackExporter.Sha1Of(knownJar);
            string sha512 = PackExporter.Sha512Of(knownJar);
            uint fingerprint = PackExporter.Fingerprint(knownJar);
            long knownSize = new FileInfo(knownJar).Length;

            var resolvers = new PackExporter.Resolvers
            {
                ModrinthBySha1 = hashes =>
                {
                    var map = new Dictionary<string, ModVersion>(StringComparer.OrdinalIgnoreCase);
                    map[sha1] = new ModVersion
                    {
                        Id = "ver-1",
                        ProjectId = "proj-1",
                        VersionNumber = "1.0",
                        FileName = "jei.jar",
                        Url = "https://cdn.modrinth.com/data/proj-1/versions/ver-1/jei.jar",
                        Sha1 = sha1,
                        Size = knownSize
                    };
                    return map;
                },
                CurseForgeByFingerprint = hashes => new Dictionary<uint, CurseForgeMatch>
                {
                    { fingerprint, new CurseForgeMatch { ProjectId = 238222, FileId = 1234567, FileName = "jei.jar" } }
                }
            };

            Ok("指纹对空白不敏感", PackExporter.FingerprintOf(Encoding.UTF8.GetBytes("a b\tc\nd")) ==
                                   PackExporter.FingerprintOf(Encoding.UTF8.GetBytes("abcd")),
                "去掉 9/10/13/32 后一致");
            Ok("指纹对内容敏感", PackExporter.FingerprintOf(Encoding.UTF8.GetBytes("abc")) !=
                                  PackExporter.FingerprintOf(Encoding.UTF8.GetBytes("abd")), "不同内容不同指纹");

            // ---- .mrpack
            string mrpack = Path.Combine(baseDir, "Fancy.mrpack");
            var r1 = PackExporter.Export(mcDir, versionId, true, mrpack, PackFormat.Mrpack,
                new ExportOptions(), resolvers, null);
            Ok("mrpack 导出成功", File.Exists(mrpack) && r1.Entries > 0, r1.Entries + " 项");
            Ok("mrpack 反查 1 / 落 overrides 1", r1.Linked == 1 && r1.Overrides == 1,
                string.Format("linked={0} overrides={1}", r1.Linked, r1.Overrides));

            var entries = InstanceExporter.ListEntries(mrpack);
            Ok("mrpack 有 index", entries.Any(e => e == "modrinth.index.json"), "modrinth.index.json");
            Ok("mrpack 未命中的进 overrides", entries.Any(e => e == "overrides/mods/local-only.jar"),
                "overrides/mods/local-only.jar");
            Ok("mrpack 命中的不重复打包", entries.All(e => e != "overrides/mods/jei.jar"),
                "jei.jar 只写链接");
            Ok("mrpack 带上 config", entries.Any(e => e == "overrides/config/test.toml"), "overrides/config");

            string index = ReadEntry(mrpack, "modrinth.index.json");
            Ok("mrpack index 写 sha1", index != null && index.Contains(sha1), "sha1 在 index 里");
            Ok("mrpack index 写 sha512", index != null && index.Contains(sha512), "sha512 在 index 里");
            Ok("mrpack index 写下载链接", index != null && index.Contains("cdn.modrinth.com"),
                "downloads 数组");
            Ok("mrpack index 写 byteSize", index != null && index.Contains("\"fileSize\": " + knownSize),
                "fileSize=" + knownSize);
            Ok("mrpack index 写 neoforge 依赖",
                index != null && index.Contains("\"neoforge\": \"21.1.80\"") && index.Contains("\"minecraft\": \"1.21.1\""),
                "dependencies");

            ModpackInfo parsed = ModpackInstaller.Analyze(mrpack);
            Ok("mrpack 能被自己识别回来", parsed.Kind == ModpackKind.Modrinth, parsed.KindName);
            Ok("mrpack 回读版本 / 加载器",
                parsed.GameVersion == "1.21.1" && parsed.Loader == LoaderKind.NeoForge &&
                parsed.LoaderVersion == "21.1.80", parsed.Summary);
            Ok("mrpack 回读 overrides", parsed.HasOverrides, "overrides 存在");

            // ---- CurseForge
            string cf = Path.Combine(baseDir, "Fancy-cf.zip");
            var r2 = PackExporter.Export(mcDir, versionId, true, cf, PackFormat.CurseForgeZip,
                new ExportOptions(), resolvers, null);
            Ok("CF 导出成功", File.Exists(cf) && r2.Linked == 1, r2.Entries + " 项");

            string manifest = ReadEntry(cf, "manifest.json");
            Ok("CF manifest 类型", manifest != null && manifest.Contains("\"minecraftModpack\""),
                "manifestType");
            Ok("CF manifest 加载器", manifest != null && manifest.Contains("\"neoforge-21.1.80\""),
                "modLoaders");
            Ok("CF manifest 写 projectID/fileID",
                manifest != null && manifest.Contains("\"projectID\": 238222") &&
                manifest.Contains("\"fileID\": 1234567"), "238222 / 1234567");
            Ok("CF manifest overrides 目录", manifest != null && manifest.Contains("\"overrides\": \"overrides\""),
                "overrides");

            var cfEntries = InstanceExporter.ListEntries(cf);
            Ok("CF 未命中的进 overrides", cfEntries.Any(e => e == "overrides/mods/local-only.jar"),
                "local-only.jar");
            Ok("CF 命中的不重复打包", cfEntries.All(e => e != "overrides/mods/jei.jar"), "jei.jar 只写 id");

            ModpackInfo cfParsed = ModpackInstaller.Analyze(cf);
            Ok("CF 包能被自己识别回来", cfParsed.Kind == ModpackKind.CurseForge &&
                cfParsed.Files.Count == 1 && cfParsed.Files[0].CurseForgeProjectId == 238222,
                cfParsed.Summary);

            // ---- 反查失败时整包仍可用
            var broken = new PackExporter.Resolvers
            {
                ModrinthBySha1 = hashes => { throw new System.Net.Http.HttpRequestException("模拟断网"); },
                CurseForgeByFingerprint = hashes => { throw new System.Net.Http.HttpRequestException("模拟断网"); }
            };
            string offline = Path.Combine(baseDir, "offline.mrpack");
            var r3 = PackExporter.Export(mcDir, versionId, true, offline, PackFormat.Mrpack,
                new ExportOptions(), broken, null);
            Ok("反查失败不炸、全部进 overrides", r3.Linked == 0 && r3.Overrides == 2 &&
                r3.Warnings.Any(w => w.Contains("Modrinth")), r3.Warnings.FirstOrDefault());
            Ok("反查失败仍可回读", ModpackInstaller.Analyze(offline).Kind == ModpackKind.Modrinth, "mrpack 有效");

            Ok("CF 指纹返回解析", CurseForge.ParseFingerprintResponse(
                "{\"data\":{\"exactMatches\":[{\"id\":42,\"file\":{\"id\":42,\"modId\":238222," +
                "\"fileFingerprint\":123456789,\"fileName\":\"jei.jar\"}}]}}", null)
                .TryGetValue(123456789, out var hit) && hit.ProjectId == 238222 && hit.FileId == 42,
                "modId / id 取对");
        }

        // ------------------------------------------------------------ 测速

        private static void TestSourceBench()
        {
            Ok("中位数：奇数个", SourceBench.Median(new[] { 300, 100, 200 }) == 200, "取中间那个");
            Ok("中位数：偶数个取偏小", SourceBench.Median(new[] { 500, 100 }) == 100, "index (n-1)/2");
            Ok("中位数：空", SourceBench.Median(new int[0]) == -1, "-1");

            Ok("地址归一化去尾斜杠", SourceBench.Normalize("https://mirror.example.com/") == "https://mirror.example.com",
                "无尾斜杠");
            Ok("地址归一化补协议", SourceBench.Normalize("mirror.example.com") == "https://mirror.example.com",
                "补 https");
            Ok("空地址返回 null", SourceBench.Normalize("  ") == null, "null");

            var two = SourceBench.BuildSources(null);
            var three = SourceBench.BuildSources("https://custom.example.com");
            Ok("默认两个源", two.Count == 2 && two[0].Kind == "official" && two[1].Kind == "bmclapi",
                string.Join(" / ", two.Select(s => s.Name)));
            Ok("带自定义三个源", three.Count == 3 && three[2].Kind == "custom", three[2].Base);
            Ok("探测地址拼对", two[0].ProbeUrl ==
                              "https://launchermeta.mojang.com/mc/game/version_manifest_v2.json",
                two[0].ProbeUrl);

            var now = DateTime.Now;
            Ok("缓存 30 分钟内有效", SourceBench.IsCacheFresh(now.AddMinutes(-29), now), "fresh");
            Ok("缓存超 30 分钟失效", !SourceBench.IsCacheFresh(now.AddMinutes(-31), now), "stale");
            Ok("未来时间不算缓存", !SourceBench.IsCacheFresh(now.AddMinutes(5), now), "未验证");

            var result = new BenchResult { At = now, FastestBase = "https://bmclapi2.bangbang93.com", FastestName = "BMCLAPI" };
            result.Items.Add(new SourceMeasure
            {
                Source = new SourceEndpoint { Name = "官方源", Base = "https://launchermeta.mojang.com", Kind = "official" },
                Ok = true, MedianMs = 320
            });
            result.Items[0].Samples.AddRange(new[] { 300, 320, 320 });
            result.Items.Add(new SourceMeasure
            {
                Source = new SourceEndpoint { Name = "BMCLAPI", Base = "https://bmclapi2.bangbang93.com", Kind = "bmclapi" },
                Ok = true, MedianMs = 210
            });
            result.Items[1].Samples.AddRange(new[] { 210, 200, 260 });
            result.Items.Add(new SourceMeasure
            {
                Source = new SourceEndpoint { Name = "自定义镜像", Base = "https://custom.example.com", Kind = "custom" },
                Ok = false, Error = "超时 3000 ms"
            });

            Ok("最快源排第一", result.Order.First().Contains("bmclapi2"), result.Order.First());
            Ok("失败的排最后", result.Order.Last().Contains("custom"), result.Order.Last());
            Ok("最快源摘要", result.Fastest != null && result.Fastest.MedianMs == 210, result.Text);

            SourceBench.Store(result);
            string failover = SourceBench.NextFallback("https://bmclapi2.bangbang93.com");
            Ok("失败换下一个源", failover.Contains("launchermeta") && Mirror.ActiveBase.Contains("launchermeta"),
                failover);
            Mirror.ActiveBase = Mirror.BmclapiBase;
            SourceBench.Invalidate();
            Ok("清缓存后没结果", SourceBench.Last == null, "null");

            // mod 镜像改写：forgecdn / cdn.modrinth.com 换域名，其它一律不动
            Mirror.UseModMirror = true;
            const string cfJar = "https://edge.forgecdn.net/files/1234/567/mod.jar";
            Ok("forgecdn 换镜像", Mirror.ModUrl(cfJar) == "https://mod.mcimirror.top/files/1234/567/mod.jar",
                Mirror.ModUrl(cfJar));
            const string mfJar = "https://mediafilez.forgecdn.net/files/1/2/b.jar";
            Ok("mediafilez 换镜像", Mirror.ModUrl(mfJar).StartsWith("https://mod.mcimirror.top/files/", StringComparison.Ordinal),
                Mirror.ModUrl(mfJar));
            const string mrJar = "https://cdn.modrinth.com/data/proj/versions/ver/a.jar";
            Ok("modrinth CDN 换镜像", Mirror.ModUrl(mrJar) == "https://mod.mcimirror.top/data/proj/versions/ver/a.jar",
                Mirror.ModUrl(mrJar));
            const string bmcl = "https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json";
            Ok("非 mod 地址不动", Mirror.ModUrl(bmcl) == bmcl, Mirror.ModUrl(bmcl));
            Mirror.UseModMirror = false;
            Ok("关镜像后走官方", Mirror.ModUrl(cfJar) == cfJar && Mirror.CfApi == Mirror.CfApiOfficial,
                Mirror.CfApi);
            Mirror.UseModMirror = true;
            Ok("开镜像后走镜像", Mirror.CfApi == Mirror.CfApiMirror, Mirror.CfApi);
        }

        // ------------------------------------------------------------ 项目详情

        private static void TestModrinthDetailApi()
        {
            const string json = @"{
  ""id"": ""AANobbMI"", ""slug"": ""sodium"", ""project_type"": ""mod"",
  ""title"": ""Sodium"", ""description"": ""现代渲染引擎"", ""icon_url"": ""https://cdn.modrinth.com/icon.png"",
  ""downloads"": 12345678, ""followers"": 9876, ""updated"": ""2026-10-01T00:00:00Z"",
  ""categories"": [""optimization"", ""decoration""],
  ""loaders"": [""fabric"", ""neoforge""],
  ""game_versions"": [""1.21.1"", ""1.21"", ""1.20.6"", ""1.20.4"", ""1.20.1""],
  ""source_url"": ""https://github.com/CaffeineMC/sodium"",
  ""issues_url"": ""https://github.com/CaffeineMC/sodium/issues"",
  ""wiki_url"": null, ""discord_url"": ""https://discord.gg/x"",
  ""license"": { ""id"": ""LGPL-3.0"", ""name"": ""LGPL-3.0"", ""url"": ""https://x"" }
}";

            var detail = ModrinthDetails.Parse(json);
            Ok("详情：标题 / 作者位", detail != null && detail.Title == "Sodium" && detail.Author == null,
                detail?.Title);
            Ok("详情：下载量 / 关注数", detail.Downloads == 12345678 && detail.Followers == 9876,
                detail.DownloadsText + " / " + detail.FollowersText);
            Ok("详情：标签翻译", detail.TagsText == "优化 · 装饰", detail.TagsText);
            Ok("详情：加载器显示", detail.LoadersText == "Fabric / NeoForge", detail.LoadersText);
            Ok("详情：版本折叠", detail.GameVersionsText.Contains("共 5 个"), detail.GameVersionsText);
            Ok("详情：外链", detail.LinksText.Contains("github.com") && detail.LinksText.Contains("LGPL-3.0"),
                detail.LinksText.Replace("\n", " | "));
            Ok("详情：类型", detail.TypeText == "Mod", detail.TypeText);
            Ok("详情：数字格式化", ModrinthDetail.Format(12345678) == "1234.6万", ModrinthDetail.Format(12345678));

            Ok("作者：取 owner",
                ModrinthDetails.ParseAuthorName("[{\"role\":\"member\",\"user\":{\"username\":\"a\"}}," +
                                                "{\"role\":\"owner\",\"user\":{\"username\":\"jellysquid\"}}]")
                == "jellysquid", "jellysquid");
            Ok("作者：没有 owner 拿第一个",
                ModrinthDetails.ParseAuthorName("[{\"role\":\"member\",\"user\":{\"username\":\"a\"}}]") == "a", "a");
            Ok("作者：坏 JSON 不炸", ModrinthDetails.ParseAuthorName("not json") == null, "null");

            var versions = new List<ModVersion>
            {
                new ModVersion { Id = "v3", VersionNumber = "3.0", GameVersions = "1.21.1, 1.21", Loaders = "fabric" },
                new ModVersion { Id = "v2", VersionNumber = "2.0", GameVersions = "1.21.1", Loaders = "neoforge" },
                new ModVersion { Id = "v1", VersionNumber = "1.0", GameVersions = "1.20.1", Loaders = "fabric" }
            };
            Ok("版本筛选：游戏版本", ModrinthDetails.FilterVersions(versions, "1.20.1", null).Count == 1,
                "只剩 1.20.1");
            Ok("版本筛选：加载器", ModrinthDetails.FilterVersions(versions, "1.21.1", "neoforge")
                .Single().VersionNumber == "2.0", "2.0");
            Ok("版本筛选：筛不到就回退全部", ModrinthDetails.FilterVersions(versions, "1.7.10", null).Count == 3,
                "3 个");

            var now = DateTime.Now;
            Ok("详情缓存 10 分钟内有效", ModrinthDetails.IsFresh(now.AddMinutes(-9), now), "fresh");
            Ok("详情缓存 10 分钟后失效", !ModrinthDetails.IsFresh(now.AddMinutes(-11), now), "stale");

            ModrinthDetails.ClearCache();
            ModrinthDetails.PutCached("sodium", detail);
            Ok("详情缓存命中", ModrinthDetails.TryGetCached("sodium", out var cached) && cached.Title == "Sodium",
                "命中");
            ModrinthDetails.ClearCache();
            Ok("清缓存后不命中", !ModrinthDetails.TryGetCached("sodium", out _), "miss");
        }

        // ------------------------------------------------------------ OptiFine

        private static void MakeJarWithInstallerClass(string path, byte[] head8, bool withVersionJson,
            string versionJson)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("optifine/Installer.class");
                using (Stream stream = entry.Open())
                    stream.Write(head8, 0, head8.Length);
                if (withVersionJson)
                {
                    var jsonEntry = zip.CreateEntry("version.json");
                    using (Stream stream = jsonEntry.Open())
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                        writer.Write(versionJson);
                }
            }
        }

        private static void TestOptiFine(string root)
        {
            const string listJson = @"[
  { ""mcversion"": ""1.21.1"", ""type"": ""HD_U"", ""patch"": ""I6"", ""filename"": ""OptiFine_1.21.1_HD_U_I6.jar"", ""forge"": ""Forge 36.2"" },
  { ""mcversion"": ""1.20.1"", ""type"": ""HD_U"", ""patch"": ""I6_pre2"", ""filename"": ""preview_OptiFine_1.20.1_HD_U_I6_pre2.jar"", ""forge"": ""N/A"" }
]";
            var list = OptiFine.ParseList(listJson);
            Ok("OptiFine 列表解析", list.Count == 2 && list[0].McVersion == "1.21.1", list.Count + " 条");
            Ok("OptiFine forge 要求清洗", list[0].ForgeRequirement == "36.2" && list[1].ForgeRequirement == null,
                list[0].ForgeRequirement ?? "null");
            Ok("OptiFine preview 标记", list[1].IsPreview && !list[0].IsPreview, "pre 认出来");

            Ok("OptiFine 下载地址",
                list[0].DownloadUrl == "https://bmclapi2.bangbang93.com/optifine/1.21.1/HD_U/I6",
                list[0].DownloadUrl);
            Ok("OptiFine 版本 id", list[0].VersionId == "1.21.1-OptiFine_HD_U_I6", list[0].VersionId);
            Ok("OptiFine 按游戏版本筛",
                OptiFine.FilterForGame(list, "1.21.1").Count == 1 &&
                OptiFine.FilterForGame(list, null).Count == 2, "1 / 2");

            Ok("class 52 要 Java 8", OptiFine.JavaMajorOfClassMajor(52) == 8, "8");
            Ok("class 61 要 Java 17", OptiFine.JavaMajorOfClassMajor(61) == 17, "17");

            var head52 = new byte[] { 0xCA, 0xFE, 0xBA, 0xBE, 0x00, 0x00, 0x00, 0x34 };
            string plainJar = Path.Combine(root, "optifine", "plain.jar");
            MakeJarWithInstallerClass(plainJar, head52, false, null);
            var info = OptiFine.Inspect(plainJar);
            Ok("jar 识别：是 OptiFine", info.IsOptiFine && info.ClassMajor == 52 && info.JavaMajor == 8,
                "class=" + info.ClassMajor + " java=" + info.JavaMajor);
            Ok("jar 识别：没有 version.json 不能解包", !info.CanUnpack && info.EmbeddedVersionJson == null,
                "走安装器");
            Ok("jar 识别：无 java 降级", OptiFine.PlanRoute(info, null) == OptiFineRoute.Degraded, "Degraded");
            Ok("jar 识别：有 java 跑安装器", OptiFine.PlanRoute(info, "C:\\java\\bin\\javaw.exe") ==
                                             OptiFineRoute.RanInstaller, "RanInstaller");

            string embeddedJson = "{\"id\":\"1.21.1-OptiFine_HD_U_I6\",\"inheritsFrom\":\"1.21.1\"," +
                                  "\"mainClass\":\"net.minecraft.client.main.Main\",\"arguments\":{\"game\":[" +
                                  "\"--tweakClass\",\"optifine.OptiFineTweaker\"]}}";
            string richJar = Path.Combine(root, "optifine", "rich.jar");
            MakeJarWithInstallerClass(richJar, head52, true, embeddedJson);
            var info2 = OptiFine.Inspect(richJar);
            Ok("jar 识别：自带 version.json 可解包", info2.CanUnpack &&
                info2.EmbeddedVersionId == "1.21.1-OptiFine_HD_U_I6", info2.EmbeddedVersionId);
            Ok("jar 识别：可解包优先于安装器", OptiFine.PlanRoute(info2, null) == OptiFineRoute.Unpacked,
                "Unpacked");

            string notOptiFine = Path.Combine(root, "optifine", "fake.zip");
            MakeZip(notOptiFine, new Dictionary<string, string> { { "a.txt", "x" } });
            var info3 = OptiFine.Inspect(notOptiFine);
            Ok("jar 识别：非 OptiFine", !info3.IsOptiFine && info3.Error != null, info3.Error);

            Ok("OptiFine 匹配带游戏版本前缀的 Forge 坐标",
                OptiFine.FitsForge(new OptiFineVersion { McVersion = "1.20.1", ForgeRequirement = "47.2.20" },
                    "1.20.1-47.2.20") &&
                !OptiFine.FitsForge(new OptiFineVersion { ForgeUnsupported = true }, "1.20.1-47.2.20"),
                "完整 Forge 坐标匹配，N/A 排除");
            Ok("Forge 要求：空就是都行", OptiFine.FitsForge(new OptiFineVersion(), "40.1.0"), "true");
            Ok("Forge 要求：大版本匹配",
                OptiFine.FitsForge(new OptiFineVersion { ForgeRequirement = "34" }, "36.2.34") &&
                !OptiFine.FitsForge(new OptiFineVersion { ForgeRequirement = "34" }, "40.1.0"), "34 比对 revision");
            Ok("Forge 要求：完整版本匹配",
                OptiFine.FitsForge(new OptiFineVersion { ForgeRequirement = "21.1.80" }, "21.1.80") &&
                !OptiFine.FitsForge(new OptiFineVersion { ForgeRequirement = "21.1.80" }, "21.1.81"), "全串比");

            const string forgeJson = "{\"arguments\":{\"game\":[\"--tweakClass\",\"optifine.OptiFineTweaker\"]}}";
            Ok("Forge 组合换 TweakClass",
                OptiFine.FixForgeTweakClass(forgeJson).Contains("optifine.OptiFineForgeTweaker"), "已换成 Forge 版");
            const string alreadyForge = "{\"arguments\":{\"game\":[\"optifine.OptiFineForgeTweaker\"]}}";
            Ok("已换过就不动", OptiFine.FixForgeTweakClass(alreadyForge) == alreadyForge, "原样返回");
            const string noTweak = "{\"libraries\":[]}";
            Ok("没有 TweakClass 不动", OptiFine.FixForgeTweakClass(noTweak) == noTweak, "原样返回");

            string manual = OptiFine.ManualHint("C:\\x\\OptiFine.jar", "1.21.1");
            Ok("降级提示给出手动步骤",
                manual.Contains("java -jar") && manual.Contains("versions") && manual.Contains("1.21.1"),
                "含命令行与目录");
        }

        private static void MakeZip(string path, Dictionary<string, string> files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var kv in files)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(kv.Key.Replace('\\', '/'));
                    using (Stream stream = entry.Open())
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                        writer.Write(kv.Value);
                }
            }
        }

        // ------------------------------------------------------------ 列表 / 进度 / 中文名

        private static ResourceEntry MakeEntry(string source, string id, string name, string author,
            string category, long downloads, int versionCount, string[] games, string[] loaders)
        {
            var entry = new ResourceEntry
            {
                Source = source, Id = id, Slug = id, Name = name, Author = author,
                Category = category, Downloads = downloads, VersionCount = versionCount
            };
            if (games != null) entry.GameVersions.AddRange(games);
            if (loaders != null) entry.Loaders.AddRange(loaders);
            return entry;
        }

        private static void TestTaskProgress()
        {
            var model = new TaskProgressModel();
            Ok("进度条空闲隐藏", !model.Visible, "初始 Visible=" + model.Visible);
            Ok("进度条空闲无文字", string.IsNullOrEmpty(model.Current.Text), "'" + model.Current.Text + "'");

            model.Begin(TaskKind.Download, "下载测试文件");
            Ok("进度条开始时出现", model.Visible && model.Current.Text == "下载测试文件",
                model.Visible + " / " + model.Current.Text);

            model.Update(42, "42%");
            Ok("进度条进度写入", Math.Abs(model.Current.Percent - 42) < 0.01 && !model.Current.Indeterminate,
                model.Current.Percent.ToString("F1"));

            model.Update(double.NaN, "不确定进度");
            Ok("不确定进度按不定进度处理", model.Current.Indeterminate && model.Current.Percent == 0,
                "Indeterminate=" + model.Current.Indeterminate);

            int events = 0;
            model.Changed += s => events++;
            model.End();
            Ok("进度条结束后隐藏", !model.Visible && model.Current.Percent == 0 &&
                                   string.IsNullOrEmpty(model.Current.Text), "隐藏=" + !model.Visible);
            Ok("进度条状态事件通知", events == 1, events + " 次");
        }

        private static void TestResourceMerge()
        {
            var modrinthJei = MakeEntry(ResourceCatalog.SourceModrinth, "jei", "JEI", "mezz", "mod",
                300000000L, 12, new[] { "1.19", "1.20.1", "1.21.2" }, new[] { "fabric", "forge" });
            var curseJei = MakeEntry(ResourceCatalog.SourceCurseForge, "238222", "JEI", "mezz", "mod",
                500000000L, 8, new[] { "1.20.1" }, new[] { "forge" });
            var rows = ResourceCatalog.Merge(new[] { modrinthJei, curseJei });
            Ok("同名资源合并成一条", rows.Count == 1 && rows[0].Entries.Count == 2,
                rows.Count + " 行 / " + (rows.Count > 0 ? rows[0].Entries.Count : 0) + " 个来源");
            Ok("合并优先取下载量最高的做主展示", rows.Count == 1 && rows[0].Primary == curseJei,
                rows.Count > 0 ? rows[0].Primary.Source + " " + rows[0].Primary.DownloadsText : "无");

            var a = MakeEntry(ResourceCatalog.SourceModrinth, "sodium", "Sodium", "jellysquid", "mod",
                1000000L, 5, new[] { "1.21" }, new[] { "fabric" });
            var b = MakeEntry(ResourceCatalog.SourceCurseForge, "394468", "Sodium", "jellysquid", "mod",
                1000000L, 8, new[] { "1.21" }, new[] { "fabric" });
            var same = ResourceCatalog.Merge(new[] { a, b });
            Ok("下载量相同优先取版本数更多的来源", same.Count == 1 && same[0].Primary == b,
                same.Count > 0 ? same[0].Primary.Source + " 版本数 " + same[0].Primary.VersionCount : "无");

            var unofficial = MakeEntry(ResourceCatalog.SourceCurseForge, "999", "Applied Energistics 2 Unofficial",
                "someone-else", "mod", 1000L, 3, new[] { "1.20.1" }, new[] { "forge" });
            var official = MakeEntry(ResourceCatalog.SourceModrinth, "ae2", "Applied Energistics 2",
                "AlgorithmX2", "mod", 50000000L, 9, new[] { "1.20.1" }, new[] { "forge" });
            var split = ResourceCatalog.Merge(new[] { official, unofficial });
            Ok("作者对不上的不合并", split.Count == 2, split.Count + " 行");

            var sameNameOtherCategory = MakeEntry(ResourceCatalog.SourceCurseForge, "888", "Sodium", "jellysquid",
                "resourcepack", 5000L, 1, new[] { "1.21" }, null);
            var mixCat = ResourceCatalog.Merge(new[] { a, sameNameOtherCategory });
            Ok("分类不同的不合并", mixCat.Count == 2, mixCat.Count + " 行");
        }

        private static void TestResourceListFormat()
        {
            var entry = MakeEntry(ResourceCatalog.SourceModrinth, "sodium", "Sodium", "jellysquid", "mod",
                1234567L, 8, new[] { "1.21.2", "1.19", "1.20.1" }, new[] { "fabric" });
            entry.NameZh = "钠（渲染优化）";
            var row = ResourceCatalog.BuildRow(new[] { entry }, "mod");
            Ok("下载量人类可读", ResourceCatalog.HumanDownloads(1234567L) == "1.2M",
                ResourceCatalog.HumanDownloads(1234567L));
            Ok("版本区间写成加载器+区间", ResourceCatalog.VersionRange(entry.GameVersions, entry.Loaders) ==
                                          "fabric 1.19–1.21.2",
                ResourceCatalog.VersionRange(entry.GameVersions, entry.Loaders));
            Ok("列表一行格式", row.DisplayLine == "钠（渲染优化） | Mod | 1.2M | fabric 1.19–1.21.2", row.DisplayLine);
            Ok("无加载器时不写加载器", ResourceCatalog.VersionRange(new[] { "1.20.1" }, null) == "1.20.1",
                ResourceCatalog.VersionRange(new[] { "1.20.1" }, null));
        }

        private static void TestCategoryRules()
        {
            Ok("Mod 需要游戏版本", ResourceCatalog.NeedsGameVersion("mod"), "mod → true");
            Ok("整合包不需要游戏版本", !ResourceCatalog.NeedsGameVersion("modpack"), "modpack → false");
            Ok("资源包 / 光影不需要游戏版本",
                !ResourceCatalog.NeedsGameVersion("resourcepack") && !ResourceCatalog.NeedsGameVersion("shader"),
                "resourcepack / shader → false");
            Ok("只有 Mod 需要加载器", ResourceCatalog.NeedsLoader("mod") && !ResourceCatalog.NeedsLoader("shader"),
                "mod → true / shader → false");
            Ok("CurseForge 地图使用 Worlds 分类", CurseForge.ClassIdOf("world") == 17, "classId 17");

            var pack = MakeEntry(ResourceCatalog.SourceModrinth, "fabulously-optimized", "Fabulously Optimized",
                "robotkoer", "modpack", 5000000L, 4, new[] { "1.21.1" }, null);
            var rows = ResourceCatalog.FilterByFileCount(ResourceCatalog.Merge(new[] { pack }), null, null,
                e => e.VersionCount);
            Ok("整合包不校验版本也留得住", rows.Count == 1 && rows[0].Primary.VersionCount == 4,
                rows.Count + " 行，目标版本 " + ResourceCatalog.FirstGameVersion(pack.GameVersions));
        }

        private static void TestModCombinationFilter()
        {
            var fabricOk = MakeEntry(ResourceCatalog.SourceModrinth, "sodium", "Sodium", "jellysquid", "mod",
                1000L, 3, new[] { "1.21.1" }, new[] { "fabric" });
            var forgeOnly = MakeEntry(ResourceCatalog.SourceModrinth, "embeddium", "Embeddium", "embeddedt", "mod",
                900L, 3, new[] { "1.21.1" }, new[] { "forge" });
            var noFile = MakeEntry(ResourceCatalog.SourceModrinth, "ghost", "Ghost Mod", "nobody", "mod",
                800L, 0, new[] { "1.21.1" }, new[] { "fabric" });
            var oldVersion = MakeEntry(ResourceCatalog.SourceModrinth, "old", "Old Mod", "someone", "mod",
                700L, 2, new[] { "1.12.2" }, new[] { "fabric" });

            var rows = ResourceCatalog.Merge(new[] { fabricOk, forgeOnly, noFile, oldVersion });
            var filtered = ResourceCatalog.FilterByFileCount(rows, "1.21.1", "fabric", e => e.VersionCount);
            Ok("组合过滤只剩真实可用的那条",
                filtered.Count == 1 && filtered[0].Primary.Id == "sodium",
                filtered.Count + " 行：" + string.Join(",", filtered.Select(r => r.Primary.Id)));
            Ok("加载器不同的被剔除", !filtered.Any(r => r.Entries.Any(e => e.Id == "embeddium")), "forge 条目被剔除");
            Ok("没有文件数的被剔除", !filtered.Any(r => r.Entries.Any(e => e.Id == "ghost")), "0 文件的被剔除");
            Ok("游戏版本不同的被剔除", !filtered.Any(r => r.Entries.Any(e => e.Id == "old")), "1.12.2 被剔除");
            Ok("无筛选条件时仍剔除 0 文件条目",
                ResourceCatalog.FilterByFileCount(rows, null, null, e => e.VersionCount).Count == 3,
                ResourceCatalog.FilterByFileCount(rows, null, null, e => e.VersionCount).Count + " 行");
        }

        private static void TestSourceFilter()
        {
            var mr = MakeEntry(ResourceCatalog.SourceModrinth, "jei", "JEI", "mezz", "mod", 1000L, 3,
                new[] { "1.21" }, new[] { "fabric" });
            var cf = MakeEntry(ResourceCatalog.SourceCurseForge, "238222", "JEI", "mezz", "mod", 2000L, 3,
                new[] { "1.21" }, new[] { "forge" });
            var onlyMr = MakeEntry(ResourceCatalog.SourceModrinth, "iris", "Iris", "coderbot", "mod", 500L, 2,
                new[] { "1.21" }, new[] { "fabric" });

            var rows = ResourceCatalog.Merge(new[] { mr, cf, onlyMr });
            var all = ResourceCatalog.FilterBySource(rows, ResourceCatalog.SourceAll);
            var cfOnly = ResourceCatalog.FilterBySource(rows, ResourceCatalog.SourceCurseForge);
            var mrOnly = ResourceCatalog.FilterBySource(rows, ResourceCatalog.SourceModrinth);

            Ok("全部来源不过滤", all.Count == 2 && all.Any(r => r.IsMerged), all.Count + " 行");
            Ok("只看 CurseForge 时剔除纯 Modrinth 条目",
                cfOnly.Count == 1 && cfOnly[0].Primary.Source == ResourceCatalog.SourceCurseForge,
                cfOnly.Count + " 行 / " + (cfOnly.Count > 0 ? cfOnly[0].Primary.Source : "无"));
            Ok("只看 Modrinth 时两行都在且主展示是 Modrinth",
                mrOnly.Count == 2 && mrOnly.All(r => r.Primary.Source == ResourceCatalog.SourceModrinth),
                mrOnly.Count + " 行");
        }

        private static void TestResourcePaging()
        {
            var modrinth = Modrinth.ParseSearchPage(
                "{\"total_hits\":27,\"hits\":[{\"project_id\":\"one\",\"slug\":\"sodium\",\"title\":\"Sodium\",\"icon_url\":\"https://example.org/one.png\"}]}",
                24, 24);
            Ok("Modrinth 分页按实际结果推进", modrinth.NextOffset == 25 &&
                modrinth.Items.Single().DisplayName.StartsWith("钠", StringComparison.Ordinal) &&
                modrinth.Items.Single().IconUrl == "https://example.org/one.png", "24 → 25");
            var last = Modrinth.ParseSearchPage("{\"total_hits\":24,\"hits\":[]}", 24, 24);
            Ok("Modrinth 空页停止翻页", last.NextOffset == null, "无下一页");

            var curse = CurseForge.ParseSearchPage(
                "{\"pagination\":{\"totalCount\":10500},\"data\":[{\"id\":1,\"slug\":\"jei\",\"name\":\"Just Enough Items\",\"logo\":{\"thumbnailUrl\":\"https://example.org/thumb.png\"}}]}",
                9999, 1);
            Ok("CurseForge 读取图标和中文名并遵守搜索上限", curse.NextOffset == null &&
                curse.Items.Single().DisplayName.Contains("物品管理器") &&
                curse.Items.Single().IconUrl == "https://example.org/thumb.png", "10000 条搜索上限");
        }

        private static void TestInstanceResources(string root)
        {
            string instance = Path.Combine(root, "local-packs");
            string worldDir = Path.Combine(instance, "saves", "示例世界");
            Directory.CreateDirectory(worldDir);
            Directory.CreateDirectory(Path.Combine(instance, "saves", "空文件夹"));
            System.IO.File.WriteAllText(Path.Combine(worldDir, "level.dat"), "");
            var worlds = InstanceResources.Worlds(instance);
            string target = InstanceResources.DirectoryFor(instance, "datapack", worlds.Single());
            Ok("只列出有效世界，数据包目录属于选中世界", target == Path.Combine(worldDir, "datapacks"), target);

            string source = Path.Combine(instance, "example.zip");
            using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
                zip.CreateEntry("pack.mcmeta");
            InstanceResources.ImportZip(source, target, "datapack");
            bool duplicateRejected = false;
            try { InstanceResources.ImportZip(source, target, "datapack"); }
            catch (IOException) { duplicateRejected = true; }
            Ok("本地包导入后可见且不会覆盖同名文件", duplicateRejected &&
                InstanceResources.List(target, "datapack").Single().Name == "example.zip" &&
                Directory.GetFiles(target).Length == 1, "示例世界/datapacks/example.zip");

            var pack = InstanceResources.List(target, "datapack").Single();
            InstanceResources.SetEnabled(target, pack, false);
            var disabled = InstanceResources.List(target, "datapack").Single();
            Ok("禁用数据包后仍可管理，且不在游戏扫描的目录层级", !disabled.Enabled && File.Exists(disabled.Path)
                && !File.Exists(pack.Path), disabled.Path);
            InstanceResources.SetEnabled(target, disabled, true);
            Ok("重新启用数据包恢复原路径", InstanceResources.List(target, "datapack").Single().Enabled
                && File.Exists(pack.Path), pack.Path);

            string mod = Path.Combine(root, "local-mod.jar");
            using (var zip = ZipFile.Open(mod, ZipArchiveMode.Create))
                zip.CreateEntry("fabric.mod.json");
            InstanceResources.ImportMod(mod, instance);
            bool modDuplicateRejected = false;
            try { InstanceResources.ImportMod(mod, instance); }
            catch (IOException) { modDuplicateRejected = true; }
            string installedMod = Path.Combine(instance, "mods", "local-mod.jar");
            Ok("本地 JAR 安装到选中实例并保留原文件", modDuplicateRejected && File.Exists(mod)
                && File.ReadAllBytes(mod).SequenceEqual(File.ReadAllBytes(installedMod)), installedMod);

            string resourceDirectory = InstanceResources.DirectoryFor(instance, "resourcepack", null);
            InstanceResources.ImportZip(source, resourceDirectory, "resourcepack");
            Ok("本地 ZIP 安装到实例资源包目录", File.Exists(Path.Combine(resourceDirectory, "example.zip")),
                resourceDirectory);

            string existing = Path.Combine(resourceDirectory, "pack.mcmeta");
            File.WriteAllText(existing, "existing");
            bool existingClientFilesProtected = false;
            try { ModpackInstaller.ExtractAll(source, resourceDirectory, CancellationToken.None, null, overwrite: false); }
            catch (IOException) { existingClientFilesProtected = true; }
            Ok("本地客户端 ZIP 不覆盖现有文件", existingClientFilesProtected &&
                File.ReadAllText(existing) == "existing", resourceDirectory);
        }

        private static void TestLoaderReplacementCommit(string root)
        {
            string directory = Path.Combine(root, "loader-replace");
            Directory.CreateDirectory(directory);
            string json = Path.Combine(directory, "instance.json");
            string jar = Path.Combine(directory, "instance.jar");
            string stagedJson = Path.Combine(directory, "staged.json");
            string stagedJar = Path.Combine(directory, "staged.jar");
            string options = Path.Combine(directory, "options.txt");
            File.WriteAllText(jar, "existing jar");
            File.WriteAllText(options, "instance data");
            File.WriteAllText(stagedJar, "new jar");
            bool rolledBack = false;
            try { MergedInstaller.CommitReplacement(stagedJson, stagedJar, json, jar); }
            catch (IOException) { rolledBack = File.ReadAllText(jar) == "existing jar"; }
            Ok("替换加载器的元数据提交失败时恢复原 JAR", rolledBack, jar);

            File.WriteAllText(json, "existing metadata");
            File.WriteAllText(stagedJson, "new metadata");
            File.WriteAllText(stagedJar, "new jar");
            MergedInstaller.CommitReplacement(stagedJson, stagedJar, json, jar);
            Ok("替换加载器只更新启动文件", File.ReadAllText(json) == "new metadata" &&
                File.ReadAllText(jar) == "new jar" && File.ReadAllText(options) == "instance data", directory);
        }

        private static void TestAccountSkinCache()
        {
            var uri = new Uri("pack://application:,,,/Assets/Skins/alex.png");
            using (var source = System.Windows.Application.GetResourceStream(uri).Stream)
            using (var png = new MemoryStream())
            {
                source.CopyTo(png);
                byte[] sourcePng = png.ToArray();
                var account = new Account
                {
                    Type = AccountType.Microsoft,
                    ProfileSkinPng = Convert.ToBase64String(sourcePng),
                    ProfileSkinSlim = true
                };
                var config = new Config { Accounts = new List<Account> { account } };
                var loaded = Json.Ser.Deserialize<Config>(Json.Ser.Serialize(config));
                var preview = AccountAvatarLoader.CachedProfile(loaded.Accounts.Single());
                Ok("账户皮肤随配置保存并能离线读取", preview?.Slim == true && preview.Head.PixelWidth == 64, "PNG");
                int textureWidth = sourcePng[18] * 256 + sourcePng[19];
                Ok("全身预览保留原纹理像素且可导出原 PNG", preview != null &&
                    preview.Texture.PixelWidth == textureWidth && preview.Texture.PixelHeight == textureWidth &&
                    preview.Texture.IsFrozen &&
                    preview.Png.SequenceEqual(sourcePng), "PNG");
            }
        }

        private static void TestCapeRequests()
        {
            var id = Guid.NewGuid();
            using (var equip = MicrosoftAuth.CreateCapeRequest("test-token", id))
            using (var hide = MicrosoftAuth.CreateCapeRequest("test-token", null))
            {
                var body = Json.ParseText(equip.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                Ok("正版披风佩戴和隐藏请求", equip.Method == System.Net.Http.HttpMethod.Put &&
                    hide.Method == System.Net.Http.HttpMethod.Delete &&
                    equip.RequestUri == hide.RequestUri && equip.RequestUri.AbsolutePath == "/minecraft/profile/capes/active" &&
                    equip.Headers.Authorization.Scheme == "Bearer" && Json.GetStr(body, "capeId") == id.ToString() &&
                    hide.Content == null, "Minecraft Services");
            }
        }

        private static void TestConfigMigration(string root)
        {
            string directory = Path.Combine(root, "config-migration");
            Directory.CreateDirectory(directory);
            string legacy = Path.Combine(directory, "legacy.json");
            string migrated = Path.Combine(directory, "local", "config.json");
            File.WriteAllText(legacy, "previous");
            Config.MoveLegacyFile(legacy, migrated);
            Ok("旧配置迁移并移除原文件", !File.Exists(legacy) && File.ReadAllText(migrated) == "previous", migrated);
            File.WriteAllText(legacy, "older");
            Config.MoveLegacyFile(legacy, migrated);
            Ok("迁移保留 AppData 中的现有配置", File.ReadAllText(migrated) == "previous" && File.Exists(legacy) &&
                Config.DataDirectory == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "X Craft Launcher"), Config.DataDirectory);
        }

        private static void TestLiquidGlass()
        {
            // 绿条距左边缘 10 像素，折射后在第 4 像素处也应可见。中央红线应保持锐利。
            var effect = new LiquidBackdropEffect();
            effect.Configure(new Size(100, 50), Color.FromArgb(0, 0, 0, 0));
            var visual = new DrawingVisual { Effect = effect };
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 100, 50));
                context.DrawRectangle(Brushes.Lime, null, new Rect(10, 0, 6, 50));
                context.DrawRectangle(Brushes.Red, null, new Rect(49, 0, 2, 50));
            }

            byte[] Render()
            {
                var bitmap = new RenderTargetBitmap(100, 50, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var pixels = new byte[100 * 50 * 4];
                bitmap.CopyPixels(pixels, 100 * 4, 0);
                return pixels;
            }

            const int edge = (25 * 100 + 4) * 4;
            const int centre = (25 * 100 + 50) * 4;
            byte[] normal = Render();
            Ok("液态玻璃边缘折射且圆角外透明", normal[3] == 0 && normal[edge + 1] > normal[edge + 2] + 100,
                "G=" + normal[edge + 1]);
            Ok("液态玻璃中心不模糊", normal[centre + 2] > 190 && normal[centre + 2 + 8] < 15,
                "R=" + normal[centre + 2]);
            effect.SetLight(null, true);
            byte[] pressed = Render();
            Ok("按下改变折射范围", pressed[edge + 1] < normal[edge + 1] - 80, "G=" + pressed[edge + 1]);
            effect.SetLight(new Vector(-0.9, 0), false);
            byte[] left = Render();
            effect.SetLight(new Vector(0.9, 0), false);
            byte[] right = Render();
            const int offset = 30 * 4;
            Ok("玻璃高光跟随指针", left[centre - offset] > right[centre - offset] &&
                left[centre + offset] < right[centre + offset], "左侧与右侧亮度交换");

            var frost = new FrostedBackdropEffect();
            frost.Resize(100, 50);
            visual.Effect = frost;
            byte[] diffuse = Render();
            Ok("毛玻璃底层单独柔化背景", diffuse[centre + 2] < normal[centre + 2] && diffuse[centre + 2 + 16] > 0,
                "R=" + diffuse[centre + 2]);

            foreach (bool light in new[] { false, true })
            {
                string theme = light ? "Coast" : "Twilight";
                var clear = LiquidGlass.CreatePalette(light, false);
                var tinted = LiquidGlass.CreatePalette(light, true);
                var surfaces = new[] { "CardBrush", "SidebarBrush", "ControlBrush", "InputBrush" };
                Ok("玻璃主题保留半透明毛玻璃表面", surfaces.All(key => clear[key] is GradientBrush brush &&
                    brush.GradientStops.All(stop => stop.Color.A > 0 && stop.Color.A < 255)), theme);
                Ok("降低透明度只调整液态玻璃", ((Color)tinted["GlassTint"]).A > ((Color)clear["GlassTint"]).A &&
                    surfaces.All(key => ((GradientBrush)clear[key]).GradientStops.Select(s => s.Color)
                        .SequenceEqual(((GradientBrush)tinted[key]).GradientStops.Select(s => s.Color))), theme);
                var palette = new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/" + theme + ".xaml") };
                string asset = ((ImageBrush)palette["LaunchBackdrop"]).ImageSource.ToString();
                Ok("主页默认横幅随深浅主题切换", asset.EndsWith(light ? "Coast.png" : "LaunchSquare.jpg",
                    StringComparison.OrdinalIgnoreCase), theme + " / " + asset);
            }
        }

        private static void TestZhNames()
        {
            string sample = "{ \"jei\": { \"name_zh\": \"JEI 物品管理器\", \"desc_zh\": \"查看合成表\" }," +
                            " \"sodium\": { \"name_zh\": \"钠\" } }";
            var map = ZhNames.Parse(sample);
            Ok("中文映射表解析", map.Count == 2 && map["jei"].NameZh == "JEI 物品管理器", map.Count + " 条");

            ZhNames.Override(map);
            Ok("中文映射命中", ZhNames.DisplayName("jei", "Just Enough Items") == "JEI 物品管理器",
                ZhNames.DisplayName("jei", "Just Enough Items"));
            Ok("中文映射按英文名也能命中", ZhNames.DisplayName("", "Sodium") == "钠", ZhNames.DisplayName("", "Sodium"));
            Ok("映射查不到回落英文", ZhNames.DisplayName("unknown-mod", "Unknown Mod") == "Unknown Mod",
                ZhNames.DisplayName("unknown-mod", "Unknown Mod"));
            Ok("映射查不到返回空", ZhNames.NameOf("nope", "Nope") == null, "null");

            ZhNames.Reset();
            ZhNames.EnsureLoaded();
            Ok("内置映射表可加载且不少于 50 条", ZhNames.Count >= 50, ZhNames.Count + " 条 · " + ZhNames.Source);
            Ok("内置表命中常用模组", ZhNames.NameOf("create", "Create") != null,
                ZhNames.NameOf("create", "Create") ?? "未命中");
        }

        private static void TestAppLog(string root)
        {
            string dir = Path.Combine(root, "applog");
            string previous = AppLog.BaseDir;
            try
            {
                AppLog.BaseDir = dir;
                AppLog.Info("自检写入一行");
                AppLog.Warn("自检警告");
                Ok("日志按天写文件", File.Exists(AppLog.Today), AppLog.Today);
                string[] tail = AppLog.Tail(10);
                Ok("日志内容可读回", tail.Length >= 2 && tail[0].Contains("自检写入一行"),
                    tail.Length + " 行 · " + (tail.Length > 0 ? tail[0] : ""));

                string old = AppLog.FileFor(DateTime.Now.AddDays(-30));
                File.WriteAllText(old, "old");
                int removed = AppLog.Prune(7);
                Ok("旧日志被清理", removed >= 1 && !File.Exists(old), "删除 " + removed + " 个");
            }
            finally
            {
                AppLog.BaseDir = previous;
            }
        }

        private static void Ok(string name, bool condition, string detail)
        {
            if (condition)
            {
                _pass++;
                Lines.Add(string.Format("PASS  {0} — {1}", name, detail));
            }
            else
            {
                _fail++;
                Lines.Add(string.Format("FAIL  {0} — {1}", name, detail));
            }
        }

        private static void Fail(string name, string detail)
        {
            _fail++;
            Lines.Add(string.Format("FAIL  {0} — {1}", name, detail));
        }

        private static void TryDelete(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch
            {
            }
        }

        private static void Write(string logPath)
        {
            try
            {
                string dir = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                System.IO.File.WriteAllLines(logPath, Lines, new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }
}
