using System.Text.Json;

namespace YargPluginManager;

/// <summary>
/// Which mods each YARG version should have (the checkboxes), in selections.json: YARG folder → mod folders. A YARG
/// version with no saved choice gets those of another version of the same kind (nightly or stable), so a new nightly
/// from the launcher starts like the last one; else what's installed in it now.
/// </summary>
public sealed class Selections
{
    private readonly DataPaths _paths;
    private string File_ => Path.Combine(_paths.DataDir, "selections.json");

    public Selections(DataPaths paths) { _paths = paths; }

    private Dictionary<string, List<string>> Read()
    {
        try
        {
            if (File.Exists(File_))
                return JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(File_)) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        return new();
    }

    private static string Key(YargInstall install) => Path.GetFullPath(install.Folder).TrimEnd('/', '\\');

    /// <summary>nightly, stable or other, from the launcher's tag.</summary>
    public static string Channel(YargInstall install)
    {
        string tag = install.Tag;
        if (tag.Length > 1 && char.IsDigit(tag[1])) return tag[0] == 'b' ? "nightly" : tag[0] == 'v' ? "stable" : "other";
        return "other";
    }

    public bool HasSaved(YargInstall install) => Read().ContainsKey(Key(install));

    /// <summary>Every YARG version with saved choices that still exists.</summary>
    public IEnumerable<YargInstall> Installs() =>
        Read().Keys.Where(Directory.Exists).Select(k => new YargInstall(k)).Where(i => i.Kind != GameKind.None);

    /// <summary>The mods this YARG should have: saved, else inherited from the same kind of YARG, else what it has now.</summary>
    public IReadOnlyCollection<string> For(YargInstall install, PluginStore store)
    {
        var all = Read();
        if (all.TryGetValue(Key(install), out var saved)) return saved;
        string channel = Channel(install);
        var sibling = all.FirstOrDefault(kv => kv.Key != Key(install) && Directory.Exists(kv.Key) && Channel(new YargInstall(kv.Key)) == channel);
        if (sibling.Value != null && channel != "other") return sibling.Value;
        var library = store.All().Select(m => m.Folder).ToHashSet();
        return PluginStore.InstalledIn(install).Select(p => p.Folder).Where(library.Contains).ToList();
    }

    public void Set(YargInstall install, IEnumerable<string> mods)
    {
        var all = Read();
        all[Key(install)] = mods.Distinct().OrderBy(m => m, StringComparer.Ordinal).ToList();
        Save(all);
    }

    /// <summary>A mod removed from the library leaves every YARG's choices.</summary>
    public void ForgetMod(string folder)
    {
        var all = Read();
        foreach (var list in all.Values) list.Remove(folder);
        Save(all);
    }

    private void Save(Dictionary<string, List<string>> all)
    {
        Directory.CreateDirectory(_paths.DataDir);
        File.WriteAllText(File_, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
    }
}
