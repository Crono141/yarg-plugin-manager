using System.IO.Compression;
using System.Reflection;

namespace YargPluginManager;

/// <summary>
/// One plugin the manager (or an installer) keeps: its files in plugins/&lt;folder&gt;/, the same folder name it has
/// in BepInEx/plugins. name.txt and usage.txt are the plugin's display name and a one-line how-to (from its release).
/// </summary>
public sealed class KeptPlugin
{
    public string Folder { get; }
    /// <summary>The mod's folder in the library.</summary>
    public string Dir { get; }

    public KeptPlugin(string source) { Dir = source; Folder = Path.GetFileName(source); }

    public string Name => FirstLine("name.txt") is { Length: > 0 } name ? name : Folder;
    public string Usage => FirstLine("usage.txt");

    public IReadOnlyList<string> Files => Directory.GetFiles(Dir, "*.dll").Select(Path.GetFileName).OfType<string>()
        .OrderBy(f => f, StringComparer.Ordinal).ToList();

    /// <summary>The main DLL (&lt;folder&gt;.dll, else the first one).</summary>
    public string? MainDll
    {
        get
        {
            string main = Path.Combine(Dir, Folder + ".dll");
            if (File.Exists(main)) return main;
            return Files.Count > 0 ? Path.Combine(Dir, Files[0]) : null;
        }
    }

    public Version? Version => MainDll is { } dll ? PluginStore.VersionOf(dll) : null;

    /// <summary>Where updates come from (source.json; the catalog's for known mods).</summary>
    public ModSource Source => ModSource.Load(Dir);

    public string Description => CatalogEntry.Find(Folder)?.Description ?? "";

    private string FirstLine(string file)
    {
        string path = Path.Combine(Dir, file);
        try { return File.Exists(path) ? (File.ReadLines(path).FirstOrDefault() ?? "").Trim() : ""; }
        catch (IOException) { return ""; }
    }
}

/// <summary>A plugin folder in a YARG's BepInEx/plugins.</summary>
public sealed record InstalledPlugin(string Path)
{
    public string Folder => System.IO.Path.GetFileName(Path);

    public Version? Version
    {
        get
        {
            string main = System.IO.Path.Combine(Path, Folder + ".dll");
            return File.Exists(main) ? PluginStore.VersionOf(main) : null;
        }
    }
}

/// <summary>The plugins kept in the data folder: what a reinstall puts back, and what updates replace.</summary>
public sealed class PluginStore
{
    private readonly DataPaths _paths;

    public PluginStore(DataPaths paths) { _paths = paths; }

    public IReadOnlyList<KeptPlugin> All()
    {
        if (!Directory.Exists(_paths.Plugins)) return Array.Empty<KeptPlugin>();
        return Directory.GetDirectories(_paths.Plugins)
            .Where(d => Directory.GetFiles(d, "*.dll").Length > 0)
            .OrderBy(d => d, StringComparer.Ordinal)
            .Select(d => new KeptPlugin(d))
            .ToList();
    }

    public KeptPlugin? Get(string folder) => All().FirstOrDefault(p => p.Folder == folder);

    /// <summary>
    /// Replaces (or adds) a kept plugin with the files of a plugin folder. Its update source, name and how-to stay
    /// unless the new files bring their own.
    /// </summary>
    public KeptPlugin Keep(string sourceFolder)
    {
        string folder = Path.GetFileName(sourceFolder.TrimEnd('/', '\\'));
        string dest = Path.Combine(_paths.Plugins, folder);
        string staging = dest + ".new";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        CopyDirectory(sourceFolder, staging);
        foreach (string keep in new[] { ModSource.FileName, "name.txt", "usage.txt" })
        {
            string old = Path.Combine(dest, keep), fresh = Path.Combine(staging, keep);
            if (File.Exists(old) && !File.Exists(fresh)) File.Copy(old, fresh);
        }
        if (Directory.Exists(dest)) Directory.Delete(dest, true);
        Directory.Move(staging, dest);
        return new KeptPlugin(dest);
    }

