using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;

namespace YargPluginManager.App;

/// <summary>
/// With no arguments: the window. Otherwise a command, for the background service and for a terminal:
///   watch              keep plugins installed (what the background service runs)
///   status             YARG installs, BepInEx and plugins
///   restore            put BepInEx and the plugins back into every kept-installed YARG now
///   check              look for plugin updates
///   update             install every plugin update
///   add &lt;zip&gt;          keep and install the plugins in a release zip
///   play &lt;folder&gt;      Linux: start that YARG with BepInEx (putting things back first), save plugins after
///   autostart on|off   run "watch" from every login
/// </summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 0) return RunWindow(args);
        if (OperatingSystem.IsWindows()) AttachConsole(-1); // print to the terminal it was started from, if any
        try
        {
            return RunCommand(args).GetAwaiter().GetResult();
        }
        catch (ManagerException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static int RunWindow(string[] args) =>
        AppBuilder.Configure<ManagerApp>().UsePlatformDetect().WithInterFont().LogToTrace().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<ManagerApp>().UsePlatformDetect().WithInterFont();

    private static async Task<int> RunCommand(string[] args)
    {
        using var manager = new Manager();
        manager.Logged += line => Console.WriteLine(line);
        if (args[0] is "watch" or "status" or "restore" or "check" or "update") manager.Prepare();
        switch (args[0])
        {
            case "watch":
            {
                using var stop = new CancellationTokenSource();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
                AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Cancel();
                // One watcher at a time, however it was started.
                using var single = new Mutex(false, "Local\\YargPluginManagerWatch", out _);
                try { if (!single.WaitOne(0)) { Console.WriteLine("Already watching."); return 0; } }
                catch (AbandonedMutexException) { }
                await new Watcher(manager).RunAsync(stop.Token);
                return 0;
            }
            case "status":
                PrintStatus(manager);
                return 0;
            case "restore":
                await manager.Keeper.CheckAsync(manager.Watched.Installs());
                return 0;
            case "check":
                foreach (var s in await manager.Updater.CheckAsync(all: true))
                    Console.WriteLine($"{s.Plugin.Name}: kept {Describe(s.Kept)}, newest {(s.Latest != null ? s.Latest.Tag : "-")}" +
                                      (s.UpdateAvailable ? "  UPDATE AVAILABLE" : "") + (s.Error != null ? $"  ({s.Error})" : ""));
                return 0;
            case "update":
                var done = await manager.UpdateAllAsync();
                Console.WriteLine(done.Count == 0 ? "Everything is up to date." : "Updated: " + string.Join(", ", done));
                return 0;
            case "add" when args.Length >= 2:
                foreach (var plugin in manager.Store.KeepFromZip(args[1]))
                {
                    Console.WriteLine($"Kept {plugin.Name}.");
                    foreach (var install in manager.Watched.Installs().Where(i => i.Kind != GameKind.None))
                        await manager.Keeper.InstallAsync(install, new[] { plugin });
                }
                return 0;
            case "play" when args.Length >= 2:
                return await Play(manager, new YargInstall(Path.GetFullPath(args[1])), args.Skip(2).ToArray());
            case "autostart" when args.Length >= 2 && args[1] is "on" or "off":
                Console.WriteLine(Autostart.Set(args[1] == "on"));
                return 0;
            default:
                Console.Error.WriteLine("Commands: watch, status, restore, check, update, add <zip>, play <YARG folder>, autostart on|off. No command opens the window.");
                return 2;
        }
    }

    private static string Describe(KeptPlugin? kept) => kept == null ? "no" : kept.Version is { } v ? Versions.Short(v) : "yes";

    private static void PrintStatus(Manager manager)
    {
        Console.WriteLine($"Data folder: {manager.Paths.DataDir}");
        Console.WriteLine($"Background watcher: {(Autostart.IsEnabled() ? "on" : "off")}");
        Console.WriteLine("Plugins kept:");
        foreach (var p in manager.Store.All()) Console.WriteLine($"  {p.Name} {Describe(p)}  ({p.Folder})");
        Console.WriteLine("YARG installs:");
        foreach (var install in manager.AllInstalls())
        {
            bool bepinex = BepInExSetup.IsInstalled(install);
            int have = manager.Store.All().Count(p => Keeper.IsInstalled(install, p));
            Console.WriteLine($"  {install.Label}: {(bepinex ? "BepInEx" : "no BepInEx")}, {have} of {manager.Store.All().Count} plugins" +
                              $"{(manager.Watched.Contains(install) ? ", kept installed" : "")}  {install.Folder}");
        }
    }

    /// <summary>
    /// Linux: the launcher's Play button starts YARG without BepInEx, so this starts it through run_bepinex.sh, after
    /// putting back what an update removed, and saves the plugins and settings when YARG closes.
    /// </summary>
    public static async Task<int> Play(Manager manager, YargInstall install, string[] gameArgs)
    {
        if (install.Kind != GameKind.Native) throw new ManagerException($"{install.Folder} doesn't contain YARG's Linux build.");
        try
        {
            if (!manager.Keeper.AllInstalled(install)) await manager.Keeper.InstallAsync(install);
        }
        catch (Exception e) when (e is ManagerException or IOException or HttpRequestException)
        {
            manager.Log($"Couldn't put the plugins back before starting YARG: {e.Message}");
        }
        bool bepinex = BepInExSetup.IsInstalled(install);
        var info = new ProcessStartInfo(Path.Combine(install.Folder, bepinex ? "run_bepinex.sh" : install.NativeExe))
        {
            WorkingDirectory = install.Folder,
            UseShellExecute = false,
        };
        foreach (string a in gameArgs) info.ArgumentList.Add(a);
        using (var game = Process.Start(info)) game?.WaitForExit();
        manager.Keeper.Snapshot(install);
        return 0;
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
