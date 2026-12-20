namespace YargPluginManager;

/// <summary>
/// Installs and keeps installed: applies a YARG version's chosen mods (BepInEx first if it's missing, then the ticked
/// mods in and the unticked library mods out), puts BepInEx, the saved plugins and settings and the chosen mods back
/// after a YARG update, and saves its plugins and settings while everything is in place. The same put-back steps as
/// the installers' auto-reinstall, so either can do the job.
/// </summary>
public sealed class Keeper
{
    /// <summary>Each plugin folder lists the files it installed here, so a newer version can remove the ones it dropped.</summary>
    public const string Manifest = "installed-files.txt";

    private readonly DataPaths _paths;
    private readonly PluginStore _store;
    private readonly BepInExSetup _bepinex;
    private readonly Action<string> _log;
    private readonly Selections _selections;

    public Keeper(DataPaths paths, PluginStore store, BepInExSetup bepinex, Selections selections, Action<string>? log = null)
    {
        _paths = paths;
        _store = store;
        _bepinex = bepinex;
        _selections = selections;
        _log = log ?? (_ => { });
    }

    /// <summary>The library mods chosen for a YARG version.</summary>
    public IReadOnlyList<KeptPlugin> Chosen(YargInstall install)
    {
        var chosen = _selections.For(install, _store).ToHashSet();
        return _store.All().Where(m => chosen.Contains(m.Folder)).ToList();
    }

    public string SnapshotOf(YargInstall install) => Path.Combine(_paths.Snapshots, install.Id);

    /// <summary>BepInEx is there, and every chosen mod's files.</summary>
    public bool AllInstalled(YargInstall install) =>
        BepInExSetup.IsInstalled(install) && Chosen(install).All(p => IsInstalled(install, p));

    /// <summary>
    /// Makes a YARG version match its checkboxes: BepInEx (and the saved copy, if BepInEx had to be put back), the
    /// chosen mods in, the library's other mods out. Mods not in the library are left alone. Saves a copy after.
    /// </summary>
    public async Task ApplyAsync(YargInstall install, IReadOnlyCollection<string> chosen, CancellationToken cancel = default)
    {
        _selections.Set(install, chosen);
        var library = _store.All();
        await InstallAsync(install, library.Where(m => chosen.Contains(m.Folder)).ToList(), cancel);
        foreach (var mod in library.Where(m => !chosen.Contains(m.Folder)))
        {
            string dir = Path.Combine(install.Folder, "BepInEx", "plugins", mod.Folder);
            if (!Directory.Exists(dir)) continue;
            Directory.Delete(dir, true);
            _log($"Removed {mod.Name} from {install.Label}.");
        }
        Snapshot(install);
    }

    public static bool IsInstalled(YargInstall install, KeptPlugin plugin) =>
        plugin.Files.All(f => File.Exists(Path.Combine(install.Folder, "BepInEx", "plugins", plugin.Folder, f)));

    /// <summary>
    /// Installs BepInEx if it's missing (and then puts back the copy of plugins and settings saved before the update),
    /// and copies the mods chosen for this YARG version, or just <paramref name="only"/>.
    /// </summary>
    public async Task InstallAsync(YargInstall install, IEnumerable<KeptPlugin>? only = null, CancellationToken cancel = default)
    {
        if (install.Kind == GameKind.None) throw new ManagerException($"{install.Folder} doesn't contain YARG.");
        if (!BepInExSetup.IsInstalled(install))
        {
            await _bepinex.InstallAsync(install, cancel);
            _log($"Installed BepInEx {BepInExSetup.Version} into {install.Label}.");
            string snap = SnapshotOf(install);
            if (Directory.Exists(snap))
            {
                foreach (string part in new[] { "plugins", "config" })
                {
                    string from = Path.Combine(snap, part);
                    if (Directory.Exists(from)) PluginStore.CopyDirectory(from, Path.Combine(install.Folder, "BepInEx", part));
                }
                _log($"Restored the plugins and settings saved from {install.Label}.");
            }
        }
        else if (install.Kind == GameKind.Native)
        {
            BepInExSetup.SetExecutable(install);
        }

        foreach (var plugin in only ?? Chosen(install))
        {
            CopyPlugin(plugin.Dir, Path.Combine(install.Folder, "BepInEx", "plugins", plugin.Folder));
            _log($"Installed {plugin.Name}{(plugin.Version is { } v ? " " + Versions.Short(v) : "")} into {install.Label}.");
        }
    }