    /// <summary>
    /// Keeps a copy of a plugin found installed in a YARG (BepInEx/plugins/&lt;folder&gt;): its DLLs, and its name and
    /// how-to from the catalog. For plugins installed by hand or by an older installer, which the store didn't have.
    /// </summary>
    public KeptPlugin Adopt(string installedFolder, CatalogEntry? entry)
    {
        string folder = Path.GetFileName(installedFolder.TrimEnd('/', '\\'));
        string staging = Path.Combine(Path.GetTempPath(), "yarg-plugin-manager-adopt-" + Guid.NewGuid().ToString("N"), folder);
        Directory.CreateDirectory(staging);
        try
        {
            foreach (string dll in Directory.GetFiles(installedFolder, "*.dll")) File.Copy(dll, Path.Combine(staging, Path.GetFileName(dll)));
            if (entry != null)
            {
                File.WriteAllText(Path.Combine(staging, "name.txt"), entry.Name + "\n");
                if (entry.Usage.Length > 0) File.WriteAllText(Path.Combine(staging, "usage.txt"), entry.Usage + "\n");
            }
            return Keep(staging);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(staging)!, true); } catch (IOException) { }
        }
    }

    /// <summary>The plugin folders installed in a YARG (BepInEx/plugins/&lt;folder&gt; with DLLs), whoever installed them.</summary>
    public static IReadOnlyList<InstalledPlugin> InstalledIn(YargInstall install)
    {
        string plugins = Path.Combine(install.Folder, "BepInEx", "plugins");
        if (!Directory.Exists(plugins)) return Array.Empty<InstalledPlugin>();
        return Directory.GetDirectories(plugins).Where(d => Directory.GetFiles(d, "*.dll").Length > 0)
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase).Select(d => new InstalledPlugin(d)).ToList();
    }

    /// <summary>
    /// Keeps a downloaded update: a zip (every plugin folder in it, see <see cref="KeepFromZip"/>) or a single DLL,
    /// which becomes &lt;folder&gt;/&lt;folder&gt;.dll. Returns the mod <paramref name="folder"/> as kept.
    /// </summary>
    public KeptPlugin KeepDownload(string file, string folder)
    {
        if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            string staging = Path.Combine(Path.GetTempPath(), "yarg-plugin-manager-dll-" + Guid.NewGuid().ToString("N"), folder);
            Directory.CreateDirectory(staging);
            try
            {
                File.Copy(file, Path.Combine(staging, folder + ".dll"));
                return Keep(staging);
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(staging)!, true); } catch (IOException) { }
            }
        }
        var kept = KeepFromZip(file);
        return kept.FirstOrDefault(k => k.Folder == folder) ?? kept[0];
    }

    public void Forget(string folder)
    {
        string dest = Path.Combine(_paths.Plugins, folder);
        if (Directory.Exists(dest)) Directory.Delete(dest, true);
    }

    /// <summary>
    /// The plugins in a release zip, kept: a zip in the installers' layout (&lt;name&gt;/plugins/&lt;folder&gt;/ or
    /// plugins/&lt;folder&gt;/), or a zip of BepInEx/plugins/&lt;folder&gt;/. Returns what was kept.
    /// </summary>
    public IReadOnlyList<KeptPlugin> KeepFromZip(string zip)
    {
        string temp = Path.Combine(Path.GetTempPath(), "yarg-plugin-manager-" + Guid.NewGuid().ToString("N"));
        try
        {
            ZipFile.ExtractToDirectory(zip, temp);
            var folders = PluginFoldersIn(temp);
            if (folders.Count == 0) throw new ManagerException("That zip has no plugin in it (no plugins/<name>/ folder with a DLL).");
            return folders.Select(Keep).ToList();
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    /// <summary>The plugin folders in an unpacked release: the folders with DLLs inside any "plugins" folder.</summary>
    public static List<string> PluginFoldersIn(string root)
    {
        return Directory.GetDirectories(root, "plugins", SearchOption.AllDirectories)
            .SelectMany(Directory.GetDirectories)
            .Where(d => Directory.GetFiles(d, "*.dll").Length > 0)
            .OrderBy(d => d, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>A DLL's assembly version, read without loading it; null if it isn't a .NET assembly.</summary>
    public static Version? VersionOf(string dll)
    {
        try { return AssemblyName.GetAssemblyName(dll).Version; }
        catch (Exception e) when (e is BadImageFormatException or IOException or FileLoadException) { return null; }
    }

    public static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (string dir in Directory.GetDirectories(from)) CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
