using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace YargPluginManager;

/// <summary>A plugin the manager knows how to update: where its releases are, and which release file is the plugin.</summary>
public sealed class CatalogEntry
{
    [JsonPropertyName("folder")] public string Folder { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    /// <summary>owner/name on GitHub.</summary>
    [JsonPropertyName("repo")] public string Repo { get; set; } = "";
    /// <summary>A regex for the release file: a zip in the installers' layout (plugins/&lt;folder&gt;/...).</summary>
    [JsonPropertyName("asset")] public string Asset { get; set; } = "";
    /// <summary>One line on how to use it, as the plugin's release zip has it in usage.txt.</summary>
    [JsonPropertyName("usage")] public string Usage { get; set; } = "";

    public static IReadOnlyList<CatalogEntry> BuiltIn()
    {
        using var stream = typeof(CatalogEntry).Assembly.GetManifestResourceStream("YargPluginManager.catalog.json")
                           ?? throw new InvalidOperationException("catalog.json isn't built in.");
        return JsonSerializer.Deserialize<List<CatalogEntry>>(stream) ?? new List<CatalogEntry>();
    }
}

/// <summary>The newest release of a plugin, as GitHub lists it.</summary>
public sealed record Release(CatalogEntry Plugin, string Tag, Version? Version, string AssetName, string AssetUrl, long Size, string PageUrl);

/// <summary>A kept plugin compared with its newest release.</summary>
public sealed record UpdateStatus(CatalogEntry Plugin, KeptPlugin? Kept, Release? Latest, string? Error)
{
    public bool UpdateAvailable => Latest?.Version is { } latest &&
                                   (Kept?.Version is not { } current || Versions.Compare(latest, current) > 0);
}

/// <summary>The manager's settings, in plugin-manager.json in the data folder.</summary>
public sealed class ManagerSettings
{
    /// <summary>Look for plugin updates on GitHub at startup and once a day while watching.</summary>
    [JsonPropertyName("checkForUpdates")] public bool CheckForUpdates { get; set; } = true;
    /// <summary>Install updates found while watching, without asking.</summary>
    [JsonPropertyName("installUpdatesAutomatically")] public bool InstallUpdatesAutomatically { get; set; }
    /// <summary>A GitHub token, only needed for plugins in private repositories.</summary>
    [JsonPropertyName("githubToken")] public string GitHubToken { get; set; } = "";
    [JsonPropertyName("lastUpdateCheck")] public DateTimeOffset? LastUpdateCheck { get; set; }

    public static ManagerSettings Load(DataPaths paths)
    {
        try
        {
            if (File.Exists(paths.Settings))
                return JsonSerializer.Deserialize<ManagerSettings>(File.ReadAllText(paths.Settings)) ?? new ManagerSettings();
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        return new ManagerSettings();
    }

    public void Save(DataPaths paths)
    {
        Directory.CreateDirectory(paths.DataDir);
        File.WriteAllText(paths.Settings, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>
/// Plugin updates from GitHub releases: the newest release's file that matches the catalog entry, downloaded into the
/// cache, kept, and copied into every kept-installed YARG. Private repositories need a token (settings); public ones
/// don't. Only asked when the player checks, or once a day while watching.
/// </summary>
public sealed class Updater
{
    private readonly DataPaths _paths;
    private readonly HttpClient _http;
    private readonly PluginStore _store;
    private readonly Func<string> _token;

    public Updater(DataPaths paths, HttpClient http, PluginStore store, Func<string> token)
    {
        _paths = paths;
        _http = http;
        _store = store;
        _token = token;
    }

    public async Task<Release> LatestAsync(CatalogEntry plugin, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{plugin.Repo}/releases/latest");
        Authorize(request);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _http.SendAsync(request, cancel);
        string body = await response.Content.ReadAsStringAsync(cancel);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new ManagerException(_token().Length > 0
                ? $"{plugin.Name} has no published release yet."
                : $"{plugin.Name} has no published release yet, or its GitHub repository is private (add a GitHub token in the settings).");
        if (!response.IsSuccessStatusCode)
            throw new ManagerException($"GitHub answered {(int) response.StatusCode} for {plugin.Name}.");
        return ParseRelease(plugin, body);
    }

    public static Release ParseRelease(CatalogEntry plugin, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        string page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
        var pattern = new Regex(plugin.Asset, RegexOptions.IgnoreCase);
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                if (!pattern.IsMatch(name)) continue;
                // The API URL downloads private files too (with a token); the browser URL only public ones.
                string url = asset.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                long size = asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
                return new Release(plugin, tag, Versions.FromTag(name) ?? Versions.FromTag(tag), name, url, size, page);
            }
        }
        throw new ManagerException($"{plugin.Name}'s newest release ({tag}) has no file the manager knows how to install.");
    }

    /// <summary>Every catalog plugin that's kept (or all of them, with <paramref name="all"/>), compared with its newest release.</summary>
    public async Task<List<UpdateStatus>> CheckAsync(bool all = false, CancellationToken cancel = default)
    {
        var results = new List<UpdateStatus>();
        foreach (var plugin in CatalogEntry.BuiltIn())
        {
            var kept = _store.Get(plugin.Folder);
            if (kept == null && !all) continue;
            try { results.Add(new UpdateStatus(plugin, kept, await LatestAsync(plugin, cancel), null)); }
            catch (Exception e) when (e is ManagerException or HttpRequestException or JsonException or TaskCanceledException)
            {
                results.Add(new UpdateStatus(plugin, kept, null, e.Message));
            }
        }
        return results;
    }

    /// <summary>Downloads a release into the cache and keeps its plugins. Returns what was kept.</summary>
    public async Task<IReadOnlyList<KeptPlugin>> DownloadAndKeepAsync(Release release, CancellationToken cancel = default)
    {
        Directory.CreateDirectory(_paths.Cache);
        string file = Path.Combine(_paths.Cache, Path.GetFileName(release.AssetName));
        using (var request = new HttpRequestMessage(HttpMethod.Get, release.AssetUrl))
        {
            Authorize(request);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode)
                throw new ManagerException($"Couldn't download {release.AssetName} (GitHub answered {(int) response.StatusCode}).");
            await using var output = File.Create(file + ".part");
            await response.Content.CopyToAsync(output, cancel);
        }
        File.Move(file + ".part", file, overwrite: true);
        return _store.KeepFromZip(file);
    }

    private void Authorize(HttpRequestMessage request)
    {
        string token = _token();
        if (token.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }
}
