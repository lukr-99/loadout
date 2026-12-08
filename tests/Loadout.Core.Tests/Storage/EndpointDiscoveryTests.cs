using Loadout.Core.Storage;

namespace Loadout.Core.Tests.Storage;

public sealed class EndpointDiscoveryTests : IDisposable
{
    private static readonly DateTimeOffset Written = new(2026, 12, 8, 9, 36, 26, TimeSpan.Zero);
    private static readonly RunningProcess Host = new("Loadout", Written.AddSeconds(-1));

    private readonly string _root = Path.Combine(Path.GetTempPath(), "loadout-endpoint-" + Guid.NewGuid().ToString("N"));

    public EndpointDiscoveryTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string PathOf(string name) => Path.Combine(_root, name);

    private string Write(string name, string json)
    {
        var path = PathOf(name);
        File.WriteAllText(path, json);
        return path;
    }

    private static string Record(int port, int pid) =>
        $$"""{ "url": "http://127.0.0.1:{{port}}", "port": {{port}}, "pid": {{pid}}, "startedAt": "{{Written:O}}" }""";

    [Fact]
    public void The_new_file_comes_first_and_the_old_one_follows()
    {
        var current = Write("new.json", Record(1, 10));
        var old = Write("old.json", Record(2, 20));

        var urls = EndpointDiscovery.ReadUrls([current, old], _ => Host);

        Assert.Equal(["http://127.0.0.1:1", "http://127.0.0.1:2"], urls);
    }

    [Fact]
    public void A_file_whose_process_is_gone_is_skipped()
    {
        var current = Write("new.json", Record(1, 10));
        var old = Write("old.json", Record(2, 20));

        var urls = EndpointDiscovery.ReadUrls([current, old], pid => pid == 10 ? Host : null);

        Assert.Equal(["http://127.0.0.1:1"], urls);
    }

    [Fact]
    public void A_dead_new_file_does_not_hide_a_live_old_one()
    {
        var current = Write("new.json", Record(1, 10));
        var old = Write("old.json", Record(2, 20));

        var urls = EndpointDiscovery.ReadUrls([current, old], pid => pid == 20 ? Host : null);

        Assert.Equal(["http://127.0.0.1:2"], urls);
    }

    [Fact]
    public void A_reused_pid_that_belongs_to_another_program_is_skipped()
    {
        var file = Write("a.json", Record(1, 10));

        Assert.Empty(EndpointDiscovery.ReadUrls([file], _ => new RunningProcess("notepad", Written.AddDays(-1))));
    }

    [Fact]
    public void A_reused_pid_of_a_host_that_started_after_the_file_was_written_is_skipped()
    {
        var file = Write("a.json", Record(1, 10));

        Assert.Empty(EndpointDiscovery.ReadUrls([file], _ => new RunningProcess("Loadout", Written.AddMinutes(5))));
    }

    [Theory]
    [InlineData("Loadout")]
    [InlineData("StartupProfiles")]
    [InlineData("loadout")]
    public void Both_host_names_count_as_live(string name)
    {
        var record = EndpointRecord.ForLoopback(1, 10, null, Written);

        Assert.True(EndpointDiscovery.IsLive(record, new RunningProcess(name, Written.AddSeconds(-30))));
    }

    [Fact]
    public void A_file_without_a_start_time_is_checked_by_name_only()
    {
        var file = Write("a.json", """{ "url": "http://127.0.0.1:1", "pid": 10 }""");

        Assert.Single(EndpointDiscovery.ReadUrls([file], _ => new RunningProcess("Loadout", Written)));
        Assert.Empty(EndpointDiscovery.ReadUrls([file], _ => new RunningProcess("notepad", Written)));
    }

    [Fact]
    public void Missing_broken_and_empty_files_are_ignored_and_the_same_url_is_listed_once()
    {
        var good = Write("a.json", Record(1, 10));
        var same = Write("b.json", Record(1, 10));
        var broken = Write("c.json", "{ not json");
        var noUrl = Write("d.json", """{ "pid": 10 }""");
        var array = Write("e.json", "[]");

        var urls = EndpointDiscovery.ReadUrls([PathOf("missing.json"), broken, noUrl, array, good, same], _ => Host);

        Assert.Equal(["http://127.0.0.1:1"], urls);
    }

