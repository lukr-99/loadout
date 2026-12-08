using System.Text.Json;

namespace Loadout.Core.Storage;

/// <summary>
/// Writes, reads and removes the discovery files (endpoint.json). The running host publishes one when it
/// starts and removes its own when it exits. A reader skips a file whose host is gone, so a stale file
/// (left by a crash, or by a host that ran somewhere else) cannot send a caller to a dead port.
/// </summary>
public static class EndpointDiscovery
{
    /// <summary>The process names a host can have: the app today, and the app before the rename.</summary>
    public static readonly IReadOnlyList<string> HostProcessNames = ["Loadout", "StartupProfiles"];

    // The file is written a moment after the process starts. Allow for clock rounding between the two.
    private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(2);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Writes <paramref name="record"/> to every file, each through a temporary file and a move, so a reader
    /// never sees half a file. Returns the failures (one per file that could not be written).
    /// </summary>
    public static IReadOnlyList<Exception> Publish(IEnumerable<string> files, EndpointRecord record)
    {
        var json = JsonSerializer.Serialize(record, Json);
        var failures = new List<Exception>();
        foreach (var file in files)
        {
            var temp = file + ".tmp";
            try
            {
                File.WriteAllText(temp, json);
                MoveWithRetry(temp, file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(ex);
                try { File.Delete(temp); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { /* leave it */ }
            }
        }

        return failures;
    }

    // A reader that has the file open (without delete sharing) blocks the replace for a moment. Try a few
    // times before giving up; the last failure is reported.
    private static void MoveWithRetry(string temp, string file)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, file, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50 * attempt);
            }
        }
    }

    /// <summary>
    /// Deletes the files that name process <paramref name="pid"/>. A file another host wrote since (or a
    /// file that cannot be read) is left alone.
    /// </summary>
    public static void Withdraw(IEnumerable<string> files, int pid)
    {
        foreach (var file in files)
        {
            try
            {
                if (TryRead(file) is { } record && record.Pid == pid) File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: readers skip a file whose process is gone anyway.
            }
        }
    }

    /// <summary>
    /// The URLs a running host may have, from the files in order (best first), each listed once. A file is
    /// skipped when its process is gone, is not a Loadout host, or started after the file was written
    /// (the process id was reused). A file without a pid cannot be checked and is kept; the caller still
    /// asks /api/health before it trusts the URL.
    /// </summary>
    /// <param name="files">The discovery files, best first (the new path before the deprecated one).</param>
    /// <param name="findProcess">Looks up a live process by id; null when there is none.</param>
    public static IReadOnlyList<string> ReadUrls(IEnumerable<string> files, Func<int, RunningProcess?> findProcess)
    {
        var urls = new List<string>();
        foreach (var file in files)
        {
            if (TryRead(file) is not { } record) continue;
            if (record.Pid != 0 && !IsLive(record, findProcess(record.Pid))) continue;
            if (!urls.Contains(record.Url)) urls.Add(record.Url);
        }

        return urls;
    }

    /// <summary>Whether <paramref name="process"/> is the host that wrote <paramref name="record"/>.</summary>
    public static bool IsLive(EndpointRecord record, RunningProcess? process)
    {
        if (process is null) return false;
        if (!HostProcessNames.Contains(process.Name, StringComparer.OrdinalIgnoreCase)) return false;
        // A file without a start time cannot be checked further: the name has to do.
        return record.StartedAt == default || process.StartedAt <= record.StartedAt + StartTolerance;
    }

    /// <summary>Reads one discovery file; null when it is missing, unreadable, half-written or has no URL.</summary>
    public static EndpointRecord? TryRead(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String ||
                url.GetString() is not { Length: > 0 } text) return null;

            var pid = root.TryGetProperty("pid", out var p) && p.TryGetInt32(out var id) ? id : 0;
            var port = root.TryGetProperty("port", out var po) && po.TryGetInt32(out var n) ? n : 0;
            var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var startedAt = root.TryGetProperty("startedAt", out var s) && s.ValueKind == JsonValueKind.String &&
                            s.TryGetDateTimeOffset(out var at) ? at : default;
            return new EndpointRecord(text, port, pid, version, startedAt);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }
}
