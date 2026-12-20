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

        // Every plugin found goes into the mod list; known ones with their catalog name and source.
        var adopted = manager.AdoptInstalledPlugins();
        Assert.Equal(new[] { "SomeoneElses", "YargSongBrowser" }, adopted.Select(m => m.Folder).OrderBy(x => x));
        var kept = adopted.Single(m => m.Folder == "YargSongBrowser");
        Assert.Equal("YARG Song Browser", kept.Name);
        Assert.Equal("choose Song Browser in the main menu.", kept.Usage);
        Assert.Equal(new[] { "SharpCompress.dll", "YargSongBrowser.dll" }, kept.Files);
        Assert.Equal(ModSource.None, manager.Store.Get("SomeoneElses")!.Source.Type); // unknown: no update source until one is set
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
        Assert.Equal(new[] { "YargSongBrowser", "YargOnscreenKeyboard", "YargNetplay", "YargMidiFix" }, CatalogEntry.BuiltIn().Select(e => e.Folder));
        Assert.Equal("Crono141/yarg-rhythmverse-browser", CatalogEntry.Find("YargSongBrowser")!.Source.NormalizedRepo);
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
        var release = Updater.ParseRelease(Browser.Source, File.ReadAllText(Path.Combine("fixtures", "release-browser.synthetic.json")));
        Assert.Equal("v1.2.1", release.Stamp);
        Assert.Equal(new Version(1, 2, 1, 0), release.Version);
        Assert.Equal("YargSongBrowser-1.2.1.zip", release.FileName);
        Assert.StartsWith("https://api.github.com/repos/", release.DownloadUrl);
        // Without a pattern, the first zip or DLL.
        Assert.Equal("YargSongBrowser-1.2.1.zip", Updater.ParseRelease(new ModSource { Type = ModSource.GitHub, Repo = "a/b" },
            File.ReadAllText(Path.Combine("fixtures", "release-browser.synthetic.json"))).FileName);
    }

    [Theory]
    [InlineData("Crono141/yarg-onscreen-keyboard", "Crono141/yarg-onscreen-keyboard")]
    [InlineData("https://github.com/Johnnycyan/YargNetplay", "Johnnycyan/YargNetplay")]
    [InlineData("https://github.com/Johnnycyan/YargNetplay.git", "Johnnycyan/YargNetplay")]
    [InlineData("https://github.com/Johnnycyan/YargNetplay/releases", "Johnnycyan/YargNetplay")]
    [InlineData("not a repo", "")]
    public void GitHub_repos_are_accepted_as_owner_name_or_their_page_address(string typed, string repo) =>
        Assert.Equal(repo, new ModSource { Type = ModSource.GitHub, Repo = typed }.NormalizedRepo);

    /// <summary>GitHub's API, file downloads and a plain web server, answered from memory.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public byte[] Zip = Array.Empty<byte>();
        public readonly List<string> Asked = new();
        public HttpStatusCode Latest = HttpStatusCode.OK;
        public string Release = File.ReadAllText(Path.Combine("fixtures", "release-browser.synthetic.json"));
        public string ETag = "\"v1\"";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string url = request.RequestUri!.ToString();
            lock (Asked) Asked.Add(request.Method + " " + url);
            if (url.EndsWith("/releases/latest"))
                return Task.FromResult(new HttpResponseMessage(Latest) { Content = new StringContent(Release, Encoding.UTF8, "application/json") });
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) };
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(ETag);
            return Task.FromResult(response);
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
        await manager.Keeper.ApplyAsync(install, new[] { "YargSongBrowser" });

        string release = Path.Combine(box.Root, "zip", "YargSongBrowser-1.2.1");
        box.PluginFolder("YargSongBrowser", Path.Combine(release, "plugins"), "New.dll");
        string zip = Path.Combine(box.Root, "release.zip");
        ZipFile.CreateFromDirectory(Path.Combine(box.Root, "zip"), zip);
        github.Zip = File.ReadAllBytes(zip);

        var checks = await manager.Updater.CheckAllAsync();
        Assert.True(Assert.Single(checks).Available);
        var done = await manager.UpdateAllAsync(checks);
        Assert.Equal(new[] { "YargSongBrowser (display) v1.2.1" }, done); // the name from the new release
        Assert.True(File.Exists(Path.Combine(install.Folder, "BepInEx", "plugins", "YargSongBrowser", "New.dll")));
        Assert.Contains(github.Asked, u => u.StartsWith("GET https://api.github.com/repos/Crono141/yarg-rhythmverse-browser/releases/assets/"));
        Assert.Equal("v1.2.1", manager.Store.Get("YargSongBrowser")!.Source.Installed);
    }

    [Fact]
    public async Task A_private_or_unreleased_plugin_says_so()
    {
        using var box = new Sandbox();
        using var manager = box.Manager(new FakeGitHub { Latest = HttpStatusCode.NotFound });
        string dir = Path.Combine(box.Root, "m", "YargSongBrowser");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "YargSongBrowser.dll"), "x");
        manager.Store.Keep(dir);
        var check = Assert.Single(await manager.Updater.CheckAllAsync());
        Assert.False(check.Available);
        Assert.Contains("private", check.Error);
    }
}

