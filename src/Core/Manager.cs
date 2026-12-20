namespace YargPluginManager;

/// <summary>Everything the app works with, put together once.</summary>
public sealed class Manager : IDisposable
{
    public DataPaths Paths { get; }
    public PluginStore Store { get; }
    public Keeper Keeper { get; }
    public Updater Updater { get; }
    public WatchList Watched { get; }
    public ManagerSettings Settings { get; }
    public HttpClient Http { get; }

    /// <summary>Raised for every line written to the log (from any thread).</summary>
    public event Action<string>? Logged;

    public Manager(DataPaths? paths = null, HttpMessageHandler? handler = null, Func<bool, (string Name, string Sha256)>? bepinexPin = null)
    {
        Paths = paths ?? DataPaths.Default();
        Http = handler != null ? new HttpClient(handler) : new HttpClient();
        Http.Timeout = TimeSpan.FromMinutes(5);
        // GitHub's API requires a User-Agent; a plain product name, nothing about the player.
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"YargPluginManager/{typeof(Manager).Assembly.GetName().Version?.ToString(3)}");
        Settings = ManagerSettings.Load(Paths);
        Store = new PluginStore(Paths);
        Keeper = new Keeper(Paths, Store, new BepInExSetup(Paths, Http, bepinexPin), Log);
        Updater = new Updater(Paths, Http, Store, () => Settings.GitHubToken.Trim());
        Watched = new WatchList(Paths);
    }

    private readonly object _logLock = new();

    public void Log(string line)
    {
        string stamped = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}";
        lock (_logLock)
        {
            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                if (File.Exists(Paths.Log) && new FileInfo(Paths.Log).Length > 256 * 1024)
                    File.WriteAllLines(Paths.Log, File.ReadLines(Paths.Log).TakeLast(500));
                File.AppendAllText(Paths.Log, stamped + Environment.NewLine);
            }
            catch (IOException) { }
        }
        Logged?.Invoke(line);
    }

    /// <summary>
    /// Takes over the plugins it knows (the catalog's) that are installed in a YARG but not kept: put there by hand or
    /// by an older installer. The newest version found is kept, so updates and the background reinstall cover it.
    /// Plugins it doesn't know are left alone (the saved copies of BepInEx/plugins still bring them back).
    /// </summary>
    public List<KeptPlugin> AdoptInstalledPlugins()
    {
        var adopted = new List<KeptPlugin>();
        var catalog = CatalogEntry.BuiltIn();
        foreach (var entry in catalog)
        {
            var match = AllInstalls().SelectMany(i => PluginStore.InstalledIn(i).Select(p => (Install: i, Plugin: p)))
                .Where(x => x.Plugin.Folder == entry.Folder)
                .OrderByDescending(x => x.Plugin.Version ?? new Version(0, 0)).FirstOrDefault();
            if (match.Plugin == null) continue;
            var found = match.Plugin;
            var kept = Store.Get(entry.Folder);
            if (kept != null && (found.Version == null || kept.Version is { } have && Versions.Compare(have, found.Version) >= 0)) continue;
            try
            {
                adopted.Add(Store.Adopt(found.Path, entry));
                Log($"Now managing {entry.Name}{(found.Version is { } v ? " " + Versions.Short(v) : "")}, found in {match.Install.Label}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log($"Couldn't take over {entry.Name}: {e.Message}");
            }
        }
        return adopted;
    }

    /// <summary>
    /// YARG Song Browser's first installer (1.0 to 1.2) kept its files in YargSongBrowser next to this data folder.
    /// Its kept plugin, saved copies and list of installs are copied over once; its own files stay for its shortcuts.
    /// </summary>
    public void CopyOldInstallerData()
    {
        string old = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Paths.DataDir)!, "YargSongBrowser");
        string marker = System.IO.Path.Combine(Paths.DataDir, ".copied-from-YargSongBrowser");
        if (!Directory.Exists(old) || File.Exists(marker)) return;
        string oldPlugin = System.IO.Path.Combine(old, "installer", "plugin");
        if (Store.Get("YargSongBrowser") == null && Directory.Exists(oldPlugin) && Directory.GetFiles(oldPlugin, "*.dll").Length > 0)
        {
            string staging = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "yarg-plugin-manager-old-" + Guid.NewGuid().ToString("N"), "YargSongBrowser");
            PluginStore.CopyDirectory(oldPlugin, staging);
            File.WriteAllText(System.IO.Path.Combine(staging, "name.txt"), "YARG Song Browser\n");
            Store.Keep(staging);
            Directory.Delete(System.IO.Path.GetDirectoryName(staging)!, true);
        }
        string oldSnaps = System.IO.Path.Combine(old, "snapshots");
        if (Directory.Exists(oldSnaps))
            foreach (string snap in Directory.GetDirectories(oldSnaps))
            {
                string dest = System.IO.Path.Combine(Paths.Snapshots, System.IO.Path.GetFileName(snap));
                if (!Directory.Exists(dest)) PluginStore.CopyDirectory(snap, dest);
            }
        string oldList = System.IO.Path.Combine(old, "auto-reinstall.txt");
        if (File.Exists(oldList))
            foreach (string line in File.ReadAllLines(oldList).Where(l => l.Trim().Length > 0))
                Watched.Add(new YargInstall(line.Trim()));
        Directory.CreateDirectory(Paths.DataDir);
        File.WriteAllText(marker, DateTimeOffset.Now.ToString("O"));
        Log("Copied the Song Browser's earlier installer setup (YargSongBrowser).");
    }

    /// <summary>Everything to do before showing anything: old setups, plugins installed elsewhere.</summary>
    public void Prepare()
    {
        try { CopyOldInstallerData(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log($"Couldn't copy the earlier installer setup: {e.Message}"); }
        AdoptInstalledPlugins();
    }

    /// <summary>The installs to show: the launcher's, plus any kept-installed folder elsewhere.</summary>
    public List<YargInstall> AllInstalls() =>
        YargInstalls.Find().Concat(Watched.Installs().Where(i => i.Kind != GameKind.None))
            .DistinctBy(i => Path.GetFullPath(i.Folder).TrimEnd('/', '\\')).ToList();

    /// <summary>Installs the newest release of each kept plugin that has one, into every kept-installed YARG.</summary>
    public async Task<List<string>> UpdateAllAsync(IEnumerable<UpdateStatus>? statuses = null, CancellationToken cancel = default)
    {
        var done = new List<string>();
        foreach (var status in statuses ?? await Updater.CheckAsync(cancel: cancel))
        {
            if (!status.UpdateAvailable || status.Latest == null) continue;
            var kept = await Updater.DownloadAndKeepAsync(status.Latest, cancel);
            foreach (var install in Watched.Installs().Where(i => i.Kind != GameKind.None && BepInExSetup.IsInstalled(i)))
                await Keeper.InstallAsync(install, kept, cancel);
            Log($"Updated {status.Plugin.Name} to {status.Latest.Tag}.");
            done.Add($"{status.Plugin.Name} {status.Latest.Tag}");
        }
        Settings.LastUpdateCheck = DateTimeOffset.Now;
        Settings.Save(Paths);
        return done;
    }

    public void Dispose() => Http.Dispose();
}
