# iFIC Launcher 1.0.0

iFIC Launcher 是 Minecraft Java 版桌面启动器，支持微软账号登录和离线档案，可安装原版及 Fabric、Quilt、Forge、NeoForge。界面支持简体中文和英文。

## 下载

[iFIC Launcher 1.0.0 正式版](https://github.com/kcqzvl/iFIC-Launcher/releases/tag/1.0.0)

| 平台 | 下载 | 打开方式 |
| --- | --- | --- |
| Windows x64 | [ific launcher - 1.0.0.exe](https://github.com/kcqzvl/iFIC-Launcher/releases/download/1.0.0/ific.launcher.-.1.0.0.exe) | 双击 EXE 即可运行 |
| macOS Intel | [iFIC-Launcher-osx-x64.dmg](https://github.com/kcqzvl/iFIC-Launcher/releases/download/1.0.0/iFIC-Launcher-osx-x64.dmg) | 打开 DMG，将应用拖入「应用程序」 |
| macOS Apple Silicon | [iFIC-Launcher-osx-arm64.dmg](https://github.com/kcqzvl/iFIC-Launcher/releases/download/1.0.0/iFIC-Launcher-osx-arm64.dmg) | 打开 DMG，将应用拖入「应用程序」 |

发行文件已包含 .NET 运行时。Linux 打包暂缓。

## 使用

1. 打开 iFIC Launcher，在「账户」添加离线档案或正版账号。正版账号默认在系统浏览器完成微软授权，可在「设置 → 正版登录方式」切换为设备码登录。
2. 在「下载」加载版本。选好 Minecraft 版本、加载器及对应版本后，创建并安装本地版本。缺少匹配的 Java 时，启动器会下载 Mojang 提供的运行时。
3. 从首页启动游戏。「版本选择」自动读取设置中游戏目录的 `versions` 文件夹，并提供导入、复制、修复和单独的 Java 与内存设定。启动失败时可从首页查看游戏日志和崩溃报告。

离线档案可运行已安装且依赖完整的单人游戏版本。导入支持含有同名版本 JSON 的已有 Minecraft 实例文件夹，例如 PCL2 或 HMCL 开启版本隔离后生成的目录。

「设置 → 版本隔离」默认开启。开启时，已识别的本地版本使用自己的版本文件夹存放存档和模组。关闭后，游戏改用设置中的游戏目录。修改后点击「保存设置」。

游戏运行后可以关闭启动器，也可以选用另一个独立版本继续启动。要同时打开同一 Minecraft 版本，可先在「版本选择」中复制版本并安装该副本。每次启动单独保存日志，关闭启动器后日志仍会写入。

## 构建与测试

使用 .NET 10 SDK。构建 macOS DMG 需要 `hdiutil`。

```shell
dotnet test
dotnet run --project src/iFIC.Launcher.App
```

| 平台 | 命令 | 发行文件 |
| --- | --- | --- |
| Windows x64 | `pwsh -File packaging/package.ps1` | 单文件 EXE |
| macOS Intel | `bash packaging/package.sh osx-x64` | DMG |
| macOS Apple Silicon | `bash packaging/package.sh osx-arm64` | DMG |

Windows 和 macOS 构建流程位于 `.github/workflows/build.yml`。输出和 SHA-256 校验清单位于 `artifacts/`。第一次安装游戏需要网络连接。

微软浏览器登录和设备码登录使用构建自带的 iFIC 应用配置，玩家可直接使用微软账号登录。维护者如需替换默认应用，可设置 GitHub 仓库变量 `IFIC_MICROSOFT_CLIENT_ID` 或在本地构建中指定 MSBuild 属性 `IFICMicrosoftClientId`。所用应用需支持个人 Microsoft 账户并具备 Minecraft Java 版登录权限。浏览器登录需在「移动和桌面应用程序」平台登记 `http://localhost/`，回跳端口在登录时由启动器分配。自定义应用也可在「设置 → 正版登录方式 → Client ID 登录」中选择。

如果微软页面报告 `redirect_uri` 无效，可在 iFIC 的等待窗口点「改用设备码」。启动器会先复制设备码，然后打开微软验证页。在验证页粘贴设备码并确认即可。维护者可在 Microsoft Entra 检查 `http://localhost/` 是否已登记为移动和桌面应用程序的回跳地址。

## 验收范围

- Windows 10 22H2／Windows 11 x64、macOS 13+ Intel 和 Apple Silicon，以及 Ubuntu 22.04+ x64 为目标环境。macOS 13/14 和其他目标组合须实机测过后才可列入已验证清单。
- 设置 `IFIC_SMOKE_DATA` 为独立测试数据目录后，`dotnet test --filter Category=LiveGame` 会执行真实安装和启动，并根据游戏日志检查初始化。可通过 `IFIC_SMOKE_VERSION` 和 `IFIC_SMOKE_LOADERS` 指定游戏版本及逗号分隔的加载器列表。
- Microsoft 登录验收需提供有效 Client ID 及持有 Minecraft Java 版的测试账号。

截至 2026-11-23，Windows 11 x64 已验证启动器窗口和 Minecraft 游戏初始化。Minecraft 1.21.1 的原版、Fabric、Quilt、Forge、NeoForge 均通过 Java 21 启动测试，Minecraft 1.12.2 原版通过 Java 8 启动测试。Linux x64 和两种 macOS 架构已完成自包含构建，实际桌面与游戏运行仍待对应设备验证。Microsoft 真人账户登录和高 DPI 布局尚未完成实测。

版本文件与资源来自 Mojang 和各加载器上游。MinecraftLaunch 4.0.7 处理 Microsoft 登录的设备码和 Xbox／Minecraft 令牌交换。启动器自身管理校验、续传、版本隔离和进程参数。

## 开源许可证

iFIC Launcher 的源码采用 [MIT License](LICENSE)。第三方组件仍按各自的许可证分发，Minecraft 游戏文件和资源遵循其权利方的条款。
