using System.Text.Json;

namespace YargPluginManager;

public enum GameKind { None, Native, Windows }

/// <summary>One YARG version: its folder (the one with the game), and what the YARC Launcher says about it.</summary>
public sealed record YargInstall(string Folder)
{
    /// <summary>The launcher's install id: the name of the folder holding "installation" (stable across updates).</summary>
    public string Id => Path.GetFileName(Path.GetDirectoryName(Folder.TrimEnd('/', '\\')) ?? "") ?? "";

    /// <summary>The version in the launcher's tag.txt: b4509 (nightly), v0.15.0 (stable), or empty.</summary>
    public string Tag
    {
        get
        {
            string file = Path.Combine(Path.GetDirectoryName(Folder) ?? "", "tag.txt");
            try { return File.Exists(file) ? File.ReadAllText(file).Trim() : ""; }
            catch (IOException) { return ""; }
        }
    }

    public bool FromLauncher => Tag.Length > 0;

    public string Label
    {
        get
        {
            string tag = Tag;
            if (tag.StartsWith('b') && tag.Length > 1 && char.IsDigit(tag[1])) return "Nightly " + tag;
            if (tag.StartsWith('v') && tag.Length > 1 && char.IsDigit(tag[1])) return "Stable " + tag;
            return tag.Length > 0 ? "YARG " + tag : "YARG " + Id;
        }
    }

    public GameKind Kind => YargInstalls.KindOf(Folder);

    /// <summary>The native Linux player's file name, YARG.x86_64 (or YARG).</summary>
    public string NativeExe => File.Exists(Path.Combine(Folder, "YARG.x86_64")) ? "YARG.x86_64" : "YARG";
}

/// <summary>
/// Finds the YARG versions the YARC Launcher installed. It keeps each in "&lt;download location&gt;/YARG
/// Installs/&lt;id&gt;/installation" with the version in "&lt;id&gt;/tag.txt". The download location defaults to
/// YARC in the local data folder and is saved as "downloadLocation" in the launcher's settings.json under
/// in.yarg.launcher in the config folder (the Flatpak keeps both under ~/.var/app/in.yarg.launcher). Older launchers
/// kept "download_location" in YARC/Launcher/settings.json. (Read from the launcher's source, 2026-12-20.)
/// </summary>
public static class YargInstalls
{
    public const string LauncherId = "in.yarg.launcher";

    public static GameKind KindOf(string folder)
    {
        if (File.Exists(Path.Combine(folder, "YARG.x86_64")) || File.Exists(Path.Combine(folder, "YARG"))) return GameKind.Native;
        if (File.Exists(Path.Combine(folder, "YARG.exe"))) return GameKind.Windows;
        return GameKind.None;
    }

    /// <summary>Folders that may hold "YARG Installs": the launcher's saved download location first, then the defaults.</summary>
    public static IEnumerable<string> LauncherRoots()
    {
        string data = DataPaths.LocalData(), config = DataPaths.Config();
        var settings = new List<string> { Path.Combine(config, LauncherId, "settings.json") };
        var roots = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            settings.Add(Path.Combine(data, LauncherId, "settings.json"));
        }
        else
        {
            string flatpak = Path.Combine(DataPaths.Home(), ".var", "app", LauncherId);
            settings.Add(Path.Combine(flatpak, "config", LauncherId, "settings.json"));
            settings.Add(Path.Combine(config, "YARC", "Launcher", "settings.json"));
            roots.Add(Path.Combine(flatpak, "data", "YARC"));
        }
        settings.Add(Path.Combine(data, "YARC", "Launcher", "settings.json"));

        var found = new List<string>();
        foreach (string file in settings)
        {
            string? location = DownloadLocation(file);
            if (!string.IsNullOrEmpty(location)) found.Add(location);
        }
        found.Add(Path.Combine(data, "YARC"));
        found.AddRange(roots);
        return found.Distinct(StringComparer.Ordinal);
    }

    /// <summary>The "downloadLocation" (or older "download_location") in a launcher settings file; null if none.</summary>
    public static string? DownloadLocation(string settingsFile)
    {
        try
        {
            if (!File.Exists(settingsFile)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsFile));
            foreach (string key in new[] { "downloadLocation", "download_location" })
                if (doc.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } s)
                    return s;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Every YARG version under a download location, a "YARG Installs" folder, an install's id folder, or a YARG folder.</summary>
    public static IEnumerable<YargInstall> Under(string path)
    {
        path = path.TrimEnd('/', '\\');
        if (!Directory.Exists(path)) yield break;
        if (KindOf(path) != GameKind.None) { yield return new YargInstall(path); yield break; }
        var candidates = new List<string> { Path.Combine(path, "installation") };
        foreach (string parent in new[] { path, Path.Combine(path, "YARG Installs") })
        {
            if (!Directory.Exists(parent)) continue;
            try { candidates.AddRange(Directory.GetDirectories(parent).OrderBy(d => d, StringComparer.Ordinal).Select(d => Path.Combine(d, "installation"))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        foreach (string dir in candidates.Distinct())
            if (Directory.Exists(dir) && KindOf(dir) != GameKind.None) yield return new YargInstall(dir);
    }

    /// <summary>The launcher's installs, from its settings and default folders.</summary>
    public static List<YargInstall> Find() =>
        LauncherRoots().SelectMany(Under).DistinctBy(i => Path.GetFullPath(i.Folder)).ToList();
}
