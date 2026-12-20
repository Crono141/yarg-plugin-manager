namespace YargPluginManager;

/// <summary>
/// Where things are. The data folder is shared with the plugins' own installers (installer/install.sh and install.ps1
/// in Crono141/yarg-rhythmverse-browser and Crono141/yarg-onscreen-keyboard): what they install, the manager sees, and
/// the other way round.
/// </summary>
public sealed class DataPaths
{
    /// <summary>~/.local/share/YargPlugins on Linux, %LOCALAPPDATA%\YargPlugins on Windows.</summary>
    public string DataDir { get; }

    public DataPaths(string dataDir) { DataDir = dataDir; }

    public static DataPaths Default() => new DataPaths(Path.Combine(LocalData(), "YargPlugins"));

    /// <summary>$XDG_DATA_HOME or ~/.local/share on Linux, %LOCALAPPDATA% on Windows.</summary>
    public static string LocalData()
    {
        if (OperatingSystem.IsWindows()) return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? "";
        return xdg.Length > 0 ? xdg : Path.Combine(Home(), ".local", "share");
    }

    public static string Config()
    {
        if (OperatingSystem.IsWindows()) return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? "";
        return xdg.Length > 0 ? xdg : Path.Combine(Home(), ".config");
    }

    public static string Home() => Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } home
        ? home
        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>plugins/&lt;folder&gt;/: each kept plugin's files, as the installers keep them.</summary>
    public string Plugins => Path.Combine(DataDir, "plugins");
    /// <summary>snapshots/&lt;install id&gt;/plugins and /config: each install's BepInEx folders, saved.</summary>
    public string Snapshots => Path.Combine(DataDir, "snapshots");
    /// <summary>cache/: the pinned BepInEx zips, and downloaded plugin releases.</summary>
    public string Cache => Path.Combine(DataDir, "cache");
    /// <summary>The installs kept installed, one YARG folder per line (the installers' list).</summary>
    public string WatchList => Path.Combine(DataDir, "auto-reinstall.txt");
    public string Log => Path.Combine(DataDir, "plugin-manager.log");
    /// <summary>The manager's own settings (update checks, a GitHub token).</summary>
    public string Settings => Path.Combine(DataDir, "plugin-manager.json");
}
