using System.IO.Compression;
using System.Net;
using System.Text;
using Xunit;

namespace YargPluginManager.Tests;

/// <summary>A temporary folder with a fake YARC Launcher install and the manager's data folder.</summary>
internal sealed class Sandbox : IDisposable
{
    public readonly string Root = Path.Combine(Path.GetTempPath(), "ypm-test-" + Guid.NewGuid().ToString("N"));
    public DataPaths Paths => new DataPaths(Path.Combine(Root, "data"));

    /// <summary>A launcher install: "&lt;root&gt;/YARC/YARG Installs/&lt;id&gt;/installation" with tag.txt and the game.</summary>
    public YargInstall Install(string id = "n1", string tag = "b4509", bool native = true)
    {
        string folder = Path.Combine(Root, "YARC", "YARG Installs", id, "installation");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(folder)!, "tag.txt"), tag + "\n");
        File.WriteAllText(Path.Combine(folder, native ? "YARG.x86_64" : "YARG.exe"), "game");
        return new YargInstall(folder);
    }

    /// <summary>A plugin folder named &lt;folder&gt; holding a real .NET DLL (the test assembly) as its main DLL.</summary>
    public string PluginFolder(string folder, string parent, params string[] extra)
    {
        string dir = Path.Combine(parent, folder);
        Directory.CreateDirectory(dir);
        File.Copy(typeof(Sandbox).Assembly.Location, Path.Combine(dir, folder + ".dll"), true);
        foreach (string name in extra) File.WriteAllText(Path.Combine(dir, name), name);
        File.WriteAllText(Path.Combine(dir, "name.txt"), folder + " (display)\n");
        return dir;
    }

    /// <summary>A stand-in for the BepInEx zip: the files the manager checks for, and its pinned name and hash.</summary>
    public (string Name, string Sha256) FakeBepInEx(bool linux)
    {
        string name = linux ? "fake-bepinex-linux.zip" : "fake-bepinex-win.zip";
        Directory.CreateDirectory(Paths.Cache);
        string zip = Path.Combine(Paths.Cache, name);
        if (!File.Exists(zip))
        {
            using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
            void Add(string entry, string text)
            {
                using var w = new StreamWriter(archive.CreateEntry(entry).Open());
                w.Write(text);
            }
            Add("BepInEx/core/BepInEx.Preloader.dll", "preloader");
            if (linux) Add("run_bepinex.sh", "#!/bin/sh\nexecutable_name=\"\"\n");
            else Add("winhttp.dll", "proxy");
        }
        return (name, BepInExSetup.Sha256(zip));
    }

    public Manager Manager(HttpMessageHandler? handler = null) => new Manager(Paths, handler, FakeBepInEx);

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}

public class InstallTests
{
    [Fact]
    public void Installs_are_found_under_a_download_location_or_named_directly()
    {
        using var box = new Sandbox();
        var a = box.Install("aaa", "b4509");
        var b = box.Install("bbb", "v0.15.0", native: false);
        var found = YargInstalls.Under(Path.Combine(box.Root, "YARC")).ToList();
        Assert.Equal(new[] { a.Folder, b.Folder }, found.Select(i => i.Folder));
        Assert.Equal("Nightly b4509", found[0].Label);
        Assert.Equal("Stable v0.15.0", found[1].Label);
        Assert.Equal(GameKind.Windows, found[1].Kind);
        Assert.Equal("aaa", found[0].Id);
        Assert.Single(YargInstalls.Under(a.Folder));
        Assert.Single(YargInstalls.Under(Path.GetDirectoryName(a.Folder)!));
    }

    [Fact]
    public void The_launchers_download_location_is_read_from_its_settings()
    {
        using var box = new Sandbox();
        Directory.CreateDirectory(box.Root);
        string file = Path.Combine(box.Root, "settings.json");
        File.WriteAllText(file, "{\n  \"onboardingCompleted\": true,\n  \"downloadLocation\": \"/games/YARC\",\n  \"activeProfiles\": []\n}");
        Assert.Equal("/games/YARC", YargInstalls.DownloadLocation(file));
        File.WriteAllText(file, "{\"download_location\": \"/old/YARC\"}");
        Assert.Equal("/old/YARC", YargInstalls.DownloadLocation(file));
        File.WriteAllText(file, "not json");
        Assert.Null(YargInstalls.DownloadLocation(file));
    }
}

