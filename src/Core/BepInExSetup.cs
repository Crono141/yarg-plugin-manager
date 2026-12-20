using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace YargPluginManager;

/// <summary>
/// BepInEx 5, the mod loader every YARG plugin needs: pinned to the version the plugins are tested with, downloaded
/// once into the cache and checked against its published SHA-256 (the same pin as the installers).
/// </summary>
public sealed class BepInExSetup
{
    public const string Version = "5.4.23.6";
    private const string BaseUrl = "https://github.com/BepInEx/BepInEx/releases/download/v" + Version + "/";
    public const string LinuxZip = "BepInEx_linux_x64_" + Version + ".zip";
    public const string LinuxSha256 = "f8ac87a97fb1ef85451c04ace1fddb7dd7eb0b079c179b989d6bc462c98bd365";
    public const string WindowsZip = "BepInEx_win_x64_" + Version + ".zip";
    public const string WindowsSha256 = "6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755";

    private readonly DataPaths _paths;
    private readonly HttpClient _http;
    private readonly Func<bool, (string Name, string Sha256)> _pin;

    /// <param name="pin">For tests: the zip name and SHA-256 to use for Linux (true) or Windows (false).</param>
    public BepInExSetup(DataPaths paths, HttpClient http, Func<bool, (string Name, string Sha256)>? pin = null)
    {
        _paths = paths;
        _http = http;
        _pin = pin ?? (linux => linux ? (LinuxZip, LinuxSha256) : (WindowsZip, WindowsSha256));
    }

    /// <summary>BepInEx's loader and its entry point for the platform: run_bepinex.sh (Linux) or winhttp.dll (Windows, Wine).</summary>
    public static bool IsInstalled(YargInstall install) =>
        File.Exists(Path.Combine(install.Folder, "BepInEx", "core", "BepInEx.Preloader.dll")) && install.Kind switch
        {
            GameKind.Native => File.Exists(Path.Combine(install.Folder, "run_bepinex.sh")),
            GameKind.Windows => File.Exists(Path.Combine(install.Folder, "winhttp.dll")),
            _ => false,
        };

    public async Task InstallAsync(YargInstall install, CancellationToken cancel = default)
    {
        bool native = install.Kind == GameKind.Native;
        var (name, sha) = _pin(native);
        string zip = await GetZipAsync(name, sha, cancel);
        ZipFile.ExtractToDirectory(zip, install.Folder, overwriteFiles: true);
        if (native) SetExecutable(install);
    }

    /// <summary>Points run_bepinex.sh (which starts the game with BepInEx loaded) at YARG, and marks both executable.</summary>
    public static void SetExecutable(YargInstall install)
    {
        string script = Path.Combine(install.Folder, "run_bepinex.sh");
        if (!File.Exists(script)) return;
        string text = File.ReadAllText(script);
        text = Regex.Replace(text, "^executable_name=.*$", $"executable_name=\"{install.NativeExe}\"", RegexOptions.Multiline);
        File.WriteAllText(script, text);
        if (!OperatingSystem.IsWindows())
        {
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead |
                       UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
            File.SetUnixFileMode(script, mode);
            string exe = Path.Combine(install.Folder, install.NativeExe);
            if (File.Exists(exe)) File.SetUnixFileMode(exe, File.GetUnixFileMode(exe) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
    }

    /// <summary>The pinned zip from the cache, downloaded first if it's missing or doesn't match its checksum.</summary>
    public async Task<string> GetZipAsync(string name, string sha256, CancellationToken cancel)
    {
        Directory.CreateDirectory(_paths.Cache);
        string file = Path.Combine(_paths.Cache, name);
        if (File.Exists(file) && Sha256(file) == sha256) return file;

        string part = file + ".part";
        using (var response = await _http.GetAsync(BaseUrl + name, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            if (!response.IsSuccessStatusCode)
                throw new ManagerException($"Couldn't download BepInEx (GitHub answered {(int) response.StatusCode}).");
            await using var output = File.Create(part);
            await response.Content.CopyToAsync(output, cancel);
        }
        if (Sha256(part) != sha256)
        {
            File.Delete(part);
            throw new ManagerException("The BepInEx download didn't match its published checksum, so it wasn't installed. Try again later.");
        }
        File.Move(part, file, overwrite: true);
        return file;
    }

    public static string Sha256(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

/// <summary>Something the player should be told, in plain words.</summary>
public sealed class ManagerException : Exception
{
    public ManagerException(string message, Exception? inner = null) : base(message, inner) { }
}
