using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace YargPluginManager;

/// <summary>A mod the manager knows out of the box: its name, how-to, and where updates come from.</summary>
public sealed class CatalogEntry
{
    [JsonPropertyName("folder")] public string Folder { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    /// <summary>owner/name on GitHub.</summary>
    [JsonPropertyName("repo")] public string Repo { get; set; } = "";
    /// <summary>A regex for the release file: a zip with plugins/&lt;folder&gt;/ inside, or the plugin's DLL.</summary>
    [JsonPropertyName("asset")] public string Asset { get; set; } = "";
    /// <summary>One line on how to use it, as the plugin's release zip has it in usage.txt.</summary>
    [JsonPropertyName("usage")] public string Usage { get; set; } = "";

    public ModSource Source => new ModSource { Type = ModSource.GitHub, Repo = Repo, Asset = Asset };

    public static IReadOnlyList<CatalogEntry> BuiltIn()
    {
        using var stream = typeof(CatalogEntry).Assembly.GetManifestResourceStream("YargPluginManager.catalog.json")
                           ?? throw new InvalidOperationException("catalog.json isn't built in.");
        return JsonSerializer.Deserialize<List<CatalogEntry>>(stream) ?? new List<CatalogEntry>();
    }

    public static CatalogEntry? Find(string folder) => BuiltIn().FirstOrDefault(e => e.Folder == folder);
}

/// <summary>
/// Where a mod's updates come from, kept in source.json in its library folder (GearLever-style: editable per mod).
/// GitHub: the newest release of a repo, and which of its files is the mod. Direct link: a URL to the zip or DLL;
/// it has no version, so a change is spotted by the server's ETag or Last-Modified.
/// </summary>
public sealed class ModSource
{
    public const string None = "none", GitHub = "github", Url = "url";
    public const string FileName = "source.json";

    [JsonPropertyName("type")] public string Type { get; set; } = None;
    /// <summary>GitHub: owner/name (a github.com URL is accepted too).</summary>
    [JsonPropertyName("repo")] public string Repo { get; set; } = "";
    /// <summary>GitHub: a regex for the release file; empty takes the first zip or DLL.</summary>
    [JsonPropertyName("asset")] public string Asset { get; set; } = "";
    /// <summary>Direct link: the file's URL.</summary>
    [JsonPropertyName("url")] public string Link { get; set; } = "";
    /// <summary>What was downloaded last: the release tag (GitHub) or the server's ETag / Last-Modified (direct link).</summary>
    [JsonPropertyName("installed")] public string Installed { get; set; } = "";

    [JsonIgnore] public bool IsSet => Type == GitHub ? NormalizedRepo.Length > 0 : Type == Url && Link.StartsWith("http", StringComparison.OrdinalIgnoreCase);

    /// <summary>"https://github.com/owner/name(.git)(/...)" or "owner/name" as "owner/name".</summary>
    [JsonIgnore]
    public string NormalizedRepo
    {
        get
        {
            var m = Regex.Match(Repo.Trim(), @"^(?:https?://github\.com/)?([\w.-]+)/([\w.-]+?)(?:\.git)?(?:/.*)?$", RegexOptions.IgnoreCase);
            return m.Success ? $"{m.Groups[1].Value}/{m.Groups[2].Value}" : "";
        }
    }

    [JsonIgnore]
    public string Describe => Type switch
    {
        GitHub when IsSet => $"GitHub: {NormalizedRepo}" + (Asset.Length > 0 ? $"  (file: {Asset})" : ""),
        Url when IsSet => "Direct link: " + Link,
        _ => "No update source",
    };

    public static ModSource Load(string modFolder)
    {
        string file = Path.Combine(modFolder, FileName);
        try
        {
            if (File.Exists(file)) return JsonSerializer.Deserialize<ModSource>(File.ReadAllText(file)) ?? new ModSource();
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        return CatalogEntry.Find(Path.GetFileName(modFolder))?.Source ?? new ModSource();
    }

    public void Save(string modFolder) =>
        File.WriteAllText(Path.Combine(modFolder, FileName), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}

/// <summary>What a source offers now: a release tag or the server's ETag / Last-Modified, and the file.</summary>
public sealed record Resolved(string Stamp, Version? Version, string DownloadUrl, string FileName, string PageUrl);

/// <summary>A mod compared with its source.</summary>
public sealed record UpdateCheck(string Folder, bool Available, string Latest, string? Error, string? DownloadUrl, string? FileName, string? PageUrl)
{
    /// <summary>The tag or server stamp to record once downloaded.</summary>
    public string Stamp { get; init; } = "";

    public static UpdateCheck Failed(string folder, string error) => new(folder, false, "", error, null, null, null);
}

/// <summary>The manager's settings, in plugin-manager.json in the data folder.</summary>
public sealed class ManagerSettings
{
    /// <summary>Look for mod updates when the window opens and once a day while watching.</summary>
    [JsonPropertyName("checkForUpdates")] public bool CheckForUpdates { get; set; } = true;
    /// <summary>Install updates found while watching, without asking.</summary>
    [JsonPropertyName("installUpdatesAutomatically")] public bool InstallUpdatesAutomatically { get; set; }
    /// <summary>A GitHub token, only needed for mods in private repositories.</summary>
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
/// Checks mods against their sources and downloads updates into the library. Only when the player asks, or once a day
/// while watching. Private GitHub repositories need a token (settings); public ones don't.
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

    /// <summary>What a source offers now: its newest file, without comparing it with anything.</summary>
    public async Task<Resolved> ResolveAsync(ModSource source, CancellationToken cancel = default)
    {
        if (!source.IsSet) throw new ManagerException("No update source set (Edit source).");
        if (source.Type == ModSource.GitHub)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{source.NormalizedRepo}/releases/latest");
            Authorize(request);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await _http.SendAsync(request, cancel);
            string body = await response.Content.ReadAsStringAsync(cancel);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw new ManagerException(_token().Length > 0
                    ? $"{source.NormalizedRepo} has no published release."
                    : $"{source.NormalizedRepo} has no published release, or the repository is private (add a GitHub token in Settings).");
            if (!response.IsSuccessStatusCode)
                throw new ManagerException($"GitHub answered {(int) response.StatusCode} for {source.NormalizedRepo}.");
            return ParseRelease(source, body);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Head, source.Link))
        using (var response = await _http.SendAsync(request, cancel))
        {
            if (!response.IsSuccessStatusCode) throw new ManagerException($"The download link answered {(int) response.StatusCode}.");
            string stamp = Stamp(response);
            string name = Path.GetFileName(new Uri(source.Link).AbsolutePath);
            return new Resolved(stamp, Versions.FromTag(name), source.Link, name, source.Link);
        }
    }

