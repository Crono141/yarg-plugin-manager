namespace YargPluginManager;

/// <summary>
/// The background job: watches the folders that hold the kept-installed YARG versions ("YARG Installs"), and once the
/// launcher has stopped writing for a while, puts back what an update removed. A check also runs every 30 minutes in
/// case a change was missed, and updates are looked for once a day when the settings allow. Changes under BepInEx are
/// the plugins' own (logs, settings) and don't count.
/// </summary>
public sealed class Watcher
{
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan Fallback = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan UpdateInterval = TimeSpan.FromDays(1);

    private readonly Manager _manager;
    private readonly List<FileSystemWatcher> _watchers = new();
    private DateTime? _pendingSince;
    private readonly object _lock = new();

    public Watcher(Manager manager) { _manager = manager; }

    /// <summary>Whether an event path counts as the launcher changing an install (not a plugin writing under BepInEx).</summary>
    public static bool Counts(string? path) =>
        path == null || !path.Replace('\\', '/').Split('/').Contains("BepInEx", StringComparer.Ordinal);

    public async Task RunAsync(CancellationToken cancel)
    {
        _manager.Log("Watching YARG installs.");
        Rewatch();
        await CheckAsync(cancel);
        var lastCheck = DateTime.UtcNow;
        while (!cancel.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(2), cancel); }
            catch (TaskCanceledException) { break; }

            bool due;
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                // The periodic check waits too while changes are pending, so it never installs into a half-written folder.
                due = _pendingSince is { } since ? now - since >= Quiet : now - lastCheck >= Fallback;
                if (due) _pendingSince = null;
            }
            if (!due) continue;
            await CheckAsync(cancel);
            lastCheck = DateTime.UtcNow;
            Rewatch(); // a new install folder may exist now
        }
        foreach (var w in _watchers) w.Dispose();
    }

    private async Task CheckAsync(CancellationToken cancel)
    {
        try
        {
            await _manager.Keeper.CheckAsync(_manager.Watched.Installs(), cancel);
            var settings = _manager.Settings;
            if (settings.CheckForUpdates && (settings.LastUpdateCheck is not { } last || DateTimeOffset.Now - last >= UpdateInterval))
            {
                var checks = await _manager.Updater.CheckAllAsync(cancel);
                settings.LastUpdateCheck = DateTimeOffset.Now;
                settings.Save(_manager.Paths);
                var available = checks.Where(c => c.Available && c.DownloadUrl != null).ToList();
                if (available.Count > 0 && settings.InstallUpdatesAutomatically) await _manager.UpdateAllAsync(available, cancel);
                else foreach (var c in available) _manager.Log($"Update available: {_manager.Store.Get(c.Folder)?.Name ?? c.Folder} {c.Latest}.");
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Nothing here may end the watcher.
            _manager.Log($"Check failed: {e.Message}");
        }
    }

    private void Rewatch()
    {
        var roots = _manager.Watched.Installs()
            .Select(i => Path.GetDirectoryName(Path.GetDirectoryName(i.Folder.TrimEnd('/', '\\'))))
            .OfType<string>().Where(Directory.Exists).Distinct(StringComparer.Ordinal).ToList();
        if (roots.SequenceEqual(_watchers.Select(w => w.Path))) return;
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
        foreach (string root in roots)
        {
            try
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                    InternalBufferSize = 64 * 1024,
                };
                watcher.Created += OnChange;
                watcher.Changed += OnChange;
                watcher.Deleted += OnChange;
                watcher.Renamed += (_, e) => OnChange(null, e);
                watcher.Error += (_, _) => Pending();
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
            {
                _manager.Log($"Can't watch {root} ({e.Message}); it's checked every 30 minutes instead.");
            }
        }
    }

    private void OnChange(object? sender, FileSystemEventArgs e)
    {
        if (Counts(e.FullPath)) Pending();
    }

    private void Pending()
    {
        lock (_lock) _pendingSince = DateTime.UtcNow;
    }
}
