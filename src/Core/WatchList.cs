namespace YargPluginManager;

/// <summary>The YARG installs kept installed (the installers' auto-reinstall.txt: one YARG folder per line).</summary>
public sealed class WatchList
{
    private readonly DataPaths _paths;

    public WatchList(DataPaths paths) { _paths = paths; }

    public IReadOnlyList<YargInstall> Installs()
    {
        if (!File.Exists(_paths.WatchList)) return Array.Empty<YargInstall>();
        return File.ReadAllLines(_paths.WatchList).Select(l => l.Trim()).Where(l => l.Length > 0)
            .Distinct(StringComparer.Ordinal).Select(l => new YargInstall(l)).ToList();
    }

    public bool Contains(YargInstall install) => Installs().Any(i => Same(i.Folder, install.Folder));

    public void Add(YargInstall install) => Write(Installs().Append(install));

    public void Remove(YargInstall install) => Write(Installs().Where(i => !Same(i.Folder, install.Folder)));

    /// <summary>Writes the list, dropping installs whose launcher folder is gone (a removed YARG version).</summary>
    private void Write(IEnumerable<YargInstall> installs)
    {
        Directory.CreateDirectory(_paths.DataDir);
        var lines = installs.Where(i => Directory.Exists(Path.GetDirectoryName(i.Folder)))
            .Select(i => i.Folder).Distinct(StringComparer.Ordinal).ToList();
        File.WriteAllLines(_paths.WatchList, lines);
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
