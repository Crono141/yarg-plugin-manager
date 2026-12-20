using System.Runtime.CompilerServices;

namespace YargPluginManager.Tests;

/// <summary>
/// Points HOME, XDG_DATA_HOME and XDG_CONFIG_HOME at an empty temporary folder before any test runs, so the manager's
/// search for YARC Launcher installs (YargInstalls.Find) sees only the sandbox's installs and never the real ones on the
/// machine running the tests (a real install with plugins in it would otherwise show up in the results).
/// </summary>
internal static class IsolatedHome
{
    [ModuleInitializer]
    internal static void Init()
    {
        string home = Path.Combine(Path.GetTempPath(), "ypm-test-home-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("HOME", home);
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(home, ".local", "share"));
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(home, ".config"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(home, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        };
    }
}
