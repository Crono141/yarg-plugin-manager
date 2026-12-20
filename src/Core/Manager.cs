namespace YargPluginManager;

/// <summary>Everything the app works with, put together once.</summary>
public sealed class Manager : IDisposable
{
    public DataPaths Paths { get; }
    public PluginStore Store { get; }
    public Keeper Keeper { get; }
    public Updater Updater { get; }
    public WatchList Watched { get; }
    public Selections Selections { get; }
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
        Selections = new Selections(Paths);
        Keeper = new Keeper(Paths, Store, new BepInExSetup(Paths, Http, bepinexPin), Selections, Log);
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
    /// Adds to the library every plugin installed in a YARG that it doesn't have yet (put there by hand, by an
    /// installer, or by another tool), with the catalog's name, how-to and update source where it knows the mod. A
    /// known mod found in a newer version than the library's replaces it. Mods already in the library stay as they are
    /// otherwise.
    /// </summary>
    public List<KeptPlugin> AdoptInstalledPlugins()
    {
        var adopted = new List<KeptPlugin>();
        var found = AllInstalls().SelectMany(i => PluginStore.InstalledIn(i).Select(p => (Install: i, Plugin: p)))
            .GroupBy(x => x.Plugin.Folder, StringComparer.Ordinal);
        foreach (var group in found)
        {
            var (install, plugin) = group.OrderByDescending(x => x.Plugin.Version ?? new Version(0, 0)).First();
            var entry = CatalogEntry.Find(group.Key);
            var kept = Store.Get(group.Key);
            if (kept != null && (entry == null || plugin.Version == null || kept.Version is { } have && Versions.Compare(have, plugin.Version) >= 0)) continue;
            try
            {
                var mod = Store.Adopt(plugin.Path, entry);
                adopted.Add(mod);
                Log($"Added {mod.Name}{(plugin.Version is { } v && v > new Version(0, 0, 0, 0) ? " " + Versions.Short(v) : "")} to the mod list, found in {install.Label}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log($"Couldn't add {group.Key} to the mod list: {e.Message}");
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
        YargInstalls.Find().Concat(Watched.Installs().Where(i => i.Kind != GameKind.None)).Concat(Selections.Installs())
            .DistinctBy(i => Path.GetFullPath(i.Folder).TrimEnd('/', '\\')).ToList();

    /// <summary>Downloads a mod's update into the library and copies it into every YARG version that has it ticked.</summary>
    public async Task<KeptPlugin> UpdateModAsync(KeptPlugin mod, UpdateCheck check, CancellationToken cancel = default)
    {
        var updated = await Updater.DownloadAsync(mod, check, cancel);
        foreach (var install in AllInstalls().Where(i => BepInExSetup.IsInstalled(i) && Selections.For(i, Store).Contains(mod.Folder)))
        {
            Keeper.CopyPlugin(updated.Dir, System.IO.Path.Combine(install.Folder, "BepInEx", "plugins", updated.Folder));
            Keeper.Snapshot(install);
        }
        Log($"Updated {updated.Name} to {check.Latest}.");
        return updated;
    }

    /// <summary>Every mod with an update available, updated.</summary>
    public async Task<List<string>> UpdateAllAsync(IEnumerable<UpdateCheck>? checks = null, CancellationToken cancel = default)
    {
        var done = new List<string>();
        foreach (var check in checks ?? await Updater.CheckAllAsync(cancel))
        {
            if (!check.Available || check.DownloadUrl == null || Store.Get(check.Folder) is not { } mod) continue;
            await UpdateModAsync(mod, check, cancel);
            done.Add($"{mod.Name} {check.Latest}");
        }
        Settings.LastUpdateCheck = DateTimeOffset.Now;
        Settings.Save(Paths);
        return done;
    }

    /// <summary>
    /// Adds mods from a source (a GitHub repo or a direct link): downloads the newest file, keeps every plugin in it
    /// (a zip) or the DLL as &lt;folder&gt;/&lt;folder&gt;.dll, and saves the source on each for later updates.
    /// </summary>
    public async Task<IReadOnlyList<KeptPlugin>> AddFromSourceAsync(ModSource source, string folder = "", CancellationToken cancel = default)
    {
        var latest = await Updater.ResolveAsync(source, cancel);
        string file = await Updater.DownloadFileAsync(source, latest.DownloadUrl, latest.FileName, cancel);
        IReadOnlyList<KeptPlugin> kept;
        if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            if (folder.Trim().Length == 0)
                folder = System.Text.RegularExpressions.Regex.Replace(System.IO.Path.GetFileNameWithoutExtension(file), @"[-_. ]?(v?\d+(\.\d+)*|nightly|stable)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            kept = new[] { Store.KeepDownload(file, folder.Trim()) };
        }
        else
        {
            kept = Store.KeepFromZip(file);
        }
        foreach (var mod in kept)
        {
            var saved = new ModSource { Type = source.Type, Repo = source.NormalizedRepo.Length > 0 ? source.NormalizedRepo : source.Repo, Asset = source.Asset, Link = source.Link, Installed = latest.Stamp };
            saved.Save(mod.Dir);
            Log($"Added {mod.Name} from {saved.Describe}.");
        }
        return kept;
    }

    /// <summary>Removes a mod from the library, from every YARG version's choices, and from every YARG it's in.</summary>
    public void RemoveMod(string folder)
    {
        string name = Store.Get(folder)?.Name ?? folder;
        foreach (var install in AllInstalls()) Keeper.Remove(install, folder);
        Selections.ForgetMod(folder);
        Store.Forget(folder);
        Log($"Removed {name}.");
    }

    /// <summary>
    /// Starts a YARG version with its mods: puts back what an update removed first, then starts it with BepInEx
    /// (Linux: through run_bepinex.sh, since nothing else loads BepInEx there; Windows: YARG.exe, which loads it through
    /// winhttp.dll), and saves the plugins and settings when it closes.
    /// </summary>
    public async Task PlayAsync(YargInstall install, IReadOnlyList<string>? gameArgs = null, CancellationToken cancel = default)
    {
        if (install.Kind == GameKind.None) throw new ManagerException($"{install.Folder} doesn't contain YARG.");
        if (install.Kind == GameKind.Windows && !OperatingSystem.IsWindows())
            throw new ManagerException("This is the Windows build of YARG: start it from Steam or Lutris with WINEDLLOVERRIDES=\"winhttp=n,b\".");
        try
        {
            if (!Keeper.AllInstalled(install)) await Keeper.InstallAsync(install, null, cancel);
        }
        catch (Exception e) when (e is ManagerException or IOException or HttpRequestException)
        {
            Log($"Couldn't put the mods back before starting YARG: {e.Message}");
        }
        bool bepinex = BepInExSetup.IsInstalled(install);
        string exe = install.Kind == GameKind.Native ? (bepinex ? "run_bepinex.sh" : install.NativeExe) : "YARG.exe";
        var info = new System.Diagnostics.ProcessStartInfo(System.IO.Path.Combine(install.Folder, exe))
        {
            WorkingDirectory = install.Folder,
            UseShellExecute = false,
        };
        foreach (string a in gameArgs ?? Array.Empty<string>()) info.ArgumentList.Add(a);
        Log($"Starting {install.Label}{(bepinex ? " with BepInEx" : "")}.");
        using (var game = System.Diagnostics.Process.Start(info))
            if (game != null) await game.WaitForExitAsync(cancel);
        Keeper.Snapshot(install);
    }

    public void Dispose() => Http.Dispose();
}