    /// <summary>A GitHub release answer: its tag, and the first file matching the source's pattern.</summary>
    public static Resolved ParseRelease(ModSource source, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        string page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
        var pattern = new Regex(source.Asset.Length > 0 ? source.Asset : @"\.(zip|dll)$", RegexOptions.IgnoreCase);
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                if (!pattern.IsMatch(name)) continue;
                // The API URL downloads private files too (with a token); the browser URL only public ones.
                string url = asset.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                return new Resolved(tag, Versions.FromTag(name) ?? Versions.FromTag(tag), url, name, page);
            }
        }
        throw new ManagerException($"The newest release of {source.NormalizedRepo} ({tag}) has no file matching \"{pattern}\".");
    }

    /// <summary>A mod compared with its source: newer by version where both have one, else by what was downloaded last.</summary>
    public async Task<UpdateCheck> CheckAsync(KeptPlugin mod, CancellationToken cancel = default)
    {
        try { return Compare(mod, await ResolveAsync(mod.Source, cancel)); }
        catch (Exception e) when (e is ManagerException or HttpRequestException or JsonException or TaskCanceledException or UriFormatException)
        {
            return UpdateCheck.Failed(mod.Folder, e.Message);
        }
    }

    public static UpdateCheck Compare(KeptPlugin mod, Resolved latest)
    {
        var source = mod.Source;
        bool available = latest.Version != null && mod.Version is { } have && have > new Version(0, 0, 0, 0)
            ? Versions.Compare(latest.Version, have) > 0
            : latest.Stamp.Length == 0 || !string.Equals(latest.Stamp, source.Installed, StringComparison.Ordinal);
        string label = source.Type == ModSource.GitHub ? latest.Stamp
            : latest.Version is { } v ? Versions.Short(v) : latest.Stamp.Length > 0 ? "file changed" : "unknown";
        return new UpdateCheck(mod.Folder, available, label, null, latest.DownloadUrl, latest.FileName, latest.PageUrl) { Stamp = latest.Stamp };
    }

    public async Task<List<UpdateCheck>> CheckAllAsync(CancellationToken cancel = default)
    {
        var results = new List<UpdateCheck>();
        foreach (var mod in _store.All().Where(m => m.Source.IsSet)) results.Add(await CheckAsync(mod, cancel));
        return results;
    }

    private static string Stamp(HttpResponseMessage response) =>
        response.Headers.ETag?.Tag ?? response.Content.Headers.LastModified?.ToString("u") ?? "";

    /// <summary>Downloads a file a source offers into the cache.</summary>
    public async Task<string> DownloadFileAsync(ModSource source, string url, string fileName, CancellationToken cancel = default)
    {
        Directory.CreateDirectory(_paths.Cache);
        string file = Path.Combine(_paths.Cache, Path.GetFileName(fileName.Length > 0 ? fileName : "download.zip"));
        using (var request = new HttpRequestMessage(HttpMethod.Get, url))
        {
            if (source.Type == ModSource.GitHub)
            {
                Authorize(request);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            }
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode) throw new ManagerException($"Couldn't download {Path.GetFileName(file)} ({(int) response.StatusCode}).");
            await using var output = File.Create(file + ".part");
            await response.Content.CopyToAsync(output, cancel);
        }
        File.Move(file + ".part", file, overwrite: true);
        return file;
    }

    /// <summary>Downloads a checked update into the library (replacing the mod's files) and records what was installed.</summary>
    public async Task<KeptPlugin> DownloadAsync(KeptPlugin mod, UpdateCheck check, CancellationToken cancel = default)
    {
        if (check.DownloadUrl == null) throw new ManagerException(check.Error ?? "Nothing to download.");
        var source = mod.Source;
        string file = await DownloadFileAsync(source, check.DownloadUrl, check.FileName ?? "", cancel);
        var kept = _store.KeepDownload(file, mod.Folder);
        source.Installed = check.Stamp;
        source.Save(kept.Dir);
        return kept;
    }

    private void Authorize(HttpRequestMessage request)
    {
        string token = _token();
        if (token.Length > 0 && request.RequestUri?.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase) == true)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }
}
