using System.Diagnostics;

namespace YargPluginManager;

/// <summary>
/// Runs "watch" in the background from login on: a systemd user service on Linux, an entry under the current user's
/// Run key on Windows (no admin rights either way). Turning it on also turns off the installers' own auto-reinstall
/// (systemd units yarg-plugins-reinstall, scheduled task "YARG plugins auto-reinstall"), since the manager does that job
/// now; the installers leave theirs off while the manager's is on.
/// </summary>
public static class Autostart
{
    public const string LinuxUnit = "yarg-plugin-manager";
    public const string InstallerUnit = "yarg-plugins-reinstall";
    public const string WindowsRunValue = "YARG Plugin Manager";
    public const string InstallerTask = "YARG plugins auto-reinstall";
    public const string OldInstallerUnit = "yarg-song-browser-reinstall";
    public const string OldInstallerTask = "YARG Song Browser auto-reinstall";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string UnitDir => Path.Combine(DataPaths.Config(), "systemd", "user");
    public static string UnitFile => Path.Combine(UnitDir, LinuxUnit + ".service");

    /// <summary>The command that starts the manager: the running executable (a published single file), or dotnet + dll.</summary>
    public static string ExecutablePath => Environment.ProcessPath ?? throw new InvalidOperationException("The manager's own path is unknown.");

    public static bool IsEnabled()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(WindowsRunValue) != null;
        }
        return File.Exists(UnitFile);
    }

    public static string LinuxUnitText(string exe) => $"""
        [Unit]
        Description=YARG Plugin Manager: puts BepInEx and YARG plugins back after a YARG update

        [Service]
        ExecStart="{exe.Replace("%", "%%")}" watch
        Restart=on-failure
        RestartSec=30

        [Install]
        WantedBy=default.target

        """;

    /// <summary>Turns the background watcher on or off. Returns a message for the player.</summary>
    public static string Set(bool on, string? exe = null)
    {
        exe ??= ExecutablePath;
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (on)
            {
                key.SetValue(WindowsRunValue, $"\"{exe}\" watch");
                foreach (string task in new[] { InstallerTask, OldInstallerTask })
                {
                    Run("schtasks", "/End", "/TN", task);
                    Run("schtasks", "/Delete", "/TN", task, "/F");
                }
                StartDetached(exe, "watch");
                return "The manager now keeps your plugins installed, from every login.";
            }
            key.DeleteValue(WindowsRunValue, throwOnMissingValue: false);
            StopOtherWatchers();
            return "The manager no longer runs in the background.";
        }

        if (on)
        {
            Directory.CreateDirectory(UnitDir);
            File.WriteAllText(UnitFile, LinuxUnitText(exe));
            // The installers' own auto-reinstall, current and first-generation (Song Browser 1.0 to 1.2).
            foreach (string unit in new[] { InstallerUnit, OldInstallerUnit })
            {
                Run("systemctl", "--user", "disable", "--now", unit + ".path", unit + ".timer");
                foreach (string ext in new[] { ".service", ".path", ".timer" })
                {
                    string old = Path.Combine(UnitDir, unit + ext);
                    if (File.Exists(old)) File.Delete(old);
                }
            }
            Run("systemctl", "--user", "daemon-reload");
            bool ok = Run("systemctl", "--user", "enable", "--now", LinuxUnit + ".service") == 0;
            return ok
                ? "The manager now keeps your plugins installed, from every login."
                : "Saved the background service, but systemd didn't start it. It needs a systemd user session.";
        }
        Run("systemctl", "--user", "disable", "--now", LinuxUnit + ".service");
        if (File.Exists(UnitFile)) File.Delete(UnitFile);
        Run("systemctl", "--user", "daemon-reload");
        return "The manager no longer runs in the background.";
    }

    private static void StartDetached(string exe, string args)
    {
        try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true }); }
        catch (Exception) { /* it starts at the next login anyway */ }
    }

    /// <summary>Other running "watch" copies of the manager (Windows: started from the Run key).</summary>
    private static void StopOtherWatchers()
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExecutablePath)))
        {
            if (process.Id == Environment.ProcessId) continue;
            try { process.Kill(); } catch (Exception) { }
        }
    }

    /// <summary>Runs a command, quietly; its exit code, or -1 if it couldn't run.</summary>
    public static int Run(string file, params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (string a in args) info.ArgumentList.Add(a);
            using var process = Process.Start(info);
            if (process == null) return -1;
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit(30_000);
            return process.HasExited ? process.ExitCode : -1;
        }
        catch (Exception) { return -1; }
    }
}

/// <summary>Linux: a "YARG Plugin Manager" entry in the apps menu, for the published executable (added on first open).</summary>
public static class AppMenuEntry
{
    public static string File => Path.Combine(DataPaths.LocalData(), "applications", "yarg-plugin-manager.desktop");

    public static string Text(string exe) => $"""
        [Desktop Entry]
        Type=Application
        Name=YARG Plugin Manager
        Comment=Install BepInEx and YARG plugins, keep them installed after YARG updates, and update them
        Exec="{exe}"
        Icon=applications-games
        Terminal=false
        Categories=Game;Utility;

        """;

    /// <summary>Writes or refreshes the entry when the manager runs as its own executable (not through dotnet).</summary>
    public static void Ensure()
    {
        if (!OperatingSystem.IsLinux()) return;
        string? exe = Environment.ProcessPath;
        if (exe == null || Path.GetFileNameWithoutExtension(exe) is "dotnet") return;
        try
        {
            string text = Text(exe);
            if (System.IO.File.Exists(File) && System.IO.File.ReadAllText(File) == text) return;
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, text);
        }
        catch (IOException) { }
    }
}
