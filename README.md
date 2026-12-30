# X Craft Launcher

一个给 Windows 用的 Minecraft 启动器，单文件免安装，双击就能跑。

支持正版登录、离线登录和皮肤站登录；能装游戏本体、整合包、模组、资源包和光影；整合包拖进去就能导入。界面是中文的，模组列表也尽量显示中文名。

![预览](preview.png)

> English README: [README.en.md](README.en.md)

---

## 快速开始

1. 下载 `XCraftLauncher.exe`，双击运行（需要系统里装了 .NET Framework 4.8，Win10/11 一般自带）
2. 第一次打开会让你选游戏目录，或者直接用默认的 `.minecraft`
3. 在「下载」页装一个游戏版本，比如 `1.21.1` + `Fabric`
4. 回主页点启动

没有 Java 也没关系，启动器会自己下对应的 Java 版本装好。

---

## 能做什么

### 启动游戏

- 版本列表里点一下就能启动，加载器和原版会合并成一个版本目录，删掉原版不影响模组版
- 内存自动分配：按你的物理内存和 Java 版本算好 `-Xmx`，不用自己琢磨给多少
- 启动前自动清一遍空闲内存，把能用的都给游戏
- 游戏崩了会自动分析日志和退出码，告诉你是内存不够、模组冲突还是 Java 版本不对

### 账户

- **离线登录**：随便填个名字就能玩
- **微软正版**：走设备码流程，设备码自动复制到剪贴板，登录状态过期会自动续期
- **皮肤站**：填服务器地址登录，启动时自动挂载 `authlib-injector`

可以同时存多个账户，主页一键切换。

### 下载与模组

- 分类齐全：游戏本体、整合包、模组、资源包、光影、数据包
- 加载器支持 Fabric、Forge、NeoForge 和 OptiFine
- **整合包导入**：`.mrpack`、CurseForge 压缩包、客户端 zip 都支持，拖进来就装
- **模组管理**：本地扫描、检测更新、一键启停、依赖检查
- **多来源合并**：同一个模组在 Modrinth 和 CurseForge 都有时合成一条展示，取版本最全、下载量最高的那个
- 列表直接显示中文名、分类、下载量和支持的版本区间，不用点进去猜
- 下载源自动测速，官方源连不上会自己切到镜像

### 多开

同一个版本可以同时开多个，每个实例的模组和配置互不干扰。开第二个之前会先提醒你，内存也会按实例数自动分摊，不会一个实例把内存吃光。

---

## 常见问题

**提示缺少 .NET Framework？**
装一下 .NET Framework 4.8，微软官网有，Win10 1903 以后系统自带。

**启动报 Java 相关错误？**
先看「设置」里的 Java 路径是不是空的或者指错了。也可以直接让启动器自动下载：下载页 → Java → 选版本 → 安装。

**整合包导入后进不去游戏？**
多半是内置的 Java 版本不对，或者整合包里带了服务端专用的模组。崩溃分析里会写出具体原因。

**模组列表不显示中文？**
内置中文表只覆盖了常用模组，没收录的会显示英文原名。这是正常现象，不影响使用。

**游戏目录被搞坏了吗？**
不会。启动器只在你选择的目录里写 `versions`、`mods`、`libraries` 这些标准子目录，删掉启动器也不会影响已安装的游戏。

---

## 从源码构建

需要 Visual Studio Build Tools（MSBuild）和 .NET Framework 4.8 参考程序集。

仓库里不含 `bin/`、`obj/`，也不含参考程序集。把 NuGet 包 `Microsoft.NETFramework.ReferenceAssemblies.net48` 解包后的内容放到与项目目录同级的 `tools/net48ref`，因为 `XCraftLauncher.csproj` 里写的是相对路径：

```
<TargetFrameworkRootPath>$(MSBuildThisFileDirectory)..\tools\net48ref\build\</TargetFrameworkRootPath>
```

编译命令：

```powershell
& "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe" `
  XCraftLauncher.csproj /t:Rebuild /p:Configuration=Release `
  /p:TargetFrameworkRootPath=..\tools\net48ref\build
```

产物在 `bin\Release\XCraftLauncher.exe`。

自检（不需要启动游戏）：

```powershell
.\bin\Release\XCraftLauncher.exe --selftest
```

---

## 说明

- 本项目与 Mojang、Microsoft 无任何关联
- 只供学习交流，请支持正版
- 启动内核的版本 JSON 处理方式参考了 PCL2 的公开行为，代码为本项目独立实现

## 许可证

本项目中由项目权利人拥有权利的原创材料采用 [CC BY-NC-SA 4.0（署名-非商业性使用-相同方式共享 4.0 国际）](https://creativecommons.org/licenses/by-nc-sa/4.0/deed.zh-hans) 许可，完整条款见 [LICENSE](LICENSE)。第三方组件、素材和商标仍适用其各自的许可或权利声明，不因本项目许可而重新授权。
