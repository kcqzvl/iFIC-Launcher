# iFIC Launcher 0.1.0beta

//本启动器全程使用Vibe Coding制作。
//作者念念碎：服务器的朋友们推荐我用ai写点什么，有啥bug都写issue里吧！能修就修了，不会修我也会抽空回复+可以的话请外援的！

iFIC Launcher 是面向 Minecraft Java 版的 Windows、macOS 和 Linux 桌面启动器。界面支持简体中文和英文。

## 使用

1. 打开 iFIC Launcher，在「账户」添加离线档案，或在「设置」填入具备 Minecraft Java 版登录权限的 Microsoft 公共客户端 ID，再进行设备码登录。
2. 在「下载」加载版本。选好 Minecraft 版本、加载器及对应版本后，创建并安装本地版本。缺少匹配的 Java 时，启动器会下载 Mojang 提供的运行时。
3. 从首页启动游戏。「版本选择」提供导入、复制、修复和单独的 Java 与内存设定。「资源」支持本地文件以及从 Modrinth 安装和更新。启动失败时可从首页查看游戏日志和崩溃报告。

离线档案可运行已安装且依赖完整的单人游戏版本。导入支持含有同名版本 JSON 的已有 Minecraft 实例文件夹，例如 PCL2 或 HMCL 开启版本隔离后生成的目录。

## 构建与测试

使用 .NET 10 SDK。构建 Windows 安装程序需要 Inno Setup 6，Linux AppImage 需要 appimagetool，macOS 的 DMG 需要 hdiutil。移植包包含 .NET 运行时。Linux 上的 Microsoft 凭据持久化需要 Secret Service 和 secret-tool。

```shell
dotnet test
dotnet run --project src/iFIC.Launcher.App
```

| 平台 | 命令 | 发行文件 |
| --- | --- | --- |
| Windows x64 | `pwsh -File packaging/package.ps1` | 安装程序、便携 ZIP |
| macOS Intel | `bash packaging/package.sh osx-x64` | DMG |
| macOS Apple Silicon | `bash packaging/package.sh osx-arm64` | DMG |
| Linux x64 | `bash packaging/package.sh linux-x64` | AppImage、tar.gz |

三平台构建流程位于 `.github/workflows/build.yml`。输出和 SHA-256 校验清单位于 `artifacts/`。第一次安装游戏或使用 Modrinth 需要网络连接。

## 验收范围

- Windows 10 22H2／Windows 11 x64、macOS 13+ Intel 和 Apple Silicon，以及 Ubuntu 22.04+ x64 为目标环境。macOS 13/14 和其他目标组合须实机测过后才可列入已验证清单。
- 设置 `IFIC_SMOKE_DATA` 为独立测试数据目录后，`dotnet test --filter Category=LiveGame` 会执行真实安装和启动，并根据游戏日志检查初始化。可通过 `IFIC_SMOKE_VERSION` 和 `IFIC_SMOKE_LOADERS` 指定游戏版本及逗号分隔的加载器列表。
- Microsoft 登录验收需提供有效 Client ID 及持有 Minecraft Java 版的测试账号。

截至 2026-11-23，Windows 11 x64 已验证启动器窗口和 Minecraft 游戏初始化。Minecraft 1.21.1 的原版、Fabric、Quilt、Forge、NeoForge 均通过 Java 21 启动测试，Minecraft 1.12.2 原版通过 Java 8 启动测试。Linux x64 和两种 macOS 架构已完成自包含构建，实际桌面与游戏运行仍待对应设备验证。Microsoft 设备码登录和高 DPI 布局尚未完成实测。

版本文件与资源来自 Mojang 和各加载器上游。MinecraftLaunch 4.0.7 处理 Microsoft 登录的设备码和 Xbox／Minecraft 令牌交换。启动器自身管理校验、续传、版本隔离和进程参数。

## 开源许可证

iFIC Launcher 的源码采用 [MIT License](LICENSE)。第三方组件仍按各自的许可证分发，Minecraft 游戏文件和资源遵循其权利方的条款。
