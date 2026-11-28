# iFIC Launcher 1.0.0

> **Microsoft account sign-in is currently unavailable.** It is under review and will be supported in a future update.

[简体中文](README.md)

iFIC Launcher is a desktop launcher for Minecraft: Java Edition. It supports offline profiles and can install vanilla Minecraft or set up Fabric, Quilt, Forge, and NeoForge. The interface is available in Simplified Chinese and English.

## Downloads

[iFIC Launcher 1.0.0 stable release](https://github.com/kcqzvl/iFIC-Launcher/releases/tag/1.0.0)

| Platform | Download | How to open |
| --- | --- | --- |
| Windows x64 | [ific launcher - 1.0.0.exe](https://github.com/kcqzvl/iFIC-Launcher/releases/download/1.0.0/ific.launcher.-.1.0.0.exe) | Double-click the EXE. |
| macOS Intel | [iFIC-Launcher-osx-x64.dmg](https://github.com/kcqzvl/iFIC-Launcher/releases/download/1.0.0/iFIC-Launcher-osx-x64.dmg) | Open the DMG and drag the app into Applications. |
| macOS Apple Silicon | [iFIC-Launcher-osx-arm64.dmg](https://github.com/kcqzvl/iFIC-Launcher/releases/download/1.0.0/iFIC-Launcher-osx-arm64.dmg) | Open the DMG and drag the app into Applications. |

The release files bundle the .NET 10 runtime, so you can run the launcher without installing .NET separately. Linux packaging is on hold.

## Getting Started

1. Open iFIC Launcher and add an offline profile under **Accounts**.
2. Open **Downloads** to load the version list. Choose a Minecraft version and, if needed, a mod loader and its version. Create and install the local version. If the required Java runtime is missing, the launcher downloads it from Mojang.
3. Launch the game from the home screen. **Version selection** reads the `versions` folder in the game directory configured in Settings. It also lets you import, copy, and repair versions and set Java and memory options for each one. If the game fails to start, check the game log and crash report from the home screen.

Offline profiles can run installed single-player versions once all dependencies are present. You can import an existing instance folder that contains a version JSON file with the same name as the folder. This includes folders created by PCL2 or HMCL with version isolation enabled.

**Settings → Version isolation** is on by default. When enabled, recognized local versions store saves and mods in their own folders. When disabled, the game uses the directory configured in Settings. Select **Save settings** to apply the change.

After the game starts, you can close the launcher or select and start another isolated version. To run two instances of the same Minecraft version, copy it in **Version selection** and install the copy. Each launch has its own log, which continues to be written after the launcher closes.

## Build and Test

Use the .NET 10 SDK. Building a macOS DMG also requires `hdiutil`.

```shell
dotnet test
dotnet run --project src/iFIC.Launcher.App
```

| Platform | Command | Release file |
| --- | --- | --- |
| Windows x64 | `pwsh -File packaging/package.ps1` | Standalone EXE |
| macOS Intel | `bash packaging/package.sh osx-x64` | DMG |
| macOS Apple Silicon | `bash packaging/package.sh osx-arm64` | DMG |

The Windows and macOS build workflow is in `.github/workflows/build.yml`. Build outputs and SHA-256 checksum files are written to `artifacts/`. Installing the game for the first time requires an internet connection.

To test Microsoft sign-in, maintainers can set the GitHub repository variable `IFIC_MICROSOFT_CLIENT_ID` or pass the `IFICMicrosoftClientId` MSBuild property when building locally. The app registration must support personal Microsoft accounts and have permission to sign in to Minecraft: Java Edition. For browser sign-in, register `http://localhost/` under **Mobile and desktop applications**. The launcher selects the callback port at sign-in. To use a custom app registration, select **Settings → Microsoft sign-in → Client ID sign-in**.

If Microsoft reports an invalid `redirect_uri`, select **Use a device code** in the launcher's sign-in window. The launcher copies the code before opening Microsoft's verification page. Paste the code there and confirm. Maintainers can check in Microsoft Entra that `http://localhost/` is registered as a redirect URI for mobile and desktop applications.

## Verification

- Target environments include Windows 10 22H2 and Windows 11 x64, macOS 13 or later on Intel and Apple Silicon, and Ubuntu 22.04 or later on x64. macOS 13 and 14 and other target configurations still require testing on the corresponding hardware before they can be listed as verified.
- Set `IFIC_SMOKE_DATA` to a dedicated test data directory and run `dotnet test --filter Category=LiveGame` to install and launch Minecraft. The tests check the game log for successful initialization. Set `IFIC_SMOKE_VERSION` to choose the game version and `IFIC_SMOKE_LOADERS` to provide a comma-separated list of loaders.
- To verify Microsoft sign-in, use a valid client ID and a test account that owns Minecraft: Java Edition.

As of November 23, 2026, opening the launcher window and initializing Minecraft had been verified on Windows 11 x64. Minecraft 1.21.1 passed launch tests on Java 21 with vanilla, Fabric, Quilt, Forge, and NeoForge. Vanilla Minecraft 1.12.2 passed the same check on Java 8. Self-contained builds were produced for Linux x64 and both macOS architectures. Desktop and game launch tests on those platforms, Microsoft sign-in with a real account, and high-DPI layout testing are still pending.

Game version files and assets come from Mojang and the respective mod loader projects. MinecraftLaunch 4.0.7 handles Microsoft device-code sign-in and Xbox and Minecraft token exchange. The launcher handles file verification, resumable downloads, version isolation, and game process arguments.

## License

iFIC Launcher source code is available under the [MIT License](LICENSE). Third-party components are distributed under their respective licenses. Minecraft game files and assets are subject to their rights holders' terms.
