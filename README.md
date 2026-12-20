# YARG Plugin Manager

A small app that installs [BepInEx](https://github.com/BepInEx/BepInEx) and plugins into [YARG](https://github.com/YARC-Official/YARG), **puts them back after the YARC Launcher updates YARG**, and keeps them up to date. For Linux (CachyOS, Bazzite, SteamOS) and Windows.

**Status: 0.1.0 (2026-12-20), first version.** Tested against fake YARG installs, with the real BepInEx download and the real Song Browser release zip; not yet on a real machine.

## Why

The YARC Launcher replaces the whole YARG folder on every update, which removes BepInEx, every plugin and their settings. Nightly updates come often. The plugins' own installers can put things back, but each plugin would need its own; this does it for all of them, in one place, with a window.

## What it does

- **Finds your YARG installs:** every version the YARC Launcher installed, including a moved install folder and the Flatpak launcher, and shows for each one whether BepInEx and each plugin is there.
- **Keeps plugins installed:** tick "Keep plugins installed here" for an install, and turn on **Run in the background**. From then on, after every YARG update it puts back BepInEx 5.4.23.6 (pinned, checksum-verified), the copy it keeps of that install's `BepInEx/plugins` and `BepInEx/config` (every plugin and its settings, including ones it didn't install, such as YargNetplay), and the plugins it manages. It runs as a systemd user service on Linux and from the login (the current user's Run key) on Windows; no admin rights.
- **Updates plugins** from their GitHub releases: YARG Song Browser and YARG On-Screen Keyboard for now. "Check for updates" in the window, or once a day in the background (and installs them without asking if you turn that on).
- **Adds a plugin from a release zip** (the plugins' release zips, or any zip with `plugins/<name>/` or `BepInEx/plugins/<name>/` inside).
- **Linux: Play with plugins.** The launcher's Play button starts YARG without BepInEx on Linux; this starts it through `run_bepinex.sh`, putting things back first and saving plugins and settings after you quit.
- **Works with the plugins' installers:** YARG Song Browser and the on-screen keyboard ship a shared installer (`install.sh`, `install.ps1`) that uses the same data folder (`~/.local/share/YargPlugins`, `%LOCALAPPDATA%\YargPlugins`). Plugins installed either way show up in both. When the manager's background watcher is on, it replaces the installers' own automatic reinstall.

## Install

Download `YargPluginManager-<version>-linux-x64.zip` or `-win-x64.zip`, unzip it anywhere (it's one file, no .NET needed), and run `YargPluginManager` (Linux) or `YargPluginManager.exe` (Windows). On Linux it adds itself to the apps menu; on Bazzite or SteamOS Game Mode, add that entry to Steam as a non-Steam game.

**While the plugin repositories are private**, update checks need a GitHub token: create one on GitHub (Settings → Developer settings → fine-grained token with read access to the plugin repositories' contents) and paste it into the manager's settings. It's stored in `plugin-manager.json` in the data folder. Once the repositories are public, no token is needed.

From a terminal:

```bash
YargPluginManager status        # installs, BepInEx, plugins
```

```bash
YargPluginManager restore       # put things back into every kept-installed YARG now
```

Also `check`, `update`, `add <zip>`, `play <YARG folder>`, `autostart on|off`, and `watch` (the background job).

## Build

Needs the .NET SDK 8.

```bash
export AVALONIA_TELEMETRY_OPTOUT=1   # Avalonia's build otherwise sends usage data to its server
```

```bash
dotnet build src/App
```

```bash
dotnet test tests
```

```bash
./publish.sh                         # dist/: self-contained single-file builds for linux-x64 and win-x64
```

```bash
dotnet run --project tools/Screenshots -- shots   # renders the window, with a fake setup, to PNGs
```

## Layout

- `src/Core/`: everything without UI. `YargInstalls` (finding launcher installs), `BepInExSetup` (pinned download and install), `PluginStore` (the kept plugins), `Keeper` (install, put back, save copies), `WatchList`, `Updates` (GitHub releases, the built-in `catalog.json`), `Watcher` (the background job), `Autostart` (systemd user service, Windows Run key, the Linux apps menu entry).
- `src/App/`: the Avalonia window (`MainWindow`) and the commands (`Program`).
- `tests/`: the core, against fake installs and a fake GitHub.
- `tools/Screenshots/`: renders the window without a screen.

## Credits

- [YargNetplay](https://github.com/Johnnycyan/YargNetplay) by Johnnycyan (MIT): its installers are where the approach to keeping plugins installed comes from. Details in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- [BepInEx](https://github.com/BepInEx/BepInEx), [Avalonia](https://github.com/AvaloniaUI/Avalonia), [.NET](https://github.com/dotnet/runtime).
- [YARG](https://github.com/YARC-Official/YARG) by YARC: the game. The manager doesn't change it, only the BepInEx and plugin files next to it.

Written with Claude (Anthropic's AI) for Crono141's own use; MIT licensed, see [LICENSE](LICENSE).