public class KeeperTests
{
    [Fact]
    public async Task After_a_YARG_update_BepInEx_the_saved_plugins_and_settings_and_the_kept_plugins_come_back()
    {
        using var box = new Sandbox();
        using var manager = box.Manager();
        var install = box.Install();
        manager.Store.Keep(box.PluginFolder("YargSongBrowser", Path.Combine(box.Root, "release"), "SharpCompress.dll"));
        manager.Watched.Add(install);

        await manager.Keeper.CheckAsync(manager.Watched.Installs());
        Assert.True(manager.Keeper.AllInstalled(install));
        Assert.Contains("executable_name=\"YARG.x86_64\"", File.ReadAllText(Path.Combine(install.Folder, "run_bepinex.sh")));

        // Another plugin and a setting appear; the next check saves them.
        string other = Path.Combine(install.Folder, "BepInEx", "plugins", "SomeoneElses");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "SomeoneElses.dll"), "x");
        Directory.CreateDirectory(Path.Combine(install.Folder, "BepInEx", "config"));
        File.WriteAllText(Path.Combine(install.Folder, "BepInEx", "config", "song.cfg"), "Parts=drums");
        await manager.Keeper.CheckAsync(manager.Watched.Installs());

        // The launcher replaces the folder.
        Directory.Delete(install.Folder, true);
        box.Install(tag: "b4510");
        await manager.Keeper.CheckAsync(manager.Watched.Installs());
        Assert.True(manager.Keeper.AllInstalled(install));
        Assert.True(File.Exists(Path.Combine(other, "SomeoneElses.dll")));
        Assert.Equal("Parts=drums", File.ReadAllText(Path.Combine(install.Folder, "BepInEx", "config", "song.cfg")));
        Assert.Contains(File.ReadAllLines(box.Paths.Log), l => l.Contains("Restored the plugins and settings saved from Nightly b4510"));
    }

    [Fact]
    public void A_newer_plugin_version_removes_the_files_it_dropped_but_not_files_copied_by_hand()
    {
        using var box = new Sandbox();
        string dest = Path.Combine(box.Root, "plugin");
        string v1 = box.PluginFolder("P", Path.Combine(box.Root, "v1"), "Old.dll");
        Keeper.CopyPlugin(v1, dest);
        File.WriteAllText(Path.Combine(dest, "ByHand.dll"), "mine");
        string v2 = box.PluginFolder("P", Path.Combine(box.Root, "v2"), "New.dll");
        Keeper.CopyPlugin(v2, dest);
        Assert.Equal(new[] { "ByHand.dll", "New.dll", "P.dll" }, Directory.GetFiles(dest, "*.dll").Select(Path.GetFileName).OrderBy(x => x));
    }

    [Fact]
    public async Task Removing_a_plugin_takes_it_out_of_the_install_and_its_saved_copy()
    {
        using var box = new Sandbox();
        using var manager = box.Manager();
        var install = box.Install();
        manager.Store.Keep(box.PluginFolder("P", Path.Combine(box.Root, "release")));
        await manager.Keeper.InstallAsync(install);
        manager.Keeper.Snapshot(install);
        manager.Keeper.Remove(install, "P");
        Assert.False(Directory.Exists(Path.Combine(install.Folder, "BepInEx", "plugins", "P")));
        Assert.False(Directory.Exists(Path.Combine(manager.Keeper.SnapshotOf(install), "plugins", "P")));
    }

    [Fact]
    public void Changes_under_BepInEx_dont_count_as_the_launcher_updating()
    {
        Assert.False(Watcher.Counts("/x/YARG Installs/n1/installation/BepInEx/LogOutput.log"));
        Assert.False(Watcher.Counts(@"C:\YARC\YARG Installs\n1\installation\BepInEx\config\a.cfg"));
        Assert.True(Watcher.Counts("/x/YARG Installs/n1/tag.txt"));
        Assert.True(Watcher.Counts(null));
    }
}

