using System.IO.Compression;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using YargPluginManager;
using YargPluginManager.App;

// A fake home with two launcher installs (one set up, one fresh from an update) and two kept plugins, then the
// window rendered at its default size and scrolled.
string outDir = Path.GetFullPath(args.Length > 0 ? args[0] : "screenshots");
string home = Path.Combine(Path.GetTempPath(), "ypm-shot-" + Guid.NewGuid().ToString("N"));
Environment.SetEnvironmentVariable("HOME", home);
Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(home, ".local", "share"));
Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(home, ".config"));
string yarc = Path.Combine(home, ".local", "share", "YARC", "YARG Installs");
string Install(string id, string tag)
{
    string folder = Path.Combine(yarc, id, "installation");
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(yarc, id, "tag.txt"), tag);
    File.WriteAllText(Path.Combine(folder, "YARG.x86_64"), "");
    return folder;
}
string nightly = Install("a1", "b4510"), stable = Install("b2", "v0.15.0");
var paths = DataPaths.Default();
string Plugin(string folder, string name, string usage)
{
    string dir = Path.Combine(paths.Plugins, folder);
    Directory.CreateDirectory(dir);
    File.Copy(typeof(Manager).Assembly.Location, Path.Combine(dir, folder + ".dll"));
    File.WriteAllText(Path.Combine(dir, "name.txt"), name);
    File.WriteAllText(Path.Combine(dir, "usage.txt"), usage);
    return dir;
}
Plugin("YargSongBrowser", "YARG Song Browser", "choose Song Browser in the main menu.");
Plugin("YargOnscreenKeyboard", "YARG On-Screen Keyboard", "click a text field, or hold Select on a screen with one.");
foreach (string p in new[] { "YargSongBrowser", "YargOnscreenKeyboard" })
{
    string dest = Path.Combine(nightly, "BepInEx", "plugins", p);
    Directory.CreateDirectory(dest);
    File.Copy(Path.Combine(paths.Plugins, p, p + ".dll"), Path.Combine(dest, p + ".dll"));
}
string netplay = Path.Combine(nightly, "BepInEx", "plugins", "YargNetplay");
Directory.CreateDirectory(netplay);
File.Copy(typeof(Manager).Assembly.Location, Path.Combine(netplay, "YargNetplay.dll"));
Directory.CreateDirectory(Path.Combine(nightly, "BepInEx", "core"));
File.WriteAllText(Path.Combine(nightly, "BepInEx", "core", "BepInEx.Preloader.dll"), "");
File.WriteAllText(Path.Combine(nightly, "run_bepinex.sh"), "");
File.WriteAllLines(paths.WatchList, new[] { nightly });
new ManagerSettings { CheckForUpdates = false }.Save(paths);
File.WriteAllLines(paths.Log, new[] { "2026-12-20 16:02:11 Watching YARG installs.", "2026-12-20 16:02:12 Nightly b4510 is missing BepInEx or a plugin: putting them back.",
    "2026-12-20 16:02:13 Installed BepInEx 5.4.23.6 into Nightly b4510.", "2026-12-20 16:02:13 Restored the plugins and settings saved from Nightly b4510." });

AppBuilder.Configure<ManagerApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
Directory.CreateDirectory(outDir);
var window = new MainWindow(new Manager()) { Height = 820 };
window.Show();
Dispatcher.UIThread.RunJobs();
window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "window-top.png"));
var tabs = (Avalonia.Controls.TabControl) window.Content!;
tabs.SelectedIndex = 1;
Dispatcher.UIThread.RunJobs();
window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "window-settings.png"));
Console.WriteLine("Wrote " + outDir);
Directory.Delete(home, true);
