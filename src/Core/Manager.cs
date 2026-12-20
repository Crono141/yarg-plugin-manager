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
