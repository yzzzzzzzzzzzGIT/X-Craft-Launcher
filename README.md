# X Craft Launcher

面向 Windows 的 Minecraft 启动器，C# + WPF，目标框架 .NET Framework 4.8，免安装单文件运行。

启动内核参照 PCL2 的版本 JSON 规范实现：`inheritsFrom` 继承链合并、rules 判定、classpath 拼装、老版本 natives 解压、1.6 虚拟资源目录。

![预览](preview.png)

## 功能

### 启动与实例
- 版本列表选版本直接启动，加载器版本与游戏版本合并成单一版本目录，删掉原版也不影响模组版启动
- 多实例管理：同一游戏版本可开多个实例（不同的 mods / 配置互不干扰）
- 内存自动分配：按物理内存与 Java 大版本生成 JVM 参数，含分代与 G1 相关调优
- 崩溃分析：解析游戏日志与退出码，定位常见崩溃原因（内存不足、模组冲突、Java 版本不符等）
- 窗口尺寸、JVM 参数、游戏目录等设置项

### 多账户
- 离线账户：昵称 + 离线 UUID（`OfflinePlayer:<name>` 的 MD5 v3）
- 微软正版：设备码流程，设备码自动复制到剪贴板，令牌过期用 refresh_token 续期
- 皮肤站：Yggdrasil `/authserver/authenticate` 登录，启动时自动挂 `authlib-injector.jar` 并预取元数据
- 三种账户都能加多个，随时切换

### 下载与模组
- 分类：游戏本体 / 整合包 / Mod / 资源包 / 光影 / 数据包
- 加载器：Fabric（官方 meta）、Forge（版本前缀过滤）、NeoForge（版本号映射）、OptiFine
- 整合包导入导出（Modrinth / CurseForge 格式）
- 模组管理：本地扫描、指纹匹配、依赖检查、启停
- 源切换与镜像回退，官方源连不上时自动切到 BMCLAPI
- Java 自动下载安装（按版本要求匹配大版本）
- 中文化列表：模组 / 资源包 / 光影名称走本地 `data/zh-names.json` 映射

## 编译

需要 Visual Studio Build Tools（MSBuild）与 .NET Framework 4.8 参考程序集。

本仓库不含 `bin/`、`obj/`，也不含参考程序集。参考程序集（NuGet 包 `Microsoft.NETFramework.ReferenceAssemblies.net48`）的解包内容要放到与项目目录同级的 `tools/net48ref`，因为 `XCraftLauncher.csproj` 里写的是：

```
<TargetFrameworkRootPath>$(MSBuildThisFileDirectory)..\tools\net48ref\build\</TargetFrameworkRootPath>
```

目录摆成这样：

```
<工作目录>/
├─ X Craft Launcher/     本仓库
└─ tools/net48ref/       参考程序集解包结果（含 build/、package/ 等）
```

编译命令：

```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe' `
  'XCraftLauncher.csproj' /p:Configuration=Release /p:Platform=AnyCPU
```

产物为 `bin\Release\XCraftLauncher.exe`（net48 / WPF，免安装）。首次运行会在程序目录生成 `XCraftLauncher.config.json` 保存账户令牌与 CurseForge API Key，该文件已被 `.gitignore` 排除，不要提交。

## 目录结构

```
X Craft Launcher/
├─ App.xaml(.cs)              应用入口与深色主题资源
├─ MainWindow.xaml(.cs)       主窗口：版本列表、导航、启动
├─ LoginWindow.xaml(.cs)      登录窗口（离线 / 微软 / 皮肤站）
├─ Views/                     下载页、实例页、多实例警告窗
├─ Core/                      核心逻辑
│  ├─ Launcher.cs             组装启动命令行
│  ├─ GameVersion.cs          版本 JSON 解析与继承合并
│  ├─ MergedInstaller.cs      原版 + 加载器合并安装
│  ├─ GameDownloader.cs       游戏文件下载
│  ├─ Fabric/Forge/NeoForge/OptiFine Installer  各加载器安装
│  ├─ ModInstaller / ModScanner / ModpackInstaller / PackExporter  模组与整合包
│  ├─ MicrosoftAuth / SkinSiteAuth / Account      账户
│  ├─ JdkInstaller / JavaFinder                   Java 检测与下载
│  ├─ MemoryTuner / MemoryCleaner / MemoryDisplay 内存
│  ├─ CrashAnalyzer / VersionIntegrity / LaunchProbe  诊断
│  └─ Downloader / Mirror / SourceBench / TaskProgress  网络与进度
├─ Assets/                    图标资源
├─ data/zh-names.json         中英文名称映射
└─ XCraftLauncher.csproj      项目文件
```

## 许可证

原项目未附 LICENSE 文件，本项目**仅供学习交流**，请勿用于商业用途。游戏资源版权归 Mojang / Microsoft 所有，启动器本身与它们无关联。