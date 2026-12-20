YARG Plugin Manager

Installs BepInEx and YARG plugins (YARG Song Browser, YARG On-Screen Keyboard), puts them back
after the YARC Launcher updates YARG, and keeps them up to date.

START
  Windows: double-click YargPluginManager.exe.
  Linux:   run ./YargPluginManager (it adds "YARG Plugin Manager" to your apps menu).
           Bazzite / SteamOS Game Mode: add that menu entry to Steam as a non-Steam game.

USE
  Pick a YARG version at the top, tick its mods, press Apply (BepInEx is installed first if it's
  missing; ticked mods go in, unticked ones come out). Play applies and starts that YARG with BepInEx.
  Each mod's card shows where its updates come from (a GitHub repository, or a direct link), with
  Check for update, Update and Edit source. Add mods from a release zip, or from GitHub or a link.
  Tick "Put BepInEx and these mods back after YARG updates", and in Settings turn on "Run in the
  background": after every YARG update the mods come back by themselves (a systemd user service on
  Linux, a login entry on Windows; no admin rights).
  Linux: the launcher's Play button starts YARG without BepInEx; use Play here.

It shares its data folder with the plugins' own installers (~/.local/share/YargPlugins on Linux,
%LOCALAPPDATA%\YargPlugins on Windows), so plugins installed either way show up in both.

Updates come from each plugin's GitHub releases; no GitHub account is needed. Only a plugin
kept in a private repository needs a GitHub token (Settings).

From a terminal: YargPluginManager status | restore | check | update | add <zip> | play <YARG folder>
| autostart on|off | watch

Written with Claude (AI) for Crono141's own use; MIT licensed. See LICENSE.txt and THIRD_PARTY_NOTICES.txt.
