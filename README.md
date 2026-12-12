<img src="Knossos.NET.Android/Icon.png" alt="Knossos.NET" width="96">

# Knossos.NET

Knossos.NET (KNet) is a launcher and mod manager for **FreeSpace Open**, the open-source engine for FreeSpace 2. Use it to install the engine, browse and update mods from Nebula, and manage builds and tools for mod development.

[Download Knossos.NET](https://knossoslauncher.com/) · [GitHub releases](https://github.com/KnossosNET/Knossos.NET/releases) · [Report an issue](https://github.com/KnossosNET/Knossos.NET/issues)

## Get started

1. Download a Desktop build for Windows, macOS, or Linux. Android builds are available as APKs on the releases page.
2. Open Knossos.NET and choose a library folder for mods and engine builds.
3. Browse Nebula, select a mod, and install it. Use the mod's Properties to manage versions, packages, and launch options.

Many mods require the retail FreeSpace 2 files. Standalone total conversions bundle the game content they need. [Knossos.NET downloads and setup](https://knossoslauncher.com/)

## Mods, libraries, and tools

- Install and manage mods in multiple libraries. Choose the destination when installing or move an installed version from **Properties → Local Files**.
- Reuse disk space with compressed VP archives and optional hardlinks between identical files in different versions. Editing a hardlinked file changes every version that references it. Create a developer version before editing installed content.
- Use filters and tags to find mods. Maintainers can propose additions through the [KNet resources repository](https://github.com/KnossosNET/KNet-General-Resources-Repo).
- Create developer versions, work with packages, and launch tools such as FRED from the launcher.
- Load legacy mod folders with a supported `mod.ini` when they are in the expected library location. [Supported mod.ini keys](https://wiki.hard-light.net/index.php/Mod.ini#KnossosNET_Support)
- Package a customized launcher for a total conversion with [Custom TC Mode](https://github.com/KnossosNET/Knet-CustomTc-Mode-Example).

### Launching across libraries

Knossos.NET resolves the selected mod, its dependencies, and enabled developer packages before launching FreeSpace Open. It queries the selected executable with `-get_flags json_v2`. When a compatible `bootstrap_version` is available, it passes a separate JSON manifest for each launch with `-bootstrap`. Older builds use `-mod` for single-library launches.

The manifest records the mount paths and order, each root's profile-relative `user_path`, and the owning mod. The selected mod still owns the settings and default write location. With the legacy `-mod` argument, the first entry is the primary mod.

Manifests live in `bootstrap/bootstrap-<id>.json` under the effective FSO preferences directory. Editors can reuse their original manifests when running the game. Failed launches remove their own manifests.

[Multi-library design](https://github.com/KnossosNET/Knossos.NET/issues/480) · [FSO bootstrap implementation](https://github.com/scp-fs2open/fs2open.github.com/pull/8086)

## Command line

Pass these arguments to the launcher executable for your platform.

| Arguments | Behavior |
| --- | --- |
| `-playmod <mod-id>` | Launch the highest installed version of the mod with its current settings. |
| `-version <version>` | Select a mod version for `-playmod`. |
| `-exec <type>` | Select `Release`, `Debug`, `Fred2`, `Fred2Debug`, `QtFred`, or `QtFredDebug`. `Default` uses Release. |
| `-build <id> -build-version <version>` | Override the engine build. `-build-version` also accepts `NewerStable`, `NewerNightly`, and `NewerRc`. When only a build version is supplied, the ID defaults to `FSO`. |
| `-cmdline "<arguments>"` | Pass additional arguments to the engine. |
| `-tool <tool-id>` | Start an installed development tool. |
| `-traymode` | Start the Desktop launcher in the system tray. |
| `-hardware` or `-software` | Override Desktop rendering. You can also set `KNET_RENDER_MODE` to `hardware` or `software`. |

You can copy a ready-to-use command from the mod's launch options. When launch arguments conflict, system settings take priority over the global command line, followed by the mod's command line. The mod's settings can disable the global command line for that mod.

## Build from source

Desktop and Android use Avalonia 12 and require the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Building in Visual Studio requires [Visual Studio 2026](https://learn.microsoft.com/dotnet/core/porting/versioning-sdk-msbuild-vs) with the .NET desktop development workload for Desktop. Desktop release packages are self-contained. See the [.NET 10 supported operating systems](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md) and [Avalonia platform support](https://docs.avaloniaui.net/docs/supported-platforms).

### Desktop

In Visual Studio, open [Knossos.NET.Desktop.slnf](Knossos.NET.Desktop.slnf). Desktop is the default startup project and the Android project stays unloaded. The Android workload is only needed for Android development.

```sh
dotnet build Knossos.NET.Desktop.slnf
dotnet run --project Knossos.NET.Desktop/Knossos.NET.Desktop.csproj
```

Use **Publish → Folder** in Visual Studio to select a Windows, Linux, or macOS target.

### Android

Install the .NET Android workload and Android SDK tools. In Visual Studio, open [Knossos.NET.slnx](Knossos.NET.slnx) and set `Knossos.NET.Android` as the startup project. Use an emulator or a device visible to ADB for testing.

```sh
dotnet workload install android
dotnet build Knossos.NET.Android/Knossos.NET.Android.csproj -c Release
adb devices -l
```

The signed APK is written under `Knossos.NET.Android/bin/Release/net10.0-android/`. For native build prerequisites, see the [Android native libraries guide](Knossos.NET.Android/natives/README.md).

Avalonia supplies SkiaSharp for both Desktop and Android. Android's SkiaSharp libraries must support [16 KB memory pages](https://developer.android.com/guide/practices/page-sizes).

### Regression checks

```sh
dotnet run --project tests/ModProperties.Checks/ModProperties.Checks.csproj
```

The [headless checks](tests/ModProperties.Checks/README.md) use a disposable library and cover mod workflows and layouts. Append `-- --libraries` to run the focused library and move checks.

## Contributing

- See [AGENTS.md](AGENTS.md) for repository layout and development conventions.
- Use the [Futuristic UI guide](Knossos.NET/Styles/README.md) for launcher views and shared styles.
- [Directory.Packages.props](Directory.Packages.props) tracks shared NuGet dependency versions. [VP.NET](VP.NET/) and [IonKiwi.lz4](IonKiwi.lz4/) are included in the repository.

Knossos.NET is distributed under the [GNU General Public License](LICENSE).
