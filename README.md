# MC Mod Migrator

## 给普通用户的发布包（推荐）

从 [GitHub Releases](https://github.com/CsOH-Lawrence/MC_Mod_Migrator/releases/latest) 下载适合设备的安装包。

- Windows：下载 Windows ZIP，完整解压后双击 **MC Mod Migrator.exe**。替换同目录的 `Background.jpg` 可自定义背景。
- Apple 芯片 Mac：下载文件名带 **arm64** 的 DMG，把应用拖进「应用程序」。
- Intel Mac：使用 **x64** DMG，安装方式相同。

选择来源和目标实例的 `mods` 文件夹，再选目标版本与加载器。两个选择框初始留空。启动时会从 Mojang 更新正式版清单；离线时使用随包清单，也可以输入版本号。程序按 JAR 内部元数据识别模组，文件名出现乱码时仍可读取 ID。遇到同 ID 的多个来源文件，请只勾选一个版本。

以下是开发者的 Electron 打包命令。玩家可直接使用上方发布包。

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\package-electron.ps1 -Platform win32 -Architecture x64
```

### Windows 原生免 Node 版

已编译的 `release/MC Mod Migrator.exe` 是 Windows 原生桌面程序：双击运行后直接用“浏览...”选择两个 `mods` 文件夹，不启动浏览器、不需要 Node.js。它使用 Windows 自带的 .NET Framework 4.x（Windows 10/11 通常已包含）；重新编译脚本在 `native-windows/build.bat`。

迁移结束后，Windows 原生版会将完整日志自动写入 exe 同级的 `logs/migration-日期-时间.log`。macOS 版按系统权限规范写入 `~/Library/Logs/MC Mod Migrator/`，完成页会显示确切路径。

脚本会下载官方 Electron 发布包；可将 `-Architecture x64` 改成 `arm64`。macOS 包同样可在 Windows 上准备：`-Platform darwin -Architecture arm64`。正式公开发布前仍建议在 macOS 上进行代码签名与公证，避免 Gatekeeper 警告。

### macOS DMG 发布包

在 **macOS** 电脑上执行以下脚本，即可生成“拖入应用程序文件夹”的 DMG；最终用户不需要安装 Node.js。Apple Silicon 使用 `arm64`，Intel 使用 `x64`：

```bash
chmod +x scripts/package-macos.sh
./scripts/package-macos.sh arm64
```

输出为 `dist/MC Mod Migrator-macos-arm64.dmg`。公开分发前应在 Mac 上对应用签名并公证，否则 Gatekeeper 会显示安全提示。

## 开发者调试方式

Windows / macOS 本地模组版本迁移器。在 Windows 双击 `start.bat`；在 macOS 首次运行前执行 `chmod +x start.command`，随后双击 `start.command`（或在终端运行 `zsh start.command`）。浏览器打开后选择来源与目标 `mods` 文件夹，再填入目标 Minecraft 版本和加载器。

如果系统的原生文件夹对话框没有出现，可以直接把 `mods` 文件夹的完整路径粘贴到对应输入框，来源路径确认后会立即开始扫描。

它会读取 JAR 内的 Fabric / Forge / NeoForge / Quilt 元数据，默认锁定加载器核心，优先从 Modrinth 下载与目标版本、加载器相符的发布文件；没有可用版本时，会递归跳过依赖它的模组。

对每个成功迁移的模组，它还会检查来源 `mods` 文件夹同级的 `config` 目录。名称或路径中能匹配模组内部 ID/名称的 JSON、TOML、CFG、CONF、Properties、TXT 文件会复制到目标实例的同级 `config` 目录。因此如 `config/tweakeroo.json` 的 Tweakeroo 快捷键会一并带走。目标已有且内容不同的配置会先保存为 `*.migrator-backup`，再写入迁移的配置。

## 注意

- 目标文件夹会写入下载的 JAR；请先备份自己的整合包。
- Windows 原生版使用 Modrinth。Electron 版还支持在设置中填入 CurseForge API key 进行补充检索。
- MCMOD 没有适用于此用途的稳定公开下载 API，因此仅作为人工核验入口。
