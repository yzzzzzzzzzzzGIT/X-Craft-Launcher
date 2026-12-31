# X Craft Launcher

A Minecraft launcher for Windows. Single portable executable, no installation, double-click and go.

Supports Microsoft, offline and authlib-injector accounts; installs game versions, modpacks, mods, resource packs and shaders; drag a modpack in and it imports. The interface is in Chinese, and the mod list tries to show Chinese names where it can.

![Twilight theme with sample versions and an offline account](preview.png)

[Preview the light Coast theme](preview-coast.png) · [Theme artwork and palettes](Assets/README.md)

Use the moon or sun in the title bar to switch themes. In **设置 → 外观** (Settings → Appearance), you can preview both themes or enable **减少动画** (Reduce motion). Your preferences are saved. The launcher also respects the Windows animation setting.

---

## Quick start

1. Download `XCraftLauncher.exe` and run it (requires .NET Framework 4.8, which ships with Windows 10/11)
2. Pick a game directory on first run, or keep the default `.minecraft`
3. On the Download page, install a version, e.g. `1.21.1` + `Fabric`
4. Go back to Home and hit Launch

No Java installed? The launcher downloads the matching Java runtime for you.

---

## What it does

### Launching

- One click to launch from the version list; loader and vanilla are merged into a single version folder, so deleting vanilla does not break the modded install
- Automatic memory allocation: `-Xmx` is derived from your physical RAM and Java version, no guesswork
- Frees idle working sets before launch so the game gets the memory
- If the game crashes, it parses the log and exit code and tells you whether it was memory, a mod conflict, or a wrong Java version

### Accounts

- **Offline**: type any name
- **Microsoft**: device-code flow, code copied to the clipboard automatically, tokens refreshed in the background
- **Authlib / skin sites**: enter the server URL, `authlib-injector` is mounted at launch

Multiple accounts can be stored and switched from the home page.

### Downloads and mods

- All categories: game, modpack, mod, resource pack, shader, datapack
- Loaders: Fabric, Forge, NeoForge and OptiFine
- **Modpack import**: `.mrpack`, CurseForge zips and client zips — drop it in and it installs
- **Mod management**: local scan, update check, enable/disable, dependency check
- The Downloads page lets you search Modrinth or CurseForge. When the resource catalog merges entries for the same project, it displays the source with the highest download count and uses version count to break ties.
- Each row shows Chinese name, category, download count and the supported version range — no need to open the detail page to guess
- Download sources are benchmarked automatically; if the official source fails, it falls back to a mirror

### Multi-instance

Launch the same version several times at once; each instance keeps its own mods and config. You are warned before starting a second one, and memory is split across instances so one instance cannot eat the whole machine.

---

## FAQ

**Says .NET Framework is missing?**
Install .NET Framework 4.8 — Windows 10 1903 and later include it.

**Java-related error on launch?**
Check the Java path in Settings first. To install a runtime, use **设置 → 启动设置 → 下载 Java**.

**Modpack imports but the game will not start?**
Usually the bundled Java version is wrong, or the pack contains server-only mods. The crash analysis names the actual cause.

**Mod list shows English names?**
The built-in Chinese table only covers common mods; anything not covered shows the original name. This is expected and does not affect anything.

**Will it damage my game directory?**
No. It only writes standard subfolders (`versions`, `mods`, `libraries`) inside the directory you chose. Removing the launcher does not affect installed games.

---

## Building from source

Requires Visual Studio Build Tools (MSBuild) and the .NET Framework 4.8 reference assemblies.

The repo contains no `bin/`, no `obj/` and no reference assemblies. Unpack the NuGet package `Microsoft.NETFramework.ReferenceAssemblies.net48` into `tools/net48ref` next to the project directory, because `XCraftLauncher.csproj` uses a relative path:

```
<TargetFrameworkRootPath>$(MSBuildThisFileDirectory)..\tools\net48ref\build\</TargetFrameworkRootPath>
```

Build:

```powershell
& "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe" `
  XCraftLauncher.csproj /restore /t:Rebuild /p:Configuration=Release `
  /p:TargetFrameworkRootPath=..\tools\net48ref\build
```

Output: `bin\Release\XCraftLauncher.exe`.

Self-test (does not start the game):

```powershell
.\bin\Release\XCraftLauncher.exe --selftest
```

---

## Notes

- Not affiliated with Mojang or Microsoft in any way
- For learning and personal use only; please buy the game
- Version JSON handling follows the publicly observable behaviour of PCL2; the code here is an independent implementation


## License

Source code is licensed under [CC BY-NC-SA 4.0](LICENSE). Third-party components, assets and trademarks remain subject to their respective licenses and rights.
