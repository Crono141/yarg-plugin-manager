# YARG Plugin Manager

A .NET 8 app (Avalonia window, plus commands) that installs BepInEx and YARG plugins, puts them back after the YARC Launcher updates YARG, and updates them from GitHub releases. Sister projects: YARG Song Browser (Crono141/yarg-rhythmverse-browser) and YARG On-Screen Keyboard (Crono141/yarg-onscreen-keyboard). Their shared installers (`installer/install.sh`, `install.ps1` in both) use the same data folder and layout as this app; keep them compatible.

## Build and check

```bash
export AVALONIA_TELEMETRY_OPTOUT=1   # always: Avalonia's build otherwise reports to av-build-tel-api-v1.avaloniaui.net
dotnet build src/App
dotnet test tests                     # the core, against fake installs and a fake GitHub
dotnet run --project tools/Screenshots -- <folder>   # the window, rendered headless with a fake setup, as PNGs: look at them after UI changes
./publish.sh                          # dist/: self-contained single files for linux-x64 and win-x64
```

## Ground rules

- **Never modify YARG's own files.** Only BepInEx's files next to it (BepInEx/, run_bepinex.sh, libdoorstop.so, winhttp.dll, doorstop_config.ini, .doorstop_version, changelog.txt) and plugin folders under BepInEx/plugins.
- **The data layout is shared with the plugins' installers**, so neither may change it alone: `plugins/<folder>/` (the mod library: DLLs, name.txt, usage.txt, and the manager's `source.json`), `snapshots/<install id>/{plugins,config}`, `cache/`, `auto-reinstall.txt` (one YARG folder per line), `installed-files.txt` in each installed plugin folder. The installers' `INSTALLER_VERSION` marks their format. The manager's own: `selections.json` (YARG folder → ticked mod folders), `plugin-manager.json`, `plugin-manager.log`.
- **Apply only removes library mods.** A plugin folder the manager doesn't have in its library is never touched (and on startup, every plugin found installed is added to the library).
- BepInEx is pinned to 5.4.23.6 and checked against its SHA-256 (`BepInExSetup`), the same pins as the installers.
- Network: GitHub (BepInEx releases, mod releases through api.github.com) and the direct links the player gives mods, only when the player acts or once a day for update checks. A plain User-Agent ("YargPluginManager/<version>"), nothing about the player.
- `src/Core` has no UI and is what the tests cover; the window only calls it.
- Crono141 runs Linux (CachyOS, Bazzite) and isn't a programmer: test on Linux first, keep Windows working (PowerShell isn't needed here, but the Windows paths are: %LOCALAPPDATA%, %APPDATA%, the Run key, schtasks for the installers' task).
- Commit at the end of each item; this repo is new, so commits go straight to main (no pull requests) unless Crono141 says otherwise.
- Don't put model identifiers in commits. Copied code gets a header comment and THIRD_PARTY_NOTICES.md.