public class ModListTests
{
    [Fact]
    public async Task Apply_puts_ticked_mods_in_takes_unticked_library_mods_out_and_leaves_unknown_ones()
    {
        using var box = new Sandbox();
        using var manager = box.Manager();
        var install = box.Install();
        string release = Path.Combine(box.Root, "release");
        manager.Store.Keep(box.PluginFolder("A", release));
        manager.Store.Keep(box.PluginFolder("B", release));
        string plugins = Path.Combine(install.Folder, "BepInEx", "plugins");

        await manager.Keeper.ApplyAsync(install, new[] { "A", "B" });
        Assert.True(BepInExSetup.IsInstalled(install));
        box.PluginFolder("NotManaged", plugins);
        await manager.Keeper.ApplyAsync(install, new[] { "A" });
        Assert.True(Directory.Exists(Path.Combine(plugins, "A")));
        Assert.False(Directory.Exists(Path.Combine(plugins, "B")));
        Assert.True(Directory.Exists(Path.Combine(plugins, "NotManaged")));
        Assert.Equal(new[] { "A" }, manager.Selections.For(install, manager.Store));
        Assert.False(Directory.Exists(Path.Combine(manager.Keeper.SnapshotOf(install), "plugins", "B"))); // saved after applying
    }

    [Fact]
    public async Task A_new_nightly_starts_with_the_last_nightlys_mods_and_a_stable_with_its_own()
    {
        using var box = new Sandbox();
        using var manager = box.Manager();
        string release = Path.Combine(box.Root, "release");
        manager.Store.Keep(box.PluginFolder("A", release));
        manager.Store.Keep(box.PluginFolder("B", release));
        var nightly = box.Install("n1", "b4509");
        await manager.Keeper.ApplyAsync(nightly, new[] { "A", "B" });

        var newer = box.Install("n2", "b4512");
        Assert.Equal(new[] { "A", "B" }, manager.Selections.For(newer, manager.Store).OrderBy(x => x));
        var stable = box.Install("s1", "v0.15.0");
        Assert.Empty(manager.Selections.For(stable, manager.Store)); // nothing installed there, no stable choice saved
        box.PluginFolder("B", Path.Combine(stable.Folder, "BepInEx", "plugins"));
        Assert.Equal(new[] { "B" }, manager.Selections.For(stable, manager.Store)); // what it has now
    }

    [Fact]
    public async Task Removing_a_mod_takes_it_out_of_every_YARG_and_every_choice()
    {
        using var box = new Sandbox();
        using var manager = box.Manager();
        var install = box.Install();
        manager.Store.Keep(box.PluginFolder("A", Path.Combine(box.Root, "release")));
        await manager.Keeper.ApplyAsync(install, new[] { "A" });
        manager.RemoveMod("A");
        Assert.Null(manager.Store.Get("A"));
        Assert.False(Directory.Exists(Path.Combine(install.Folder, "BepInEx", "plugins", "A")));
        Assert.Empty(manager.Selections.For(install, manager.Store));
    }

