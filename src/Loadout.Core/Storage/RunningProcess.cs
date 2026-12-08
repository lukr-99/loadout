namespace Loadout.Core.Storage;

/// <summary>The facts about a live process that tell whether it is the host a discovery file names.</summary>
/// <param name="Name">The process name without ".exe", for example "Loadout".</param>
/// <param name="StartedAt">When the process started.</param>
public sealed record RunningProcess(string Name, DateTimeOffset StartedAt);