public class AdoptTests
{
    [Fact]
    public void Known_plugins_installed_by_hand_or_an_older_installer_are_taken_over()
    {
        using var box = new Sandbox();
        var install = box.Install();
        string plugins = Path.Combine(install.Folder, "BepInEx", "plugins");
        box.PluginFolder("YargSongBrowser", plugins, "SharpCompress.dll");
        box.PluginFolder("SomeoneElses", plugins);
        // The manager looks for installs in the launcher's folders: point it at this one.
        using var manager = box.Manager();
        manager.Watched.Add(install);

        var adopted = manager.AdoptInstalledPlugins();
        var kept = Assert.Single(adopted);
        Assert.Equal("YargSongBrowser", kept.Folder);
        Assert.Equal("YARG Song Browser", kept.Name);
        Assert.Equal("choose Song Browser in the main menu.", kept.Usage);
        Assert.Equal(new[] { "SharpCompress.dll", "YargSongBrowser.dll" }, kept.Files);
        Assert.Null(manager.Store.Get("SomeoneElses")); // unknown plugins are left to the saved copies
        Assert.Empty(manager.AdoptInstalledPlugins());   // once kept, not again
        Assert.Equal(new[] { "SomeoneElses", "YargSongBrowser" }, PluginStore.InstalledIn(install).Select(p => p.Folder));
    }

    [Fact]
    public void The_first_song_browser_installers_setup_is_copied_once()
    {
        using var box = new Sandbox();
        var install = box.Install();
        string old = Path.Combine(Path.GetDirectoryName(box.Paths.DataDir)!, "YargSongBrowser");
        box.PluginFolder("plugin", Path.Combine(old, "installer"));
        File.Move(Path.Combine(old, "installer", "plugin", "plugin.dll"), Path.Combine(old, "installer", "plugin", "YargSongBrowser.dll"));
        Directory.CreateDirectory(Path.Combine(old, "snapshots", "n1", "config"));
        File.WriteAllText(Path.Combine(old, "snapshots", "n1", "config", "a.cfg"), "x");
        File.WriteAllText(Path.Combine(old, "auto-reinstall.txt"), install.Folder + "\n");
        using var manager = box.Manager();

        manager.CopyOldInstallerData();
        Assert.Equal("YARG Song Browser", manager.Store.Get("YargSongBrowser")!.Name);
        Assert.True(File.Exists(Path.Combine(box.Paths.Snapshots, "n1", "config", "a.cfg")));
        Assert.True(manager.Watched.Contains(install));
        Assert.True(Directory.Exists(old)); // left for its own shortcuts
    }
}

public class StoreTests
{
    [Fact]
    public void A_release_zip_in_the_installers_layout_is_kept_with_its_name_and_version()
    {
        using var box = new Sandbox();
        var store = new PluginStore(box.Paths);
        string release = Path.Combine(box.Root, "zip", "YargSongBrowser-1.2.1");
        box.PluginFolder("YargSongBrowser", Path.Combine(release, "plugins"), "SharpCompress.dll");
        File.WriteAllText(Path.Combine(release, "install.sh"), "#!/bin/sh");
        string zip = Path.Combine(box.Root, "YargSongBrowser-1.2.1.zip");
        ZipFile.CreateFromDirectory(Path.Combine(box.Root, "zip"), zip);

        var kept = store.KeepFromZip(zip);
        Assert.Equal("YargSongBrowser", Assert.Single(kept).Folder);
        var plugin = store.Get("YargSongBrowser")!;
        Assert.Equal("YargSongBrowser (display)", plugin.Name);
        Assert.Equal(new[] { "SharpCompress.dll", "YargSongBrowser.dll" }, plugin.Files);
        Assert.Equal(typeof(Sandbox).Assembly.GetName().Version, plugin.Version);
    }

    [Fact]
    public void A_zip_without_a_plugin_is_refused()
    {
        using var box = new Sandbox();
        Directory.CreateDirectory(Path.Combine(box.Root, "zip"));
        File.WriteAllText(Path.Combine(box.Root, "zip", "readme.txt"), "hi");
        string zip = Path.Combine(box.Root, "empty.zip");
        ZipFile.CreateFromDirectory(Path.Combine(box.Root, "zip"), zip);
        Assert.Throws<ManagerException>(() => new PluginStore(box.Paths).KeepFromZip(zip));
    }
}

public class UpdateTests
{
    private static readonly CatalogEntry Browser = CatalogEntry.BuiltIn().Single(e => e.Folder == "YargSongBrowser");

    [Fact]
    public void The_built_in_catalog_lists_both_plugins()
    {
        Assert.Equal(new[] { "YargSongBrowser", "YargOnscreenKeyboard" }, CatalogEntry.BuiltIn().Select(e => e.Folder));
    }

