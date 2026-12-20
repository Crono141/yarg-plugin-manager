YARG Plugin Manager

Installs BepInEx and YARG plugins (YARG Song Browser, YARG On-Screen Keyboard), puts them back
after the YARC Launcher updates YARG, and keeps them up to date.

START
  Windows: double-click YargPluginManager.exe.
  Linux:   run ./YargPluginManager (it adds "YARG Plugin Manager" to your apps menu).
           Bazzite / SteamOS Game Mode: add that menu entry to Steam as a non-Steam game.

USE
  YARG installs: every YARG version the YARC Launcher installed. Tick "Keep plugins installed
  here" for the ones you play; the manager installs BepInEx and your plugins there.
  Linux: start YARG with "Play with plugins" (or the "YARG (with plugins)" shortcut the plugins'
  installers add): the launcher's Play button starts YARG without BepInEx on Linux.
  Plugins: the plugins you have, their versions, updates, and "Add a plugin from a release zip".
  Settings: "Run in the background from login" puts BepInEx and the plugins back by itself after
  every YARG update (a systemd user service on Linux, a login entry on Windows; no admin rights).

It shares its data folder with the plugins' own installers (~/.local/share/YargPlugins on Linux,
%LOCALAPPDATA%\YargPlugins on Windows), so plugins installed either way show up in both.

Updates come from each plugin's GitHub releases. While a plugin's repository is private, the
manager needs a GitHub token (Settings) to see them.

From a terminal: YargPluginManager status | restore | check | update | add <zip> | play <YARG folder>
| autostart on|off | watch

Written with Claude (AI) for Crono141's own use; MIT licensed. See LICENSE.txt and THIRD_PARTY_NOTICES.txt.
