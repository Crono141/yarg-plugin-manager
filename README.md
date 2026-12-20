# YARG Plugin Manager

A small app that installs [BepInEx](https://github.com/BepInEx/BepInEx) and plugins into [YARG](https://github.com/YARC-Official/YARG), **puts them back after the YARC Launcher updates YARG**, and keeps them up to date. For Linux (CachyOS, Bazzite, SteamOS) and Windows.

**Status: 0.2.0 (2026-12-20): a mod manager.** Tried by Crono141 on Linux with nightly b4513: the mod list, Apply, Play, and updating the Song Browser and the keyboard from their GitHub releases. Windows not tried yet.

## Why

The YARC Launcher replaces the whole YARG folder on every update, which removes BepInEx, every mod and their settings. Nightly updates come often. This keeps a mod list per YARG version, puts it back after updates, and updates the mods themselves.

## What it does

- **Pick a YARG version** at the top (every version the YARC Launcher installed, including a moved install folder and the Flatpak launcher, or a folder you add).
- **Tick its mods.** The list has every mod the manager knows: the ones found in any YARG's `BepInEx/plugins` (whoever installed them: by hand, YargNetplay's installer, the Song Browser's and keyboard's installers), and the ones you add. Each YARG version has its own ticks; a new nightly from the launcher starts with the last nightly's.
- **Apply** makes that YARG match: BepInEx 5.4.23.6 first if it's missing (pinned, checksum-verified), the ticked mods in, the unticked ones out. Plugins it doesn't manage are left alone.
- **Play** applies first, then starts that YARG with BepInEx: on Linux through `run_bepinex.sh` (the launcher's Play button starts YARG without BepInEx there), on Windows `YARG.exe`. Your mods and their settings are saved when it closes.
- **Each mod has an info card** with where its updates come from, like GearLever: a GitHub repository and which release file, or a direct download link, or nothing. **Check for update** and **Update** use it; **Edit source** changes it. YARG Song Browser, the on-screen keyboard, YARG Netplay and its MIDI fix come with their sources filled in. A direct link has no version number, so an update is spotted when the server's file changes (its ETag or Last-Modified).
- **Add a mod** from a release zip, or from GitHub or a link (downloaded, added to the list, ticked for the current YARG; Apply puts it in).
- **Put back after updates:** tick "Put BepInEx and these mods back after YARG updates" for a YARG version, and turn on **Run in the background** (Settings). After every launcher update it puts back BepInEx, the saved copy of that YARG's `BepInEx/plugins` and `BepInEx/config` (every plugin and its settings), and the ticked mods. It runs as a systemd user service on Linux and from the login (the current user's Run key) on Windows; no admin rights. It also checks for mod updates once a day, and installs them if you allow it.
- **Works with the plugins' installers:** YARG Song Browser and the on-screen keyboard ship a shared installer that uses the same data folder (`~/.local/share/YargPlugins`, `%LOCALAPPDATA%\YargPlugins`). When the manager's background watcher is on, the installers leave theirs off.

## Screenshots

The mod list for one YARG version, with the selected mod's info card:

![The Mods tab: YARG version Nightly b4513, Apply and Play, the mod list with YargNetplay unticked and the keyboard and Song Browser ticked, and the keyboard's card with its GitHub source](docs/images/mods.png)

| Settings | Log |
|---|---|
| ![The Settings tab: run in the background, check for updates, install updates automatically, GitHub token](docs/images/settings.png) | ![The Log tab after taking over an older setup, applying, playing and updating two mods](docs/images/log.png) |

## Install

Download `YargPluginManager-<version>-linux-x64.zip` or `-win-x64.zip`, unzip it anywhere (it's one file, no .NET needed), and run `YargPluginManager` (Linux) or `YargPluginManager.exe` (Windows). On Linux it adds itself to the apps menu; on Bazzite or SteamOS Game Mode, add that entry to Steam as a non-Steam game.

Update checks use GitHub's public API and need no account or token. A token is only needed for a mod whose repository is private: create one on GitHub (Settings → Developer settings → fine-grained token with read access to that repository's contents) and paste it into the manager's settings. It's stored in `plugin-manager.json` in the data folder.

From a terminal:

```bash
YargPluginManager status        # installs, BepInEx, plugins
```

```bash
YargPluginManager restore       # put things back into every kept-installed YARG now
```

Also `check`, `update`, `add <zip>`, `play <YARG folder>`, `autostart on|off`, and `watch` (the background job). The mod list and Apply are in the window.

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

- `src/Core/`: everything without UI. `YargInstalls` (finding launcher installs), `BepInExSetup` (pinned download and install), `PluginStore` (the mod library), `Selections` (each YARG version's ticks), `Keeper` (Apply, put back, save copies), `WatchList`, `Updates` (each mod's `ModSource`, GitHub releases and direct links, the built-in `catalog.json`), `Manager` (adding, updating, removing mods, Play), `Watcher` (the background job), `Autostart` (systemd user service, Windows Run key, the Linux apps menu entry).
- `src/App/`: the Avalonia window (`MainWindow`) and the commands (`Program`).
- `tests/`: the core, against fake installs and a fake GitHub.
- `tools/Screenshots/`: renders the window without a screen.

## Credits

- [YargNetplay](https://github.com/Johnnycyan/YargNetplay) by Johnnycyan (MIT): its installers are where the approach to keeping plugins installed comes from. Details in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- [BepInEx](https://github.com/BepInEx/BepInEx), [Avalonia](https://github.com/AvaloniaUI/Avalonia), [.NET](https://github.com/dotnet/runtime).
- [YARG](https://github.com/YARC-Official/YARG) by YARC: the game. The manager doesn't change it, only the BepInEx and plugin files next to it.

Written with Claude (Anthropic's AI) for Crono141's own use; MIT licensed, see [LICENSE](LICENSE).
