using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace YargPluginManager.App;

/// <summary>
/// The window, as a mod manager (Crono141, 2026-12-20): pick a YARG version at the top; tick its mods in the list;
/// Apply makes the version match (BepInEx first, ticked mods in, unticked out); Play starts it with them. The selected
/// mod's card shows where its updates come from (editable, GearLever-style), with Check for update and Update. Settings
/// and the log have their own tabs. Built in code; every action runs off the UI thread and redraws when done.
/// </summary>
internal sealed class MainWindow : Window
{
    private readonly Manager _manager;

    private readonly ComboBox _versions = new() { MinWidth = 260 };
    private readonly TextBlock _versionState = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _keep = new() { Content = "Put BepInEx and these mods back after YARG updates" };
    private readonly ListBox _modList = new() { MinHeight = 300 };
    private readonly ContentControl _card = new();
    private readonly StackPanel _addForm = new() { Spacing = 6, IsVisible = false };
    private readonly StackPanel _settings = new() { Spacing = 8, Margin = new Thickness(20) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _log = new() { FontFamily = new FontFamily("monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly ScrollViewer _logScroll = new();
    private readonly Button _apply, _play;

    private List<YargInstall> _installs = new();
    private YargInstall? _install;
    /// <summary>The ticked mods of the selected YARG version, applied or not.</summary>
    private HashSet<string> _ticked = new(StringComparer.Ordinal);
    private HashSet<string> _applied = new(StringComparer.Ordinal);
    private string? _selectedMod;
    private readonly Dictionary<string, UpdateCheck> _checks = new(StringComparer.Ordinal);
    private bool _busy, _drawing;

    private static readonly IBrush Good = new SolidColorBrush(Color.Parse("#6fcf7c"));
    private static readonly IBrush Warn = new SolidColorBrush(Color.Parse("#f2c94c"));
    private static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#eb5757"));
    private static readonly IBrush Card = new SolidColorBrush(Color.Parse("#2b2d31"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#a0a4ab"));

    public MainWindow(Manager manager)
    {
        _manager = manager;
        Title = "YARG Plugin Manager";
        Background = new SolidColorBrush(Color.Parse("#1e1f22"));
        Width = 1040;
        Height = 760;
        MinWidth = 760;
        _manager.Logged += line => Dispatcher.UIThread.Post(() => AppendLog(line));

        _apply = Button("Apply", ApplyAsync);
        _apply.Classes.Add("accent");
        _play = Button("Play", PlayAsync);

        _versions.SelectionChanged += (_, _) =>
        {
            if (_drawing || _versions.SelectedIndex < 0 || _versions.SelectedIndex >= _installs.Count) return;
            SelectInstall(_installs[_versions.SelectedIndex]);
        };
        _keep.IsCheckedChanged += (_, _) =>
        {
            if (_drawing || _install == null) return;
            if (_keep.IsChecked == true) _manager.Watched.Add(_install);
            else _manager.Watched.Remove(_install);
            DrawVersionState();
        };
        _modList.SelectionChanged += (_, _) =>
        {
            if (_drawing) return;
            _selectedMod = (_modList.SelectedItem as Control)?.Tag as string;
            DrawCard();
        };

        var top = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Row(new TextBlock { Text = "YARG version", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold },
                    _versions, _apply, _play, Button("Open folder", () => { if (_install != null) Open(_install.Folder); return Task.CompletedTask; }),
                    Button("Add a YARG folder...", AddYargFolderAsync)),
                _versionState,
                _keep,
            },
        };

        var listColumn = new DockPanel();
        var listButtons = new WrapPanel();
        listButtons.Children.Add(Spaced(Button("Check all for updates", CheckAllAsync)));
        listButtons.Children.Add(Spaced(Button("Update all", UpdateAllAsync)));
        listButtons.Children.Add(Spaced(Button("Add from a zip...", AddZipAsync)));
        listButtons.Children.Add(Spaced(Button("Add from GitHub or a link...", () => { _addForm.IsVisible = !_addForm.IsVisible; return Task.CompletedTask; })));
        DockPanel.SetDock(listButtons, Dock.Bottom);
        DockPanel.SetDock(_addForm, Dock.Bottom);
        listColumn.Children.Add(listButtons);
        listColumn.Children.Add(_addForm);
        listColumn.Children.Add(_modList);
        BuildAddForm();

        var cardScroll = new ScrollViewer { Content = _card };
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,16,4*") };
        Grid.SetColumn(listColumn, 0);
        Grid.SetColumn(cardScroll, 2);
        columns.Children.Add(listColumn);
        columns.Children.Add(cardScroll);

        var modsTab = new DockPanel { Margin = new Thickness(20, 16) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        _status.Margin = new Thickness(0, 10, 0, 0);
        var gap = new Border { Height = 12 };
        DockPanel.SetDock(gap, Dock.Top);
        modsTab.Children.Add(top);
        modsTab.Children.Add(_status);
        modsTab.Children.Add(gap);
        modsTab.Children.Add(columns);

        _logScroll.Content = _log;
        _logScroll.Margin = new Thickness(20);
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Mods", Content = modsTab });
        tabs.Items.Add(new TabItem { Header = "Settings", Content = new ScrollViewer { Content = _settings } });
        tabs.Items.Add(new TabItem { Header = "Log", Content = _logScroll });
        Content = tabs;

        foreach (string line in RecentLog()) AppendLog(line);
        _manager.Prepare();
        Reload();
        Opened += async (_, _) =>
        {
            if (_manager.Settings.CheckForUpdates) await CheckAllAsync(quiet: true);
        };
    }

    // ------------------------------------------------------------ state

    /// <summary>Reads everything again: YARG versions, the library, the selected version's ticks.</summary>
    private void Reload()
    {
        _installs = _manager.AllInstalls();
        var keep = _install != null ? _installs.FirstOrDefault(i => i.Folder == _install.Folder) : null;
        keep ??= _installs.FirstOrDefault(i => _manager.Watched.Contains(i)) ?? _installs.FirstOrDefault();
        _drawing = true;
        _versions.ItemsSource = _installs.Select(i => i.Label).ToList();
        _versions.SelectedIndex = keep != null ? _installs.IndexOf(keep) : -1;
        _drawing = false;
        if (keep != null) SelectInstall(keep, keepTicks: keep.Folder == _install?.Folder);
        else
        {
            _install = null;
            _versionState.Text = "No YARG installs from the YARC Launcher were found. Install YARG with the launcher, or add a YARG folder.";
            _versionState.Foreground = Warn;
            DrawList();
            DrawCard();
        }
        DrawSettings();
    }

    private void SelectInstall(YargInstall install, bool keepTicks = false)
    {
        bool same = _install?.Folder == install.Folder;
        _install = install;
        _applied = _manager.Selections.For(install, _manager.Store).ToHashSet(StringComparer.Ordinal);
        // The library can have mods that were added (and ticked) since; keep those ticks.
        if (!(keepTicks && same)) _ticked = new HashSet<string>(_applied, StringComparer.Ordinal);
        DrawVersionState();
        DrawList();
        DrawCard();
    }

    /// <summary>Something to apply: ticks changed, a ticked mod or BepInEx missing, or this version's choice never saved.</summary>
    private bool Pending => _install != null && (!_ticked.SetEquals(_applied) || !_manager.Keeper.AllInstalled(_install) || !_manager.Selections.HasSaved(_install));

    // ------------------------------------------------------------ drawing

    private void DrawVersionState()
    {
        if (_install == null) return;
        _drawing = true;
        _keep.IsChecked = _manager.Watched.Contains(_install);
        _drawing = false;
        bool bepinex = BepInExSetup.IsInstalled(_install);
        bool changed = !_ticked.SetEquals(_applied);
        string text = (bepinex ? "BepInEx installed" : "No BepInEx yet: Apply installs it") + "  ·  " + _install.Folder;
        if (changed) text = "Changes not applied yet.  " + text;
        _versionState.Text = text;
        _versionState.Foreground = bepinex && !changed ? Muted : Warn;
        _apply.IsEnabled = !_busy;
        _play.IsEnabled = !_busy && (_install.Kind == GameKind.Native || OperatingSystem.IsWindows() && _install.Kind == GameKind.Windows);
    }

    private void DrawList()
    {
        _drawing = true;
        var items = new List<Control>();
        if (_install != null)
        {
            var installed = PluginStore.InstalledIn(_install).ToDictionary(p => p.Folder, StringComparer.Ordinal);
            foreach (var mod in _manager.Store.All())
            {
                string folder = mod.Folder;
                var tick = new CheckBox { IsChecked = _ticked.Contains(folder), VerticalAlignment = VerticalAlignment.Center };
                tick.IsCheckedChanged += (_, _) =>
                {
                    if (_drawing) return;
                    if (tick.IsChecked == true) _ticked.Add(folder); else _ticked.Remove(folder);
                    DrawVersionState();
                };
                string here = installed.TryGetValue(folder, out var inst)
                    ? "in this YARG" + (inst.Version is { } v && v > new Version(0, 0, 0, 0) ? " " + Versions.Short(v) : "")
                    : "not in this YARG";
                string version = mod.Version is { } kv && kv > new Version(0, 0, 0, 0) ? Versions.Short(kv) + "  ·  " : "";
                var detail = new TextBlock { Text = version + here, FontSize = 12, Foreground = Muted };
                if (_checks.TryGetValue(folder, out var check))
                {
                    if (check.Available && check.Error == null) { detail.Text += $"  ·  update: {check.Latest}"; detail.Foreground = Warn; }
                    else if (check.Error == null) detail.Text += "  ·  up to date";
                }
                var text = new StackPanel { Spacing = 1 };
                text.Children.Add(new TextBlock { Text = mod.Name, FontWeight = FontWeight.SemiBold });
                text.Children.Add(detail);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Tag = folder, Margin = new Thickness(2, 3) };
                row.Children.Add(tick);
                row.Children.Add(text);
                items.Add(row);
            }
        }
        _modList.ItemsSource = items;
        if (items.Count == 0) _selectedMod = null;
        else if (_selectedMod == null || items.All(i => (string?) i.Tag != _selectedMod)) _selectedMod = (string?) items[0].Tag;
        _modList.SelectedItem = items.FirstOrDefault(i => (string?) i.Tag == _selectedMod);
        _drawing = false;
    }

    private void DrawCard()
    {
        var mod = _selectedMod != null ? _manager.Store.Get(_selectedMod) : null;
        if (mod == null)
        {
            _card.Content = CardOf(Note("No mods yet. Add one from a zip, from GitHub or a link, or install one with its own installer."));
            return;
        }
        var source = mod.Source;
        var lines = new List<Control> { new TextBlock { Text = mod.Name, FontSize = 20, FontWeight = FontWeight.Bold } };
        if (mod.Description.Length > 0) lines.Add(new TextBlock { Text = mod.Description, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 });
        lines.Add(Field("Folder", "BepInEx/plugins/" + mod.Folder));
        lines.Add(Field("Version", mod.Version is { } v && v > new Version(0, 0, 0, 0) ? Versions.Short(v) : "unknown"));
        lines.Add(Field("Files", string.Join(", ", mod.Files)));
        if (mod.Usage.Length > 0) lines.Add(Field("How to use", mod.Usage));

        lines.Add(new TextBlock { Text = "Updates", FontSize = 16, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        lines.Add(Field("Source", source.Describe));
        if (source.Installed.Length > 0) lines.Add(Field("Last downloaded", source.Installed));
        _checks.TryGetValue(mod.Folder, out var check);
        if (check != null)
        {
            var state = new TextBlock { TextWrapping = TextWrapping.Wrap };
            if (check.Error != null) { state.Text = check.Error; state.Foreground = Bad; }
            else if (check.Available) { state.Text = $"Update available: {check.Latest}"; state.Foreground = Warn; }
            else { state.Text = $"Up to date ({check.Latest})"; state.Foreground = Good; }
            lines.Add(state);
        }
        var buttons = new WrapPanel();
        buttons.Children.Add(Spaced(Button("Check for update", () => CheckOneAsync(mod), enabled: source.IsSet)));
        if (check is { Available: true, Error: null }) buttons.Children.Add(Spaced(Button($"Update to {check.Latest}", () => UpdateOneAsync(mod, check))));
        string? page = source.Type == ModSource.GitHub && source.IsSet ? $"https://github.com/{source.NormalizedRepo}/releases"
            : source.Type == ModSource.Url && source.IsSet ? source.Link : null;
        if (page != null) buttons.Children.Add(Spaced(Button("Open page", () => { Open(page); return Task.CompletedTask; })));
        buttons.Children.Add(Spaced(Button("Remove mod", () => Run($"Removing {mod.Name}", () =>
        {
            _manager.RemoveMod(mod.Folder);
            Dispatcher.UIThread.Post(() => _ticked.Remove(mod.Folder));
            return Task.CompletedTask;
        }))));
        lines.Add(buttons);
        lines.Add(SourceEditor(mod, source));
        _card.Content = CardOf(lines.ToArray());
    }

    /// <summary>Where updates come from: none, a GitHub repo (and which release file), or a direct link.</summary>
    private Control SourceEditor(KeptPlugin mod, ModSource source)
    {
        var type = new ComboBox { ItemsSource = new[] { "No updates", "GitHub releases", "Direct link" }, MinWidth = 200 };
        type.SelectedIndex = source.Type == ModSource.GitHub ? 1 : source.Type == ModSource.Url ? 2 : 0;
        var repo = new TextBox { Text = source.Repo, Watermark = "owner/name, or the GitHub page's address" };
        var asset = new TextBox { Text = source.Asset, Watermark = "Which release file (a pattern); empty takes the first zip or DLL" };
        var link = new TextBox { Text = source.Link, Watermark = "https://... the zip or DLL" };
        var github = new StackPanel { Spacing = 4 };
        github.Children.Add(repo);
        github.Children.Add(asset);
        void Show() { github.IsVisible = type.SelectedIndex == 1; link.IsVisible = type.SelectedIndex == 2; }
        type.SelectionChanged += (_, _) => Show();
        Show();
        var save = Button("Save source", () =>
        {
            var updated = new ModSource
            {
                Type = type.SelectedIndex switch { 1 => ModSource.GitHub, 2 => ModSource.Url, _ => ModSource.None },
                Repo = repo.Text?.Trim() ?? "",
                Asset = asset.Text?.Trim() ?? "",
                Link = link.Text?.Trim() ?? "",
                Installed = source.Installed,
            };
            updated.Save(mod.Dir);
            _checks.Remove(mod.Folder);
            _manager.Log($"Update source for {mod.Name}: {updated.Describe}.");
            DrawCard();
            return Task.CompletedTask;
        });
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(type);
        body.Children.Add(github);
        body.Children.Add(link);
        body.Children.Add(save);
        return new Expander { Header = "Edit source", HorizontalAlignment = HorizontalAlignment.Stretch, Content = body, Margin = new Thickness(0, 8, 0, 0) };
    }

    private void BuildAddForm()
    {
        var type = new ComboBox { ItemsSource = new[] { "GitHub releases", "Direct link" }, SelectedIndex = 0, MinWidth = 200 };
        var where = new TextBox { Watermark = "owner/name or https://github.com/owner/name" };
        var asset = new TextBox { Watermark = "Which release file (optional pattern, e.g. Nightly\\.dll$)" };
        var folder = new TextBox { Watermark = "Folder name, for a single DLL (optional)" };
        type.SelectionChanged += (_, _) =>
        {
            where.Watermark = type.SelectedIndex == 0 ? "owner/name or https://github.com/owner/name" : "https://... the zip or DLL";
            asset.IsVisible = type.SelectedIndex == 0;
        };
        var add = Button("Download and add", () =>
        {
            var source = type.SelectedIndex == 0
                ? new ModSource { Type = ModSource.GitHub, Repo = where.Text?.Trim() ?? "", Asset = asset.Text?.Trim() ?? "" }
                : new ModSource { Type = ModSource.Url, Link = where.Text?.Trim() ?? "" };
            string folderName = folder.Text ?? "";
            return Run("Adding a mod", async () =>
            {
                var added = await _manager.AddFromSourceAsync(source, folderName);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var mod in added) _ticked.Add(mod.Folder);
                    _selectedMod = added.FirstOrDefault()?.Folder;
                    _addForm.IsVisible = false;
                });
            });
        });
        _addForm.Children.Add(CardOf(new TextBlock { Text = "Add a mod", FontWeight = FontWeight.SemiBold }, type, where, asset, folder, add,
            Note("It's downloaded into the mod list and ticked for this YARG version; Apply puts it in.")));
    }

    private void DrawSettings()
    {
        _settings.Children.Clear();
        var settings = _manager.Settings;
        _settings.Children.Add(new TextBlock { Text = "Settings", FontSize = 20, FontWeight = FontWeight.Bold });

        var background = new CheckBox
        {
            Content = "Run in the background from login, and put BepInEx and the ticked mods back after every YARG update",
            IsChecked = Autostart.IsEnabled(),
        };
        background.IsCheckedChanged += (_, _) =>
        {
            bool on = background.IsChecked == true;
            _ = Run("Background watcher", () =>
            {
                _manager.Log(Autostart.Set(on));
                return Task.CompletedTask;
            });
        };
        var check = new CheckBox { Content = "Check for mod updates when this opens, and once a day in the background", IsChecked = settings.CheckForUpdates };
        check.IsCheckedChanged += (_, _) => { settings.CheckForUpdates = check.IsChecked == true; settings.Save(_manager.Paths); };
        var auto = new CheckBox { Content = "Install updates found in the background without asking", IsChecked = settings.InstallUpdatesAutomatically };
        auto.IsCheckedChanged += (_, _) => { settings.InstallUpdatesAutomatically = auto.IsChecked == true; settings.Save(_manager.Paths); };
        var token = new TextBox { Text = settings.GitHubToken, PasswordChar = '•', Watermark = "Only for mods in private GitHub repositories", Width = 460, HorizontalAlignment = HorizontalAlignment.Left };
        token.LostFocus += (_, _) => { settings.GitHubToken = token.Text?.Trim() ?? ""; settings.Save(_manager.Paths); };

        _settings.Children.Add(background);
        _settings.Children.Add(check);
        _settings.Children.Add(auto);
        _settings.Children.Add(new TextBlock { Text = "GitHub token", Margin = new Thickness(0, 8, 0, 0) });
        _settings.Children.Add(token);
        _settings.Children.Add(Note($"Data folder (shared with the plugins' installers): {_manager.Paths.DataDir}"));
        _settings.Children.Add(Row(Button("Open data folder", () => { Open(_manager.Paths.DataDir); return Task.CompletedTask; })));
    }

    // ------------------------------------------------------------ actions

    /// <summary>Runs an action off the UI thread, one at a time, with its outcome in the status line and the log.</summary>
    private async Task Run(string what, Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _status.Text = what + "...";
        _status.Foreground = Brushes.White;
        DrawVersionState();
        try
        {
            await Task.Run(action);
            _status.Text = what + ": done.";
            _status.Foreground = Good;
        }
        catch (Exception e) when (e is ManagerException or IOException or HttpRequestException or UnauthorizedAccessException
                                     or InvalidDataException or UriFormatException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            _status.Text = what + ": " + e.Message;
            _status.Foreground = Bad;
            _manager.Log($"{what} failed: {e.Message}");
        }
        finally
        {
            _busy = false;
            Reload();
        }
    }

    private Task ApplyAsync()
    {
        if (_install == null) return Task.CompletedTask;
        var install = _install;
        var ticked = _ticked.ToList();
        return Run($"Applying to {install.Label}", () => _manager.Keeper.ApplyAsync(install, ticked));
    }

    /// <summary>Play applies pending changes first, then starts that YARG with BepInEx.</summary>
    private async Task PlayAsync()
    {
        if (_install == null) return;
        if (Pending) await ApplyAsync();
        var install = _install;
        await Run($"Playing {install.Label} (its mods and settings are saved when it closes)", () => _manager.PlayAsync(install));
    }

    private Task CheckAllAsync() => CheckAllAsync(quiet: false);

    private Task CheckAllAsync(bool quiet) => Run("Checking for updates", async () =>
    {
        var checks = await _manager.Updater.CheckAllAsync();
        _manager.Settings.LastUpdateCheck = DateTimeOffset.Now;
        _manager.Settings.Save(_manager.Paths);
        await Dispatcher.UIThread.InvokeAsync(() => { foreach (var c in checks) _checks[c.Folder] = c; });
        int available = checks.Count(c => c.Available && c.Error == null);
        if (!quiet || available > 0) _manager.Log(available == 0 ? "No mod updates." : $"{available} mod update(s) available.");
    });

    private Task CheckOneAsync(KeptPlugin mod) => Run($"Checking {mod.Name}", async () =>
    {
        var check = await _manager.Updater.CheckAsync(mod);
        await Dispatcher.UIThread.InvokeAsync(() => _checks[mod.Folder] = check);
    });

    private Task UpdateOneAsync(KeptPlugin mod, UpdateCheck check) => Run($"Updating {mod.Name}", async () =>
    {
        await _manager.UpdateModAsync(mod, check);
        await Dispatcher.UIThread.InvokeAsync(() => _checks.Remove(mod.Folder));
    });

    private Task UpdateAllAsync()
    {
        var available = _checks.Values.Where(c => c.Available && c.Error == null).ToList();
        return Run("Updating mods", async () =>
        {
            var done = await _manager.UpdateAllAsync(available.Count > 0 ? available : null);
            if (done.Count == 0) _manager.Log("Everything is up to date.");
            await Dispatcher.UIThread.InvokeAsync(() => _checks.Clear());
        });
    }

    private async Task AddZipAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "A mod's release zip",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Zip") { Patterns = new[] { "*.zip" } } },
        });
        string? zip = files.FirstOrDefault()?.TryGetLocalPath();
        if (zip == null) return;
        await Run("Adding " + Path.GetFileName(zip), async () =>
        {
            var added = _manager.Store.KeepFromZip(zip);
            foreach (var mod in added) _manager.Log($"Added {mod.Name} to the mod list.");
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var mod in added) _ticked.Add(mod.Folder);
                _selectedMod = added.FirstOrDefault()?.Folder;
            });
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
        _install = found[0];
        Reload();
    }

    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception) { /* nothing to open it with */ }
    }

    // ------------------------------------------------------------ pieces

    private void AppendLog(string line)
    {
        _log.Text = string.Join('\n', ((_log.Text ?? "") + "\n" + line).Split('\n').Where(l => l.Length > 0).TakeLast(300));
        _logScroll.ScrollToEnd();
    }

    private IEnumerable<string> RecentLog()
    {
        try { return File.Exists(_manager.Paths.Log) ? File.ReadLines(_manager.Paths.Log).TakeLast(60).ToList() : Enumerable.Empty<string>(); }
        catch (IOException) { return Enumerable.Empty<string>(); }
    }

    private static Control Field(string label, string value)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.Inlines = new Avalonia.Controls.Documents.InlineCollection
        {
            new Avalonia.Controls.Documents.Run(label + ": ") { Foreground = Muted },
            new Avalonia.Controls.Documents.Run(value),
        };
        return text;
    }

    private static Control CardOf(params Control[] children)
    {
        var panel = new StackPanel { Spacing = 6 };
        foreach (var child in children) panel.Children.Add(child);
        return new Border { Background = Card, CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12), Child = panel };
    }

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    private static Control Spaced(Control control)
    {
        control.Margin = new Thickness(0, 4, 8, 0);
        return control;
    }

    private Button Button(string text, Func<Task> action, bool enabled = true)
    {
        var button = new Button { Content = text, IsEnabled = enabled };
        button.Click += async (_, _) => await action();
        return button;
    }

    private static TextBlock Note(string text) => new() { Text = text, Foreground = Muted, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
}
