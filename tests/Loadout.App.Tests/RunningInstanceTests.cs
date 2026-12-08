using System.Text.Json;
using Loadout.App.Integration;

namespace Loadout.App.Tests;

public sealed class RunningInstanceTests
{
    [Theory]
    [InlineData("""{ "status": "ok", "dataDirectory": "C:\\data", "profiles": 1 }""", true)]
    [InlineData("""{ "status": "ok" }""", false)]
    [InlineData("""{ "status": "down", "dataDirectory": "C:\\data" }""", false)]
    [InlineData("""{ "status": 1, "dataDirectory": "C:\\data" }""", false)]
    [InlineData("""[]""", false)]
    public void Only_a_Loadout_health_answer_counts(string body, bool expected)
    {
        using var doc = JsonDocument.Parse(body);

        Assert.Equal(expected, RunningInstance.IsLoadoutHealth(doc.RootElement));
    }
}
