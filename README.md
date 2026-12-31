# X Craft Launcher

一个从零写的 Minecraft 启动器，启动内核的算法照 `unpacked/PCL2-CSharp`（PCL 2.99 的反编译结果）实现。

![暮樱深色主题，示例游戏版本和离线账户](preview.png)

[查看晴屿浅色主题](preview-coast.png) · [主题插画与配色](Assets/README.md)

## 功能

### 主页
- 在版本列表中选中游戏，然后点「启动游戏」。没有本地版本时，可直接安装或选择现有目录。
- 点击左下角的账户头像，可添加、切换或移除离线、微软和皮肤站账户。
- 运行环境卡片显示 Java、内存、版本隔离状态和当前目录。点击右上角的调节图标可进入启动设置。
- 点击窗口右上角的月亮或太阳切换「暮樱」与「晴屿」。在「设置 → 外观」里可以预览主题并开启「减少动画」。启动器记住这两项选择，也会遵循 Windows 关闭动画的设置。

### 下载
- 分类：游戏本体 / 整合包 / Mod / 资源包 / 光影 / 数据包
- 下载页可选择 Modrinth 或 CurseForge 搜索。资源目录合并同一资源的多个来源时，优先展示下载量最高的来源，下载量相同则优先展示版本数更多的来源。
- **只生成一个版本**（和 PCL2 一样）：选加载器时原版文件照下（jar / libraries / assets），但加载器 json 会与原版 json **合并成一份自带全部内容的版本**（去掉 `inheritsFrom`），中间生成的原版版本目录会被删掉 —— 删了原版也不影响模组版启动
- 加载器版本只列该游戏版本支持的：
  - Fabric 走官方 meta（如 1.21.1 → 255 个 loader）
  - Forge 按 `<游戏版本>-` 前缀过滤
  - NeoForge 按版本号映射（1.20.2 → `20.2.x`、1.21.1 → `21.1.x`），1.20.2 之前直接判不支持
- 下载列表里**最新正式版标「推荐」**，默认只看正式版
- NeoForge 官方 maven 连不上时自动切 BMCLAPI 镜像

### 登录
- **多账户**：三种登录都能加多个，随时切换
- **离线**：昵称 + 离线 UUID（`OfflinePlayer:<name>` 的 MD5 v3）
- **微软正版**：设备码流程，设备码**自动复制到剪切板**，另有「复制代码 / 打开验证网页」按钮；令牌过期自动用 refresh_token 续期
  - 默认 client_id 是 PCL 的 Azure 应用，所以网页上会显示「PCL 启动器」；想显示自己的名字，要自己到 Azure 注册一个「移动和桌面应用」，把 client_id 填进设置页
  - 401 时会提示卡在哪一步（XBL / XSTS / Minecraft 登录 / 读档案）并附原始响应
- **皮肤站**：Yggdrasil `/authserver/authenticate` 登录，启动时自动挂 `authlib-injector.jar` 并预取服务器元数据（`-Dauthlibinjector.yggdrasil.prefetched`）

### 其他
- 设置页横向排列启动设置、下载与资源、外观。下载中心提供 Java 下载，选择游戏本体和 Forge 后，可勾选下载兼容的 OptiFine。
- 版本扫描：`inheritsFrom` 继承链合并、rules 判定、classpath 拼装、老版本 natives 解压、1.6 虚拟资源目录
- 游戏目录自动定位；Java 按版本要求的大版本自动匹配

## 编译

本机没有 .NET SDK，用 VS BuildTools 的 MSBuild + NuGet 里的 net48 参考程序集（已放在 `../tools/net48ref`）：

```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe' `
  XCraftLauncher.csproj /restore /p:Configuration=Release
```

产物：`bin\Release\XCraftLauncher.exe`（net48 / WPF，免安装）。

## 目录

```
XCraftLauncher/
├─ App.xaml(.cs)          应用入口与共享资源
├─ Themes/                深浅配色、矢量图标、控件样式与交互动效
├─ MainWindow.xaml(.cs)   主页 / 设置 / 关于 + 导航
├─ LoginWindow.xaml(.cs)  账户登录（离线 / 微软 / 皮肤站）
├─ Views/                 下载中心、实例管理、多开提醒与确认窗口
├─ Assets/                启动器图标与两套主题插画
└─ Core/
   ├─ Json.cs / Downloader.cs      JSON 与网络层
   ├─ Config.cs / Account.cs       配置与账户模型
   ├─ GameVersion.cs / VersionSpec.cs   版本扫描与继承链
   ├─ JavaFinder.cs / Launcher.cs        Java 探测与启动
   ├─ GameDownloader.cs            原版下载
   ├─ FabricInstaller.cs / ForgeInstaller.cs   加载器安装
   ├─ LoaderResolver.cs            按游戏版本过滤加载器
   ├─ MicrosoftAuth.cs             微软设备码登录
   └─ SkinSiteAuth.cs              皮肤站登录 + authlib-injector
```

## 已验证

加载器版本过滤（真实网络）：

```
=== 1.21.1 ===
  Fabric: 255 个，最新 0.20.1, 0.20.0, 0.19.5
  Forge: 69 个，最新 1.21.1-52.1.20
  NeoForge: 259 个（前缀 21.1.），最新 21.1.264
=== 1.20.1 ===
  Forge: 137 个；NeoForge: 0 个（1.20.2 之前不支持）
```

启动参数干跑（`D:\mc\.minecraft` 的 `1.21.1-Fabric 0.20.1`）：libraries 105、允许 78、classpath 79/79 存在。

## 本轮变更

- **修掉正版登录 401**：`Json.Get` 原来不支持数组下标，`DisplayClaims.xui.0.uhs` 永远取到 null，
  `identityToken` 变成 `XBL3.0 x=;<token>` 被 Minecraft 拒绝。现在支持 `a.0.b` 路径。
- 登录窗口和确认弹窗跟随当前主题。移除账户前会再次确认。
- 加载器版本加「推荐」（Fabric 稳定版 / Forge·NeoForge 最新正式版），默认选中
- **版本隔离**（设置页开关，默认开）：启动时 gameDir = `versions/<版本>/`，存档/mods/设置各自独立
- **游戏目录管理**：主目录 = 启动器同级 `.minecraft`（自动创建）、备用 = `%APPDATA%\.minecraft`、可添加自定义；设置页下拉切换
- 下载页新增「安装到」目录选择（默认当前/上次启动的目录），进度条旁显示**百分比 · 文件数 · MB/s**
- 删掉窗口尺寸设置，不再传 `--width/--height`，交给游戏自己记
- client_id 不在界面展示（配置文件里的 `MicrosoftClientId`，你要换自己的 Azure 应用改这里）
- **Mod / 资源包 / 光影 / 数据包 / 整合包**：接 Modrinth 搜索 + 下载到 `mods / resourcepacks / shaderpacks / datapacks / modpacks`

## 下一步

- 整合包一键安装（.mrpack 解析 + overrides 落地）
- 皮肤站角色选择、正版皮肤预览


## 许可证

本项目源码采用 [CC BY-NC-SA 4.0](LICENSE)。第三方组件、资源和商标保留其各自许可证及权利。