    /// <summary>Copies a plugin's DLLs, removing the files an older version listed that this one no longer ships.</summary>
    public static void CopyPlugin(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        var files = Directory.GetFiles(source, "*.dll").Select(Path.GetFileName).OfType<string>().ToList();
        string manifest = Path.Combine(dest, Manifest);
        if (File.Exists(manifest))
        {
            foreach (string name in File.ReadAllLines(manifest))
            {
                if (name.Length == 0 || name.Contains('/') || name.Contains('\\') || files.Contains(name)) continue;
                string stale = Path.Combine(dest, name);
                if (File.Exists(stale)) File.Delete(stale);
            }
        }
        foreach (string name in files) File.Copy(Path.Combine(source, name), Path.Combine(dest, name), true);
        File.WriteAllLines(manifest, files);
    }

    /// <summary>Removes a plugin from an install and from its saved copy.</summary>
    public void Remove(YargInstall install, string folder)
    {
        foreach (string dir in new[] { Path.Combine(install.Folder, "BepInEx", "plugins", folder), Path.Combine(SnapshotOf(install), "plugins", folder) })
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    /// <summary>Saves the install's BepInEx/plugins and BepInEx/config, so a reinstall brings back every plugin and its settings.</summary>
    public void Snapshot(YargInstall install)
    {
        if (!BepInExSetup.IsInstalled(install)) return;
        string snap = SnapshotOf(install), fresh = snap + ".new";
        if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
        Directory.CreateDirectory(fresh);
        foreach (string part in new[] { "plugins", "config" })
        {
            string from = Path.Combine(install.Folder, "BepInEx", part);
            if (Directory.Exists(from)) PluginStore.CopyDirectory(from, Path.Combine(fresh, part));
        }
        if (Directory.Exists(snap)) Directory.Delete(snap, true);
        Directory.Move(fresh, snap);
    }

    /// <summary>
    /// The background check: for each install, put back what a YARG update removed, or save a fresh copy of plugins and
    /// settings when everything is in place. Installs the launcher is still writing (no game yet) are left for later.
    /// </summary>
    public async Task CheckAsync(IEnumerable<YargInstall> installs, CancellationToken cancel = default)
    {
        foreach (var install in installs)
        {
            if (install.Kind == GameKind.None) continue;
            try
            {
                if (AllInstalled(install)) Snapshot(install);
                else
                {
                    _log($"{install.Label} is missing BepInEx or a plugin: putting them back.");
                    await InstallAsync(install, null, cancel);
                    Snapshot(install);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManagerException or HttpRequestException)
            {
                _log($"Couldn't put the plugins back into {install.Label}: {e.Message}");
            }
        }
    }
}

public static class Versions
{
    /// <summary>1.2.1.0 as "1.2.1".</summary>
    public static string Short(Version v) => v.Revision > 0 ? v.ToString(4) : v.Build >= 0 ? v.ToString(3) : v.ToString(2);

    /// <summary>A release tag ("v1.2.1", "1.2.1", "Browser 1.2.1") as a version; null if it has none.</summary>
    public static Version? FromTag(string tag)
    {
        var match = System.Text.RegularExpressions.Regex.Match(tag ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?");
        if (!match.Success) return null;
        int Part(int i) => match.Groups[i].Success ? int.Parse(match.Groups[i].Value) : 0;
        return new Version(Part(1), Part(2), Part(3), Part(4));
    }

    /// <summary>Compares ignoring missing parts (1.2 == 1.2.0.0).</summary>
    public static int Compare(Version a, Version b) =>
        Normalize(a).CompareTo(Normalize(b));

    private static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
}