    [Fact]
    public void A_file_without_a_pid_is_kept_for_the_health_check()
    {
        var file = Write("a.json", """{ "url": "http://127.0.0.1:1" }""");

        Assert.Single(EndpointDiscovery.ReadUrls([file], _ => null));
    }

    [Fact]
    public void Publish_writes_every_file_and_replaces_a_stale_one()
    {
        var current = PathOf("new.json");
        var old = Write("old.json", Record(8791, 7460));
        var record = EndpointRecord.ForLoopback(8790, 5896, "0.3.0.0", Written);

        var failures = EndpointDiscovery.Publish([current, old], record);

        Assert.Empty(failures);
        Assert.Equal(record, EndpointDiscovery.TryRead(current));
        Assert.Equal(record, EndpointDiscovery.TryRead(old));
        Assert.False(File.Exists(current + ".tmp"));
    }

    [Fact]
    public void Publish_reports_a_file_it_cannot_write_and_still_writes_the_others()
    {
        var blocked = PathOf(Path.Combine("missing-folder", "endpoint.json"));
        var good = PathOf("new.json");

        var failures = EndpointDiscovery.Publish([blocked, good], EndpointRecord.ForLoopback(8790, 1, null, Written));

        Assert.Single(failures);
        Assert.NotNull(EndpointDiscovery.TryRead(good));
    }

    [Fact]
    public void A_failed_replace_leaves_no_temporary_file()
    {
        var target = PathOf("endpoint.json");
        Directory.CreateDirectory(target); // a folder in the way: the move can never succeed

        var failures = EndpointDiscovery.Publish([target], EndpointRecord.ForLoopback(8790, 1, null, Written));

        Assert.Single(failures);
        Assert.False(File.Exists(target + ".tmp"));
    }

    [Fact]
    public void A_start_time_in_the_repeated_hour_takes_the_earlier_instant()
    {
        // Central Europe, 2026-10-25: 02:30 local happens twice, at 00:30 and at 01:30 UTC.
        var zone = TimeZoneInfo.CreateCustomTimeZone("test-cet", TimeSpan.FromHours(1), "test", "test", "test",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday)),
        ]);

        var process = RunningProcess.FromLocalStart("Loadout", new DateTime(2026, 10, 25, 2, 30, 0, DateTimeKind.Local), zone);

        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), process.StartedAt.ToUniversalTime());
        // The file written right after that start still counts as live.
        Assert.True(EndpointDiscovery.IsLive(EndpointRecord.ForLoopback(1, 10, null, process.StartedAt.AddSeconds(1)), process));
    }

    [Fact]
    public void An_ordinary_local_start_time_converts_exactly()
    {
        var process = RunningProcess.FromLocalStart("Loadout", new DateTime(2026, 12, 8, 10, 36, 26), TimeZoneInfo.Utc);

        Assert.Equal(new DateTimeOffset(2026, 12, 8, 10, 36, 26, TimeSpan.Zero), process.StartedAt);
    }

    [Fact]
    public void Withdraw_deletes_only_the_files_this_process_wrote()
    {
        var mine = Write("new.json", Record(8790, 10));
        var theirs = Write("old.json", Record(8791, 20));

        EndpointDiscovery.Withdraw([mine, theirs, PathOf("missing.json")], pid: 10);

        Assert.False(File.Exists(mine));
        Assert.True(File.Exists(theirs));
    }

    [Fact]
    public void A_published_file_uses_the_names_agents_read()
    {
        var file = PathOf("endpoint.json");
        EndpointDiscovery.Publish([file], EndpointRecord.ForLoopback(8790, 5896, "0.3.0.0", Written));

        var text = File.ReadAllText(file);

        foreach (var name in new[] { "\"url\":", "\"port\":", "\"pid\":", "\"version\":", "\"startedAt\":" })
            Assert.Contains(name, text);
    }
}
