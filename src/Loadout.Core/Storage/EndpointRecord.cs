namespace Loadout.Core.Storage;

/// <summary>
/// What the discovery file (endpoint.json) says about a running host: where its API listens, which
/// process serves it, and when that process published the file.
/// </summary>
public sealed record EndpointRecord(string Url, int Port, int Pid, string? Version, DateTimeOffset StartedAt)
{
    /// <summary>The record for a host on the loopback address at <paramref name="port"/>.</summary>
    public static EndpointRecord ForLoopback(int port, int pid, string? version, DateTimeOffset startedAt) =>
        new($"http://127.0.0.1:{port}", port, pid, version, startedAt);
}