    [Theory]
    [InlineData("v1.2.1", "1.2.1.0")]
    [InlineData("YargSongBrowser-1.2.1.zip", "1.2.1.0")]
    [InlineData("Browser 1.10", "1.10.0.0")]
    public void Versions_are_read_from_tags_and_file_names(string text, string expected) =>
        Assert.Equal(Version.Parse(expected), Versions.FromTag(text));

    [Fact]
    public void Versions_compare_ignoring_missing_parts()
    {
        Assert.Equal(0, Versions.Compare(new Version(1, 2), new Version(1, 2, 0, 0)));
        Assert.True(Versions.Compare(new Version(1, 2, 1), new Version(1, 2, 0, 9)) > 0);
        Assert.Equal("1.2.1", Versions.Short(new Version(1, 2, 1, 0)));
    }

    [Fact]
    public void A_release_is_read_from_GitHubs_answer()
    {
        var release = Updater.ParseRelease(Browser, File.ReadAllText(Path.Combine("fixtures", "release-browser.synthetic.json")));
        Assert.Equal("v1.2.1", release.Tag);
        Assert.Equal(new Version(1, 2, 1, 0), release.Version);
        Assert.Equal("YargSongBrowser-1.2.1.zip", release.AssetName);
        Assert.StartsWith("https://api.github.com/repos/", release.AssetUrl);
    }

    /// <summary>GitHub's API and file downloads, answered from memory.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public byte[] Zip = Array.Empty<byte>();
        public readonly List<string> Asked = new();
        public HttpStatusCode Latest = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string url = request.RequestUri!.ToString();
            lock (Asked) Asked.Add(url);
            if (url.EndsWith("/releases/latest"))
                return Task.FromResult(new HttpResponseMessage(Latest)
                {
                    Content = new StringContent(File.ReadAllText(Path.Combine("fixtures", "release-browser.synthetic.json")), Encoding.UTF8, "application/json"),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) });
        }
    }

    [Fact]
    public async Task An_update_is_downloaded_kept_and_installed_into_every_kept_install()
    {
        using var box = new Sandbox();
        var github = new FakeGitHub();
        using var manager = box.Manager(github);
        var install = box.Install();
        manager.Watched.Add(install);
        // Kept now: a "0.0.0" build; the release says 1.2.1 (by its file name).
        string old = Path.Combine(box.Root, "old", "YargSongBrowser");
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "YargSongBrowser.dll"), "not .NET");
        manager.Store.Keep(old);
        await manager.Keeper.InstallAsync(install);

        string release = Path.Combine(box.Root, "zip", "YargSongBrowser-1.2.1");
        box.PluginFolder("YargSongBrowser", Path.Combine(release, "plugins"), "New.dll");
        string zip = Path.Combine(box.Root, "release.zip");
        ZipFile.CreateFromDirectory(Path.Combine(box.Root, "zip"), zip);
        github.Zip = File.ReadAllBytes(zip);

        var statuses = await manager.Updater.CheckAsync();
        Assert.True(Assert.Single(statuses).UpdateAvailable);
        var done = await manager.UpdateAllAsync(statuses);
        Assert.Equal(new[] { "YARG Song Browser v1.2.1" }, done);
        Assert.True(File.Exists(Path.Combine(install.Folder, "BepInEx", "plugins", "YargSongBrowser", "New.dll")));
        Assert.Contains(github.Asked, u => u.StartsWith("https://api.github.com/repos/Crono141/yarg-rhythmverse-browser/releases/assets/"));
    }

    [Fact]
    public async Task A_private_or_unreleased_plugin_says_so()
    {
        using var box = new Sandbox();
        using var manager = box.Manager(new FakeGitHub { Latest = HttpStatusCode.NotFound });
        var status = Assert.Single(await manager.Updater.CheckAsync(all: true), s => s.Plugin.Folder == "YargSongBrowser");
        Assert.False(status.UpdateAvailable);
        Assert.Contains("private", status.Error);
    }
}

public class AutostartTests
{
    [Fact]
    public void The_linux_service_runs_watch_from_the_published_executable()
    {
        string unit = Autostart.LinuxUnitText("/home/p/Apps/YARG Plugin Manager/YargPluginManager");
        Assert.Contains("ExecStart=\"/home/p/Apps/YARG Plugin Manager/YargPluginManager\" watch", unit);
        Assert.Contains("WantedBy=default.target", unit);
    }
}
