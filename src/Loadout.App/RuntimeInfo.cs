using System.Diagnostics;
using System.IO;
using Loadout.Core.Storage;

namespace Loadout.App;

/// <summary>
/// Publishes the discovery file (endpoint.json) so agents and the tray can find the running instance's
/// URL without guessing the port. It is written to the data folder and, while the old
/// %APPDATA%\StartupProfiles folder exists, to that one too (deprecated, so older agents keep working).
/// Best-effort: failures never take down the host, but they are logged to error.log.
/// </summary>
internal static class RuntimeInfo
{
    private static readonly int OwnPid = Environment.ProcessId;

    public static void Write(int port)
    {
        var record = EndpointRecord.ForLoopback(port, OwnPid,
            typeof(RuntimeInfo).Assembly.GetName().Version?.ToString(), DateTimeOffset.UtcNow);
        foreach (var failure in EndpointDiscovery.Publish(LoadoutPaths.EndpointFilesToWrite(), record))
            Diagnostics.CrashLog.Write("EndpointFile", failure);
    }

    /// <summary>
    /// The URLs a running host may have: the new discovery file first, then the deprecated old one, then the
    /// configured port. A file whose process is gone (or is not a Loadout host) is skipped. The last entry
    /// covers a reader that cannot see the host's file, for example one started from a packaged (MSIX) app,
    /// which sees its own private copy of %APPDATA%.
    /// </summary>
    public static IReadOnlyList<string> ReadUrls()
    {
        var urls = EndpointDiscovery.ReadUrls(LoadoutPaths.EndpointFilesToRead(), FindProcess).ToList();
        var configured = $"http://127.0.0.1:{ConfiguredPort()}";
        if (!urls.Contains(configured)) urls.Add(configured);
        return urls;
    }

    // config.json can be mid-swap while the host saves it; then the default port has to do.
    private static int ConfiguredPort()
    {
        try { return LaunchOptions.Parse([]).Port; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return LaunchOptions.DefaultPort; }
    }

    /// <summary>Removes the discovery files this process wrote; a file another host wrote since stays.</summary>
    public static void Delete() => EndpointDiscovery.Withdraw(LoadoutPaths.EndpointFilesToWrite(), OwnPid);

    private static RunningProcess? FindProcess(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            if (process.HasExited) return null;
            return RunningProcess.FromLocalStart(process.ProcessName, process.StartTime, TimeZoneInfo.Local);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
