namespace Loadout.Core.Storage;

/// <summary>The facts about a live process that tell whether it is the host a discovery file names.</summary>
/// <param name="Name">The process name without ".exe", for example "Loadout".</param>
/// <param name="StartedAt">When the process started.</param>
public sealed record RunningProcess(string Name, DateTimeOffset StartedAt)
{
    /// <summary>
    /// Builds the record from a local start time (what <c>Process.StartTime</c> gives). In the hour the clocks
    /// go back a local time means two instants; the earlier one is taken, so a live host is never mistaken
    /// for a reused pid.
    /// </summary>
    public static RunningProcess FromLocalStart(string name, DateTime localStart, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(localStart, DateTimeKind.Unspecified);
        var instant = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Select(offset => new DateTimeOffset(local, offset)).Min()
            : new DateTimeOffset(local, zone.GetUtcOffset(local));
        return new RunningProcess(name, instant);
    }
}