    [Fact]
    public void A_mods_source_survives_its_files_being_replaced()
    {
        using var box = new Sandbox();
        var store = new PluginStore(box.Paths);
        var mod = store.Keep(box.PluginFolder("A", Path.Combine(box.Root, "v1")));
        new ModSource { Type = ModSource.Url, Link = "https://example.org/A.zip", Installed = "\"x\"" }.Save(mod.Dir);
        var replaced = store.Keep(box.PluginFolder("A", Path.Combine(box.Root, "v2"), "New.dll"));
        Assert.Equal(ModSource.Url, replaced.Source.Type);
        Assert.Contains("New.dll", replaced.Files);
        Assert.Equal(ModSource.GitHub, store.Keep(box.PluginFolder("YargSongBrowser", Path.Combine(box.Root, "v3"))).Source.Type); // the catalog's
    }
}

public class SourceTests
{
    private sealed class Server : HttpMessageHandler
    {
        public byte[] File_ = Encoding.ASCII.GetBytes("MZ fake dll");
        public string ETag = "\"one\"";
        public string Release = "";
        public readonly List<string> Asked = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            lock (Asked) Asked.Add(request.Method + " " + request.RequestUri);
            if (request.RequestUri!.AbsolutePath.EndsWith("/releases/latest"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Release) });
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(request.Method == HttpMethod.Head ? Array.Empty<byte>() : File_) };
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(ETag);
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task A_direct_link_counts_as_updated_when_the_servers_file_changes()
    {
        using var box = new Sandbox();
        var server = new Server();
        using var manager = box.Manager(server);
        var added = Assert.Single(await manager.AddFromSourceAsync(new ModSource { Type = ModSource.Url, Link = "https://mods.example.org/files/CoolMod.dll" }));
        Assert.Equal("CoolMod", added.Folder);
        Assert.Equal(new[] { "CoolMod.dll" }, added.Files);
        Assert.Equal("\"one\"", added.Source.Installed);

        Assert.False((await manager.Updater.CheckAsync(added)).Available);
        server.ETag = "\"two\"";
        var check = await manager.Updater.CheckAsync(added);
        Assert.True(check.Available);
        await manager.UpdateModAsync(added, check);
        Assert.Equal("\"two\"", manager.Store.Get("CoolMod")!.Source.Installed);
        Assert.Contains(server.Asked, a => a.StartsWith("HEAD https://mods.example.org/"));
    }

    [Fact]
    public async Task A_GitHub_release_DLL_becomes_its_own_folder_named_without_the_channel()
    {
        using var box = new Sandbox();
        var server = new Server
        {
            Release = """
                {"tag_name":"v2.0.0","html_url":"https://github.com/someone/Netplayish/releases/tag/v2.0.0","assets":[
                 {"name":"Netplayish-Stable.dll","url":"https://api.github.com/repos/someone/Netplayish/releases/assets/1"},
                 {"name":"Netplayish-Nightly.dll","url":"https://api.github.com/repos/someone/Netplayish/releases/assets/2"}]}
                """,
        };
        using var manager = box.Manager(server);
        var added = Assert.Single(await manager.AddFromSourceAsync(new ModSource
        {
            Type = ModSource.GitHub, Repo = "https://github.com/someone/Netplayish", Asset = "Nightly\\.dll$",
        }));
        Assert.Equal("Netplayish", added.Folder);
        Assert.Equal(new[] { "Netplayish.dll" }, added.Files);
        Assert.Equal("someone/Netplayish", added.Source.Repo);
        Assert.Equal("v2.0.0", added.Source.Installed);
        Assert.Contains(server.Asked, a => a == "GET https://api.github.com/repos/someone/Netplayish/releases/assets/2");
        Assert.False((await manager.Updater.CheckAsync(added)).Available); // same tag, and the DLL has no version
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
