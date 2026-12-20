using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace YargPluginManager.App;

/// <summary>
/// The window: the YARG installs with BepInEx and plugin status (and whether each is kept installed), the plugins with
/// their versions and updates, the settings, and the log. Built in code; every action runs off the UI thread and
/// redraws when it's done.
/// </summary>
internal sealed class MainWindow : Window
{
    private readonly Manager _manager;
    private readonly StackPanel _installs = new() { Spacing = 8 };
    private readonly StackPanel _plugins = new() { Spacing = 8 };
    private readonly StackPanel _settings = new() { Spacing = 6 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
    private readonly SelectableTextBlock _log = new() { FontFamily = new FontFamily("monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
    // The log scrolls on its own, so new lines never move the page.
    private readonly ScrollViewer _logScroll = new() { Height = 140 };
    private List<UpdateStatus> _updates = new();
    private bool _busy;

    private static readonly IBrush Good = new SolidColorBrush(Color.Parse("#6fcf7c"));
    private static readonly IBrush Warn = new SolidColorBrush(Color.Parse("#f2c94c"));
    private static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#eb5757"));
    private static readonly IBrush Card = new SolidColorBrush(Color.Parse("#2b2d31"));

    public MainWindow(Manager manager)
    {
        _manager = manager;
        Title = "YARG Plugin Manager";
        Background = new SolidColorBrush(Color.Parse("#1e1f22"));
        Width = 900;
        Height = 760;
        MinWidth = 640;
        _manager.Logged += line => Dispatcher.UIThread.Post(() => AppendLog(line));

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 14 };
        content.Children.Add(new TextBlock { Text = "YARG Plugin Manager", FontSize = 26, FontWeight = FontWeight.Bold });
        content.Children.Add(new TextBlock
        {
            Text = "Installs BepInEx and YARG plugins, puts them back after the YARC Launcher updates YARG, and keeps them up to date.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8,
        });
        content.Children.Add(_status);
        content.Children.Add(Section("YARG installs", _installs));
        content.Children.Add(Section("Plugins", _plugins));
        content.Children.Add(Section("Settings", _settings));
        _logScroll.Content = _log;
        content.Children.Add(Section("Log", new Border { Background = Card, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6), Child = _logScroll }));
        Content = new ScrollViewer { Content = content };

        foreach (string line in RecentLog()) AppendLog(line);
        _manager.Prepare();
        Redraw();
        Opened += async (_, _) =>
        {
            if (_manager.Settings.CheckForUpdates) await CheckUpdates(quiet: true);
        };
    }

    // ------------------------------------------------------------ drawing

    private void Redraw()
    {
        DrawInstalls();
        DrawPlugins();
        DrawSettings();
    }

    private void DrawInstalls()
    {
        _installs.Children.Clear();
        var installs = _manager.AllInstalls();
        var kept = _manager.Store.All();
        if (installs.Count == 0)
        {
            _installs.Children.Add(Note("No YARG installs from the YARC Launcher were found. Install YARG with the launcher, or add a YARG folder."));
        }
        foreach (var install in installs)
        {
            bool bepinex = BepInExSetup.IsInstalled(install);
            int have = kept.Count(p => Keeper.IsInstalled(install, p));
            bool watched = _manager.Watched.Contains(install);

            var title = new TextBlock { Text = install.Label, FontSize = 17, FontWeight = FontWeight.SemiBold };
            var state = new TextBlock
            {
                Text = (bepinex ? "BepInEx installed" : "No BepInEx") + $"  ·  {have} of {kept.Count} plugins",
                Foreground = bepinex && have == kept.Count ? Good : Warn,
            };
            var path = new TextBlock { Text = install.Folder, FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap };
            // What's actually in its BepInEx/plugins, whoever installed it.
            var catalog = CatalogEntry.BuiltIn();
            var present = PluginStore.InstalledIn(install).Select(p =>
            {
                string name = catalog.FirstOrDefault(c => c.Folder == p.Folder)?.Name ?? kept.FirstOrDefault(k => k.Folder == p.Folder)?.Name ?? p.Folder;
                return name + (p.Version is { } v && v > new Version(0, 0, 0, 0) ? " " + Versions.Short(v) : "");
            }).ToList();
            var plugins = new TextBlock
            {
                Text = present.Count == 0 ? "No plugins installed here" : "Installed here: " + string.Join(", ", present),
                TextWrapping = TextWrapping.Wrap, Opacity = 0.85,
            };
            var keep = new CheckBox { Content = "Keep plugins installed here", IsChecked = watched };
            keep.IsCheckedChanged += async (_, _) =>
            {
                if (keep.IsChecked == true)
                {
                    _manager.Watched.Add(install);
                    await Run($"Installing into {install.Label}", async () =>
                    {
                        await _manager.Keeper.InstallAsync(install);
                        _manager.Keeper.Snapshot(install);
                    });
                }
                else
                {
                    _manager.Watched.Remove(install);
                    Redraw();
                }
            };

            var buttons = Row(
                Button(bepinex && have == kept.Count ? "Reinstall" : "Install BepInEx and plugins", () => Run($"Installing into {install.Label}", async () =>
                {
                    await _manager.Keeper.InstallAsync(install);
                    _manager.Keeper.Snapshot(install);
                }), enabled: kept.Count > 0 || !bepinex));
            if (install.Kind == GameKind.Native && OperatingSystem.IsLinux())
                buttons.Children.Add(Button("Play with plugins", () => PlayAsync(install)));
            buttons.Children.Add(Button("Open folder", () => { OpenPath(install.Folder); return Task.CompletedTask; }));

            _installs.Children.Add(CardOf(title, state, plugins, path, keep, buttons));
        }
        _installs.Children.Add(Row(Button("Add a YARG folder...", AddYargFolderAsync)));
    }

    private void DrawPlugins()
    {
        _plugins.Children.Clear();
        var kept = _manager.Store.All();
        var catalog = CatalogEntry.BuiltIn();
        var folders = catalog.Select(c => c.Folder).Concat(kept.Select(k => k.Folder)).Distinct().ToList();
        foreach (string folder in folders)
        {
            var entry = catalog.FirstOrDefault(c => c.Folder == folder);
            var plugin = kept.FirstOrDefault(k => k.Folder == folder);
            var update = _updates.FirstOrDefault(u => u.Plugin.Folder == folder);

            string name = plugin?.Name ?? entry?.Name ?? folder;
            var title = new TextBlock { Text = name, FontSize = 17, FontWeight = FontWeight.SemiBold };
            var lines = new List<Control> { title };
            if (entry?.Description is { Length: > 0 } description) lines.Add(new TextBlock { Text = description, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });

            string version = plugin == null ? "Not installed" : plugin.Version is { } v ? "Installed: " + Versions.Short(v) : "Installed";
            var state = new TextBlock { Text = version, Foreground = plugin == null ? Warn : Good };
            if (update?.UpdateAvailable == true) { state.Text += $"  ·  update available: {update.Latest!.Tag}"; state.Foreground = Warn; }
            else if (update?.Latest != null && plugin != null) state.Text += "  ·  up to date";
            state.TextWrapping = TextWrapping.Wrap;
            lines.Add(state);
            if (update?.Error != null) lines.Add(Note(update.Error));
            if (plugin?.Usage is { Length: > 0 } usage) lines.Add(new TextBlock { Text = "How to use: " + usage, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });

            var buttons = Row();
            if (update?.UpdateAvailable == true)
                buttons.Children.Add(Button(plugin == null ? $"Install {update.Latest!.Tag}" : $"Update to {update.Latest!.Tag}",
                    () => Run($"Installing {name}", () => _manager.UpdateAllAsync(new[] { update }))));
            if (plugin != null)
                buttons.Children.Add(Button("Remove", () => Run($"Removing {name}", () =>
                {
                    foreach (var install in _manager.AllInstalls()) _manager.Keeper.Remove(install, folder);
                    _manager.Store.Forget(folder);
                    _manager.Log($"Removed {name}.");
                    return Task.CompletedTask;
                })));
            if (entry != null)
                buttons.Children.Add(Button("Releases", () => { OpenPath($"https://github.com/{entry.Repo}/releases"); return Task.CompletedTask; }));
            lines.Add(buttons);
            _plugins.Children.Add(CardOf(lines.ToArray()));
        }
        _plugins.Children.Add(Row(
            Button("Check for updates", () => CheckUpdates(quiet: false)),
            Button("Add a plugin from a release zip...", AddZipAsync)));
    }

    private void DrawSettings()
    {
        _settings.Children.Clear();
        var settings = _manager.Settings;

        var background = new CheckBox
        {
            Content = "Run in the background from login, and put BepInEx and the plugins back after every YARG update",
            IsChecked = Autostart.IsEnabled(),
        };
        background.IsCheckedChanged += (_, _) => _ = Run("Background watcher", () =>
        {
            _manager.Log(Autostart.Set(background.IsChecked == true));
            return Task.CompletedTask;
        });

        var check = new CheckBox { Content = "Check for plugin updates when this opens, and once a day in the background", IsChecked = settings.CheckForUpdates };
        check.IsCheckedChanged += (_, _) => { settings.CheckForUpdates = check.IsChecked == true; settings.Save(_manager.Paths); };
        var auto = new CheckBox { Content = "Install updates found in the background without asking", IsChecked = settings.InstallUpdatesAutomatically };
        auto.IsCheckedChanged += (_, _) => { settings.InstallUpdatesAutomatically = auto.IsChecked == true; settings.Save(_manager.Paths); };

        var token = new TextBox { Text = settings.GitHubToken, PasswordChar = '•', Watermark = "Only for plugins in private GitHub repositories", Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        token.LostFocus += (_, _) => { settings.GitHubToken = token.Text?.Trim() ?? ""; settings.Save(_manager.Paths); };

        _settings.Children.Add(background);
        _settings.Children.Add(check);
        _settings.Children.Add(auto);
        _settings.Children.Add(new TextBlock { Text = "GitHub token", Margin = new Thickness(0, 6, 0, 0) });
        _settings.Children.Add(token);
        _settings.Children.Add(Note($"Data folder (shared with the plugins' installers): {_manager.Paths.DataDir}"));
    }

    // ------------------------------------------------------------ actions

    /// <summary>Runs an action off the UI thread, one at a time, with its outcome in the status line and the log.</summary>
    private async Task Run(string what, Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _status.Text = what + "...";
        _status.Foreground = Brushes.White;
        try
        {
            await Task.Run(action);
            _status.Text = what + ": done.";
            _status.Foreground = Good;
        }
        catch (Exception e) when (e is ManagerException or IOException or HttpRequestException or UnauthorizedAccessException or InvalidDataException)
        {
            _status.Text = what + ": " + e.Message;
            _status.Foreground = Bad;
            _manager.Log($"{what} failed: {e.Message}");
        }
        finally
        {
            _busy = false;
            Redraw();
        }
    }

    private async Task CheckUpdates(bool quiet)
    {
        await Run("Checking for updates", async () =>
        {
            _updates = await _manager.Updater.CheckAsync(all: true);
            _manager.Settings.LastUpdateCheck = DateTimeOffset.Now;
            _manager.Settings.Save(_manager.Paths);
            int available = _updates.Count(u => u.UpdateAvailable && u.Kept != null);
            if (!quiet || available > 0)
                _manager.Log(available == 0 ? "No plugin updates." : $"{available} plugin update(s) available.");
        });
    }

    private async Task AddZipAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "A plugin release zip",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Zip") { Patterns = new[] { "*.zip" } } },
        });
        string? zip = files.FirstOrDefault()?.TryGetLocalPath();
        if (zip == null) return;
        await Run("Adding " + Path.GetFileName(zip), async () =>
        {
            foreach (var plugin in _manager.Store.KeepFromZip(zip))
            {
                _manager.Log($"Kept {plugin.Name}.");
                foreach (var install in _manager.Watched.Installs().Where(i => i.Kind != GameKind.None))
                    await _manager.Keeper.InstallAsync(install, new[] { plugin });
            }
        });
    }

    private async Task AddYargFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Your YARG folder, or the launcher's install folder" });
        string? path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path == null) return;
        var found = YargInstalls.Under(path).ToList();
        if (found.Count == 0)
        {
            _status.Text = $"{path} doesn't contain YARG.";
            _status.Foreground = Bad;
            return;
        }
        foreach (var install in found) _manager.Watched.Add(install);
        Redraw();
    }

    private async Task PlayAsync(YargInstall install)
    {
        _status.Text = $"Starting {install.Label}...";
        await Task.Run(() => Program.Play(_manager, install, Array.Empty<string>()));
        Redraw();
    }

    private static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception) { /* nothing to open it with */ }
    }

    // ------------------------------------------------------------ pieces

    private void AppendLog(string line)
    {
        _log.Text = string.Join('\n', ((_log.Text ?? "") + "\n" + line).Split('\n').Where(l => l.Length > 0).TakeLast(200));
        _logScroll.ScrollToEnd();
    }

    private IEnumerable<string> RecentLog()
    {
        try { return File.Exists(_manager.Paths.Log) ? File.ReadLines(_manager.Paths.Log).TakeLast(30).ToList() : Enumerable.Empty<string>(); }
        catch (IOException) { return Enumerable.Empty<string>(); }
    }

    private static Control Section(string title, Control body) => new StackPanel
    {
        Spacing = 8,
        Children = { new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 8, 0, 0) }, body },
    };

    private static Control CardOf(params Control[] children)
    {
        var panel = new StackPanel { Spacing = 4 };
        foreach (var child in children) panel.Children.Add(child);
        return new Border { Background = Card, CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10), Child = panel };
    }

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    private Button Button(string text, Func<Task> action, bool enabled = true)
    {
        var button = new Button { Content = text, IsEnabled = enabled };
        button.Click += async (_, _) => await action();
        return button;
    }

    private static TextBlock Note(string text) => new() { Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
}
