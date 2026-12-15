using System.Reflection;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Tests.Helpers;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Clash Detective tools: the shared shaper (ClashReport) that the plug-in feeds with what it reads, and the server
/// wrappers. The plug-in side only maps Navisworks objects to these records; it never runs a test.
/// </summary>
public sealed class ClashToolsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed record Fake(string Status, string Item1, string Item2, string Path1 = "site.nwc > Piping", string Path2 = "site.nwc > Steel");

    private static ClashTestInfo Test(string status = "complete", string name = "Pipes vs Steel", ClashCounts? counts = null,
        DateTime? lastRun = null) => new()
    {
        Id = "id:" + Guid.NewGuid().ToString("D"),
        Name = name,
        Status = status,
        TestType = "hard",
        Tolerance = 0.01,
        LastRun = lastRun ?? (status == "new" ? null : new DateTime(2026, 12, 14, 9, 30, 0)),
        SelectionA = "set Pipes",
        SelectionB = "set Steel",
        Counts = counts ?? new ClashCounts(),
    };

    private static List<Fake> Results(params string[] statuses)
        => statuses.Select((s, i) => new Fake(s, "Pipe " + i, "Beam " + i)).ToList();

    private static int Materialized;

    private static JObject Page(ClashTestInfo test, IEnumerable<Fake> results, ClashResultQuery query)
        => ClashReport.ResultsPage(test, results, query, "Meters",
            r => r.Status,
            (r, text) => ClashReport.Contains(r.Item1, text) || ClashReport.Contains(r.Path1, text)
                || ClashReport.Contains(r.Item2, text) || ClashReport.Contains(r.Path2, text),
            r =>
            {
                Materialized++;
                return new ClashResultInfo
                {
                    Name = "Clash" + r.Item1.Split(' ')[1], Status = r.Status, Distance = -0.123456, Grid = "C-4", Level = "Level 2",
                    Point = new[] { 1.23456, 2.0, 3.0 },
                    Item1 = new ClashItemInfo { Id = "0:1", Name = r.Item1, Path = r.Path1 },
                    Item2 = new ClashItemInfo { Id = "0:2", Name = r.Item2, Path = r.Path2 },
                };
            });

    // ---- nwd_list_clash_tests ----

    [Fact]
    public void NoTests_SaysSoAndCountsZero()
    {
        var data = ClashReport.TestList(Array.Empty<ClashTestInfo>(), "Meters", 25);

        Assert.Equal(0, (int)data["summary"]!["tests"]!);
        Assert.Equal(0, (int)data["summary"]!["results"]!);
        Assert.Empty((JArray)data["tests"]!);
        Assert.Equal(ClashReport.NoTestsNote, (string?)data["note"]);
        Assert.Contains("never creates or runs", (string)data["note"]!);
    }

    [Fact]
    public void TestList_SummaryFirst_ThenRowsWithCountsAndFreshness()
    {
        var a = Test(counts: new ClashCounts { New = 3, Active = 2, Resolved = 5 });
        var b = Test("old", "Ducts vs Steel", new ClashCounts { Active = 4, Approved = 1 });
        var c = Test("new", "MEP vs Arch");
        var data = ClashReport.TestList(new[] { a, b, c }, "Meters", 25);

        Assert.Equal("summary", ((JProperty)data.Properties().ElementAt(1)).Name); // units, summary, then tests
        var summary = data["summary"]!;
        Assert.Equal(3, (int)summary["tests"]!);
        Assert.Equal(15, (int)summary["results"]!);
        Assert.Equal(9, (int)summary["open"]!);
        Assert.Equal(6, (int)summary["by_status"]!["active"]!);
        Assert.Equal(1, (int)summary["never_run"]!);
        Assert.Equal(1, (int)summary["out_of_date"]!);

        var rows = (JArray)data["tests"]!;
        Assert.Equal(3, rows.Count);
        Assert.Equal(a.Id, (string?)rows[0]["id"]);
        Assert.Equal("up_to_date", (string?)rows[0]["freshness"]);
        Assert.Equal("2026-12-14 09:30", (string?)rows[0]["last_run"]);
        Assert.Equal("hard", (string?)rows[0]["type"]);
        Assert.Equal("set Pipes", (string?)rows[0]["a"]);
        Assert.Equal(10, (int)rows[0]["counts"]!["total"]!);
        Assert.Equal("out_of_date", (string?)rows[1]["freshness"]);
        Assert.Equal("never_run", (string?)rows[2]["freshness"]);
        Assert.Null(rows[2]["last_run"]);
        Assert.Contains("never runs tests", (string)data["note"]!);
        Assert.Null(data["truncated"]);
    }

    [Fact]
    public void TestList_CapsRowsButSummaryCountsEveryTest()
    {
        var tests = Enumerable.Range(0, 300).Select(i => Test(name: "T" + i, counts: new ClashCounts { Active = 1 })).ToList();

        var data = ClashReport.TestList(tests, "Meters", 1000); // asks above the cap

        Assert.Equal(300, (int)data["summary"]!["tests"]!);
        Assert.Equal(300, (int)data["summary"]!["open"]!);
        var rows = (JArray)data["tests"]!;
        Assert.True(rows.Count <= ClashReport.MaxTestLimit);
        Assert.Equal(rows.Count, (int)data["tests_returned"]!);
        Assert.NotNull(data["truncated"]);
        Assert.True(data.ToString(Formatting.None).Length < 8000, "a test list must fit EIP's 8,000-character read");
    }

    [Fact]
    public void TestList_MaxTestsLimitsRows()
    {
        var tests = Enumerable.Range(0, 5).Select(i => Test(name: "T" + i)).ToList();
        var data = ClashReport.TestList(tests, "Meters", 2);
        Assert.Equal(2, ((JArray)data["tests"]!).Count);
        Assert.Equal("max_tests", (string?)data["truncated"]);
    }

    // ---- nwd_get_clash_results ----

    [Fact]
    public void Results_ShapeHasCountsThenOnePage()
    {
        var data = Page(Test(), Results("new", "active", "active", "resolved"), ClashReport.Query(0, 10, null, null));

        var keys = data.Properties().Select(p => p.Name).ToArray();
        Assert.True(Array.IndexOf(keys, "counts") < Array.IndexOf(keys, "results"));
        Assert.Equal("up_to_date", (string?)data["test"]!["freshness"]);
        Assert.Equal("Meters", (string?)data["units"]);
        Assert.Equal(4, (int)data["counts"]!["total"]!);
        Assert.Equal(2, (int)data["counts"]!["active"]!);
        Assert.Equal(4, (int)data["matched"]!);
        Assert.Equal(4, (int)data["returned"]!);
        Assert.Null(data["next_offset"]);
        Assert.Null(data["note"]);

        var row = data["results"]![0]!;
        Assert.Equal("Clash0", (string?)row["name"]);
        Assert.Equal("new", (string?)row["status"]);
        Assert.Equal(-0.1235, (double)row["distance"]!);
        Assert.Equal("C-4", (string?)row["grid"]);
        Assert.Equal("Level 2", (string?)row["level"]);
        Assert.Equal(1.235, (double)row["point"]![0]!);
        Assert.Equal("Pipe 0", (string?)row["item1"]!["name"]);
        Assert.Equal("site.nwc > Piping", (string?)row["item1"]!["path"]);
        Assert.Equal("0:2", (string?)row["item2"]!["id"]);
    }

    [Fact]
    public void Results_PagesWithOffsetAndNextOffset()
    {
        var all = Results(Enumerable.Repeat("active", 25).ToArray());

        var first = Page(Test(), all, ClashReport.Query(0, 10, null, null));
        Assert.Equal(10, (int)first["returned"]!);
        Assert.Equal(10, (int)first["next_offset"]!);
        Assert.Equal(25, (int)first["matched"]!);

        var last = Page(Test(), all, ClashReport.Query(20, 10, null, null));
        Assert.Equal(5, (int)last["returned"]!);
        Assert.Equal("Clash20", (string?)last["results"]![0]!["name"]);
        Assert.Null(last["next_offset"]);

        var past = Page(Test(), all, ClashReport.Query(100, 10, null, null));
        Assert.Equal(0, (int)past["returned"]!);
        Assert.Equal(25, (int)past["counts"]!["total"]!);
    }

    [Fact]
    public void Results_BuildsOnlyThePageRows()
    {
        Materialized = 0;
        Page(Test(), Results(Enumerable.Repeat("new", 5000).ToArray()), ClashReport.Query(40, 10, null, null));
        Assert.Equal(10, Materialized);
    }

    [Theory]
    [InlineData(0, ClashReport.DefaultResultLimit)]
    [InlineData(-5, ClashReport.DefaultResultLimit)]
    [InlineData(3, 3)]
    [InlineData(10000, ClashReport.MaxResultLimit)]
    public void Results_LimitIsCapped(int asked, int expected)
    {
        var query = ClashReport.Query(-1, asked, null, null);
        Assert.Equal(0, query.Offset);
        Assert.Equal(expected, query.Limit);
    }

    [Fact]
    public void Results_SizeBudgetStopsAPageEarly_AndFitsEipsRead()
    {
        var longName = new string('x', 300);
        var all = Enumerable.Range(0, 200).Select(i => new Fake("active", "Pipe " + i, "Beam " + i,
            "site.nwc > " + longName, "site.nwc > " + longName)).ToList();

        var data = Page(Test(), all, ClashReport.Query(0, 1000, null, null));

        var returned = (int)data["returned"]!;
        Assert.InRange(returned, 1, ClashReport.MaxResultLimit - 1);
        Assert.Equal("size", (string?)data["truncated"]);
        Assert.Equal(returned, (int)data["next_offset"]!);
        Assert.True(data.ToString(Formatting.None).Length < 8000, $"page is {data.ToString(Formatting.None).Length} chars");
    }

    [Fact]
    public void Results_FullCapPageOfTypicalRowsFitsEipsRead()
    {
        var all = Enumerable.Range(0, 200).Select(i => new Fake("active", "Pipe Segment DN150 " + i, "Structural Framing W12x26 " + i,
            "site.nwc > … > Level 2 > Pipe Types > Standard", "site.nwc > … > Level 2 > Structural Framing > W-Wide Flange")).ToList();
        var data = Page(Test(), all, ClashReport.Query(0, 50, null, null));
        Assert.True(data.ToString(Formatting.None).Length < 8000, $"page is {data.ToString(Formatting.None).Length} chars");
    }

    [Fact]
    public void Results_StatusFilter_CountsEverythingButPagesTheMatches()
    {
        var data = Page(Test(), Results("new", "active", "reviewed", "active", "resolved"), ClashReport.Query(0, 10, "ACTIVE", null));

        Assert.Equal(5, (int)data["counts"]!["total"]!);
        Assert.Equal(2, (int)data["matched"]!);
        Assert.All((JArray)data["results"]!, r => Assert.Equal("active", (string?)r["status"]));
        Assert.Equal("active", (string?)data["filter"]!["status"]);

        var open = Page(Test(), Results("new", "active", "reviewed", "active", "resolved"), ClashReport.Query(0, 10, "open", null));
        Assert.Equal(3, (int)open["matched"]!);
    }

    [Fact]
    public void Results_ItemFilterMatchesNamesAndPaths()
    {
        var all = new List<Fake>
        {
            new("active", "Pipe 0", "Beam 0", "site.nwc > Piping", "site.nwc > Pipe Rack PR-01"),
            new("active", "Pipe 1", "Duct 1", "site.nwc > Piping", "site.nwc > HVAC"),
            new("new", "Pipe 2", "Beam 2", "site.nwc > Piping", "site.nwc > pipe rack pr-02"),
        };
        var data = Page(Test(), all, ClashReport.Query(0, 10, null, "Pipe Rack"));

        Assert.Equal(2, (int)data["matched"]!);
        Assert.Equal("Pipe Rack", (string?)data["filter"]!["item_contains"]);
        Assert.Equal(new[] { "Clash0", "Clash2" }, ((JArray)data["results"]!).Select(r => (string)r["name"]!));
    }

    [Fact]
    public void Results_UnknownStatusIsRejected()
    {
        var ex = Assert.Throws<ArgumentException>(() => ClashReport.Query(0, 10, "fixed", null));
        Assert.Contains("open", ex.Message);
        Assert.Null(ClashReport.Query(0, 10, "all", null).Status);
    }

    [Fact]
    public void NeverRunTest_SaysSoAndReturnsNoResults()
    {
        var data = Page(Test("new"), new List<Fake>(), ClashReport.Query(0, 10, null, null));

        Assert.Equal("never_run", (string?)data["test"]!["freshness"]);
        Assert.Null(data["test"]!["last_run"]);
        Assert.Empty((JArray)data["results"]!);
        Assert.Contains("never been run", (string)data["note"]!);
        Assert.Contains("never runs tests", (string)data["note"]!);
    }

    [Fact]
    public void StaleTest_ReturnsItsResultsWithAWarning()
    {
        var data = Page(Test("old"), Results("active", "new"), ClashReport.Query(0, 10, null, null));

        Assert.Equal("out_of_date", (string?)data["test"]!["freshness"]);
        Assert.Equal(2, (int)data["returned"]!);
        Assert.Contains("may be stale", (string)data["note"]!);
        Assert.Contains("2026-12-14 09:30", (string)data["note"]!);
    }

    [Fact]
    public void PartialTest_WarnsResultsMayBeMissing()
    {
        var data = Page(Test("partial"), Results("active"), ClashReport.Query(0, 10, null, null));
        Assert.Equal("partial", (string?)data["test"]!["freshness"]);
        Assert.Contains("did not finish", (string)data["note"]!);
    }

    [Fact]
    public void UpToDateTestWithNoClashes_SaysTheRunFoundNone()
    {
        var data = Page(Test(), new List<Fake>(), ClashReport.Query(0, 10, null, null));
        Assert.Contains("found no clashes", (string)data["note"]!);
    }

    // ---- choosing a test ----

    [Fact]
    public void ResolveTest_ByIdNameOrFolderPath()
    {
        var a = Test(name: "Pipes vs Steel");
        var b = Test(name: "Ducts vs Steel");
        b.Folder = "Level 2";
        var tests = new[] { a, b };

        Assert.Equal(0, ClashReport.ResolveTest(tests, a.Id));
        Assert.Equal(0, ClashReport.ResolveTest(tests, " pipes VS steel "));
        Assert.Equal(1, ClashReport.ResolveTest(tests, "Level 2/Ducts vs Steel"));
        Assert.Equal(-1, ClashReport.ResolveTest(tests, "Nothing"));
        Assert.Contains("'Pipes vs Steel'", ClashReport.TestNotFound(tests, "Nothing"));
    }

    [Fact]
    public void ResolveTest_DuplicateNameAsksForTheId()
    {
        var tests = new[] { Test(name: "Same"), Test(name: "Same") };
        var ex = Assert.Throws<ArgumentException>(() => ClashReport.ResolveTest(tests, "same"));
        Assert.Contains("id", ex.Message);
        Assert.Equal(1, ClashReport.ResolveTest(tests, tests[1].Id));
    }

    [Fact]
    public void ShortPath_KeepsTheModelAndTheNearestLevels()
    {
        Assert.Equal("site.nwc > Level 2", ClashReport.ShortPath(new[] { "site.nwc", "Level 2" }));
        var deep = new[] { "site.nwc", new string('a', 40), new string('b', 40), "Level 2", "Piping" };
        var path = ClashReport.ShortPath(deep);
        Assert.True(path.Length <= ClashReport.MaxPathChars);
        Assert.StartsWith("site.nwc > … > ", path);
        Assert.EndsWith("Level 2 > Piping", path);
    }

    // ---- server wrappers ----

    [Fact]
    public void BothToolsAreAnnotatedReadOnlyAndKeptUnderReadOnly()
    {
        foreach (var name in new[] { "nwd_list_clash_tests", "nwd_get_clash_results" })
        {
            var method = typeof(ClashTools).GetMethods().Single(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name == name);
            var attr = method.GetCustomAttribute<McpServerToolAttribute>()!;
            Assert.True(attr.ReadOnly);
            Assert.False(attr.Destructive);
            Assert.True(attr.Idempotent);
            Assert.True(NwdCommandCatalog.TryGet(name.Substring(4), out var info) && info.IsReadOnly, name);
        }
        var readOnly = Program.ResolveToolMethodsForRegistration(new NwdMcpConfig { ReadOnly = true })
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name).ToArray();
        Assert.Contains("nwd_list_clash_tests", readOnly);
        Assert.Contains("nwd_get_clash_results", readOnly);
    }

    [Fact]
    public void DescriptionsNameTheQuestionsTheyAnswer()
    {
        string Desc(string name) => typeof(ClashTools).GetMethods()
            .Single(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name == name)
            .GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;
        var list = Desc("nwd_list_clash_tests");
        Assert.Contains("any clashes?", list);
        Assert.Contains("Clash Detective", list);
        Assert.Contains("never runs", list);
        var results = Desc("nwd_get_clash_results");
        Assert.Contains("how many active clashes", results);
        Assert.Contains("pipe rack", results);
        Assert.Contains("never runs", results);
    }

    [Fact]
    public async Task GetClashResults_RejectsBadArgumentsWithoutCallingThePlugIn()
    {
        using var plugin = new FakePlugin();
        var tools = new ClashTools(plugin.Client);

        var noTest = JObject.Parse(await tools.GetClashResults("  ", ct: Ct));
        var badStatus = JObject.Parse(await tools.GetClashResults("Pipes vs Steel", status: "fixed", ct: Ct));

        Assert.Equal("INVALID_ARGUMENT", (string?)noTest["error"]?["code"]);
        Assert.Equal("INVALID_ARGUMENT", (string?)badStatus["error"]?["code"]);
        Assert.Empty(plugin.Received);
    }

    [Fact]
    public async Task GetClashResults_OmitsFiltersThatWereNotGiven()
    {
        using var plugin = new FakePlugin();
        await new ClashTools(plugin.Client).GetClashResults("id:abc", ct: Ct);
        var p = plugin.Single().Params;
        Assert.True(JToken.DeepEquals(JObject.Parse("""{"test":"id:abc","offset":0,"limit":10}"""), p), p.ToString(Formatting.None));
    }

    [Fact]
    public async Task PlugInAnswerPassesThroughUnchanged()
    {
        var page = Page(Test("old"), Results("active"), ClashReport.Query(0, 10, null, null));
        using var plugin = new FakePlugin { Reply = env => NwdCommandResult.Success(env.Id, page, new NwdResponseMeta()) };

        var text = await new ClashTools(plugin.Client).GetClashResults("Pipes vs Steel", ct: Ct);

        var data = JObject.Parse(text);
        Assert.Equal("out_of_date", (string?)data["test"]?["freshness"]);
        Assert.Equal(1, (int?)data["returned"]);
        Assert.DoesNotContain("\n", text);
    }
}
