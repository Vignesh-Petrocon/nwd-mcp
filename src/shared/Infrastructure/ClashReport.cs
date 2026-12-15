using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Infrastructure;

/// <summary>Result counts of one clash test (or of every test) by Clash Detective status.</summary>
public sealed class ClashCounts
{
    public int New { get; set; }
    public int Active { get; set; }
    public int Reviewed { get; set; }
    public int Approved { get; set; }
    public int Resolved { get; set; }
    public int Total => New + Active + Reviewed + Approved + Resolved;
    /// <summary>Not yet dealt with: new and active.</summary>
    public int Open => New + Active;

    public void Add(string status)
    {
        switch (status)
        {
            case "new": New++; break;
            case "active": Active++; break;
            case "reviewed": Reviewed++; break;
            case "approved": Approved++; break;
            case "resolved": Resolved++; break;
        }
    }

    public void Add(ClashCounts other)
    {
        New += other.New; Active += other.Active; Reviewed += other.Reviewed;
        Approved += other.Approved; Resolved += other.Resolved;
    }

    public JObject ToJson() => new()
    {
        ["total"] = Total, ["new"] = New, ["active"] = Active,
        ["reviewed"] = Reviewed, ["approved"] = Approved, ["resolved"] = Resolved,
    };
}

/// <summary>One clash test, read from Clash Detective without running it.</summary>
public sealed class ClashTestInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Folder path in Clash Detective, or null at the top level.</summary>
    public string? Folder { get; set; }
    /// <summary>Navisworks ClashTestStatus, lower case: new, old, partial or complete.</summary>
    public string Status { get; set; } = "new";
    /// <summary>Navisworks ClashTestType, lower case: hard, hardconservative, clearance, duplicate, custom.</summary>
    public string TestType { get; set; } = "";
    public double Tolerance { get; set; }
    public DateTime? LastRun { get; set; }
    public string SelectionA { get; set; } = "";
    public string SelectionB { get; set; } = "";
    public ClashCounts Counts { get; set; } = new();
}

public sealed class ClashItemInfo
{
    public string? Id { get; set; }
    public string Name { get; set; } = "";
    public string? Path { get; set; }
}

/// <summary>One clash result, built only for the rows a page returns.</summary>
public sealed class ClashResultInfo
{
    public string Name { get; set; } = "";
    public string Status { get; set; } = "";
    public double Distance { get; set; }
    public string? Group { get; set; }
    public string? Grid { get; set; }
    public string? Level { get; set; }
    public double[]? Point { get; set; }
    public ClashItemInfo? Item1 { get; set; }
    public ClashItemInfo? Item2 { get; set; }
}

/// <summary>A page request for one test's results, already within the caps.</summary>
public sealed class ClashResultQuery
{
    public int Offset { get; set; }
    public int Limit { get; set; } = ClashReport.DefaultResultLimit;
    /// <summary>new, active, reviewed, approved, resolved, open (new and active), or null for every status.</summary>
    public string? Status { get; set; }
    /// <summary>Case-insensitive text that either item's name or path must contain, or null.</summary>
    public string? ItemContains { get; set; }

    public bool StatusMatches(string status)
        => Status == null || Status == status || (Status == "open" && (status == "new" || status == "active"));
}

/// <summary>
/// Shapes Clash Detective reads into small answers: counts first, then a capped page. API-free, so the server and its
/// tests share it with the plug-ins. Nothing here (or in the handlers that feed it) runs, compacts or resets a test,
/// or changes a status: stale or never-run tests are reported as such.
/// </summary>
public static class ClashReport
{
    public const int DefaultResultLimit = 10;
    public const int MaxResultLimit = 50;
    public const int DefaultTestLimit = 25;
    public const int MaxTestLimit = 100;
    /// <summary>Characters of result or test rows per answer: EIP's assistant cuts a read at 8,000.</summary>
    public const int RowCharBudget = 5000;
    public const int MaxPathChars = 90;
    public const int MaxSelectionChars = 80;

    public static readonly string[] ResultStatuses = { "new", "active", "reviewed", "approved", "resolved" };

    public static int ClampLimit(int limit) => limit < 1 ? DefaultResultLimit : Math.Min(limit, MaxResultLimit);
    public static int ClampTestLimit(int limit) => limit < 1 ? DefaultTestLimit : Math.Min(limit, MaxTestLimit);
    public static int ClampOffset(int offset) => Math.Max(0, offset);

    /// <summary>Lower-case status filter, null for none; throws ArgumentException for an unknown one.</summary>
    public static string? NormalizeStatusFilter(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return null;
        var s = status!.Trim().ToLowerInvariant();
        if (s == "all" || s == "any") return null;
        if (s == "open" || ResultStatuses.Contains(s)) return s;
        throw new ArgumentException($"status '{status}' is not one of: {string.Join(", ", ResultStatuses)}, open (new and active), all.");
    }

    public static ClashResultQuery Query(int offset, int limit, string? status, string? itemContains) => new()
    {
        Offset = ClampOffset(offset),
        Limit = ClampLimit(limit),
        Status = NormalizeStatusFilter(status),
        ItemContains = string.IsNullOrWhiteSpace(itemContains) ? null : itemContains!.Trim(),
    };

    /// <summary>
    /// The index of the test that <paramref name="query"/> names: its id from nwd_list_clash_tests, its name, or
    /// "folder/name", case-insensitive. -1 when none; ArgumentException when a name fits more than one test.
    /// </summary>
    public static int ResolveTest(IReadOnlyList<ClashTestInfo> tests, string query)
    {
        var q = query.Trim();
        for (var i = 0; i < tests.Count; i++)
            if (string.Equals(tests[i].Id, q, StringComparison.OrdinalIgnoreCase)) return i;
        var hits = new List<int>();
        for (var i = 0; i < tests.Count; i++)
        {
            var t = tests[i];
            var full = string.IsNullOrEmpty(t.Folder) ? t.Name : t.Folder + "/" + t.Name;
            if (string.Equals(t.Name, q, StringComparison.OrdinalIgnoreCase) || string.Equals(full, q, StringComparison.OrdinalIgnoreCase))
                hits.Add(i);
        }
        if (hits.Count > 1)
            throw new ArgumentException($"clash test '{query}' is ambiguous ({hits.Count} tests have that name); pass the id from nwd_list_clash_tests.");
        return hits.Count == 1 ? hits[0] : -1;
    }

    /// <summary>The not-found message, naming a few tests so the caller can retry.</summary>
    public static string TestNotFound(IReadOnlyList<ClashTestInfo> tests, string query)
    {
        if (tests.Count == 0) return NoTestsNote;
        var names = tests.Take(10).Select(t => "'" + t.Name + "'");
        return $"no clash test '{query}'. Tests: {string.Join(", ", names)}{(tests.Count > 10 ? $" and {tests.Count - 10} more" : "")}. " +
            "Call nwd_list_clash_tests for ids.";
    }

    /// <summary>How far a test's results can be trusted, from its Navisworks status, and what to tell the user.</summary>
    public static (string Freshness, string? Note) Freshness(string testStatus, DateTime? lastRun)
    {
        switch (testStatus)
        {
            case "complete":
                return ("up_to_date", null);
            case "old":
                return ("out_of_date", "The model or the test changed after its last run" + RunAt(lastRun) +
                    ", so these results may be stale. This tool never runs tests: re-run it in Clash Detective to refresh them.");
            case "partial":
                return ("partial", "The last run" + RunAt(lastRun) + " did not finish, so results may be missing. " +
                    "This tool never runs tests: re-run it in Clash Detective.");
            default:
                return ("never_run", "This test has never been run, so it has no results. " +
                    "This tool never runs tests: run it in Clash Detective first.");
        }
    }

    private static string RunAt(DateTime? lastRun) => lastRun is { } t ? " (" + FormatTime(t) + ")" : "";

    public static string FormatTime(DateTime t) => t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public const string NoTestsNote =
        "The open model has no clash tests. Clash tests are set up and run in Navisworks Clash Detective; " +
        "this tool never creates or runs them.";

    /// <summary>The answer of nwd_list_clash_tests: totals over every test, then up to <paramref name="maxTests"/> rows.</summary>
    public static JObject TestList(IReadOnlyList<ClashTestInfo> tests, string units, int maxTests, bool stoppedAtDeadline = false)
    {
        maxTests = ClampTestLimit(maxTests);
        var totals = new ClashCounts();
        int neverRun = 0, outOfDate = 0, partial = 0;
        foreach (var t in tests)
        {
            totals.Add(t.Counts);
            switch (Freshness(t.Status, t.LastRun).Freshness)
            {
                case "never_run": neverRun++; break;
                case "out_of_date": outOfDate++; break;
                case "partial": partial++; break;
            }
        }

        var summary = new JObject
        {
            ["tests"] = tests.Count,
            ["results"] = totals.Total,
            ["open"] = totals.Open,
            ["by_status"] = totals.ToJson(),
        };
        if (neverRun > 0) summary["never_run"] = neverRun;
        if (outOfDate > 0) summary["out_of_date"] = outOfDate;
        if (partial > 0) summary["partial"] = partial;

        var rows = new JArray();
        var chars = 0;
        foreach (var t in tests)
        {
            if (rows.Count >= maxTests) break;
            var row = TestRow(t);
            var size = row.ToString(Formatting.None).Length;
            if (rows.Count > 0 && chars + size > RowCharBudget) break;
            rows.Add(row);
            chars += size;
        }

        var data = new JObject { ["units"] = units, ["summary"] = summary, ["tests"] = rows };
        if (rows.Count < tests.Count)
        {
            data["tests_returned"] = rows.Count;
            data["truncated"] = rows.Count >= maxTests ? "max_tests" : "size";
        }
        if (stoppedAtDeadline) data["truncated"] = "deadline";
        if (tests.Count == 0)
            data["note"] = NoTestsNote;
        else if (neverRun + outOfDate + partial > 0)
            data["note"] = "Some tests are never run, out of date or partial (see freshness): their counts may not match the model. " +
                "This tool never runs tests; re-run them in Clash Detective to refresh.";
        return data;
    }

    private static JObject TestRow(ClashTestInfo t)
    {
        var row = new JObject { ["id"] = t.Id, ["name"] = t.Name };
        if (!string.IsNullOrEmpty(t.Folder)) row["folder"] = t.Folder;
        row["freshness"] = Freshness(t.Status, t.LastRun).Freshness;
        if (t.LastRun is { } run) row["last_run"] = FormatTime(run);
        row["type"] = t.TestType;
        row["tolerance"] = Round(t.Tolerance, 4);
        row["a"] = Clip(t.SelectionA, MaxSelectionChars);
        row["b"] = Clip(t.SelectionB, MaxSelectionChars);
        row["counts"] = t.Counts.ToJson();
        return row;
    }

    /// <summary>
    /// The answer of nwd_get_clash_results. One pass over <paramref name="results"/>: every result is counted by status,
    /// filtered results are counted as matched, and only the page's rows are built with <paramref name="materialize"/>.
    /// </summary>
    /// <param name="itemMatches">Whether either item's name or path contains the query text (called only with a filter).</param>
    public static JObject ResultsPage<T>(ClashTestInfo test, IEnumerable<T> results, ClashResultQuery query, string units,
        Func<T, string> statusOf, Func<T, string, bool> itemMatches, Func<T, ClashResultInfo> materialize,
        Func<bool>? pastDeadline = null)
    {
        var counts = new ClashCounts();
        var rows = new JArray();
        int matched = 0, chars = 0;
        int? nextOffset = null;
        string? truncated = null;
        foreach (var r in results)
        {
            if (pastDeadline != null && pastDeadline()) { truncated = "deadline"; break; }
            var status = statusOf(r);
            counts.Add(status);
            if (!query.StatusMatches(status)) continue;
            if (query.ItemContains != null && !itemMatches(r, query.ItemContains)) continue;
            var index = matched++;
            if (index < query.Offset || nextOffset != null) continue;
            if (rows.Count >= query.Limit) { nextOffset = index; continue; }
            var row = ResultRow(materialize(r));
            var size = row.ToString(Formatting.None).Length;
            if (rows.Count > 0 && chars + size > RowCharBudget) { nextOffset = index; truncated ??= "size"; continue; }
            rows.Add(row);
            chars += size;
        }

        var (freshness, note) = Freshness(test.Status, test.LastRun);
        var testJson = new JObject { ["id"] = test.Id, ["name"] = test.Name, ["freshness"] = freshness };
        if (test.LastRun is { } run) testJson["last_run"] = FormatTime(run);
        testJson["type"] = test.TestType;
        testJson["tolerance"] = Round(test.Tolerance, 4);

        var data = new JObject { ["test"] = testJson, ["units"] = units, ["counts"] = counts.ToJson() };
        if (query.Status != null || query.ItemContains != null)
        {
            var filter = new JObject();
            if (query.Status != null) filter["status"] = query.Status;
            if (query.ItemContains != null) filter["item_contains"] = query.ItemContains;
            data["filter"] = filter;
        }
        data["matched"] = matched;
        data["offset"] = query.Offset;
        data["returned"] = rows.Count;
        if (nextOffset != null) data["next_offset"] = nextOffset;
        if (truncated != null) data["truncated"] = truncated;
        data["results"] = rows;
        if (note != null) data["note"] = note;
        else if (counts.Total == 0) data["note"] = "The last run found no clashes in this test.";
        return data;
    }

    private static JObject ResultRow(ClashResultInfo r)
    {
        var row = new JObject { ["name"] = r.Name, ["status"] = r.Status, ["distance"] = Round(r.Distance, 4) };
        if (!string.IsNullOrEmpty(r.Group)) row["group"] = r.Group;
        if (!string.IsNullOrEmpty(r.Grid)) row["grid"] = r.Grid;
        if (!string.IsNullOrEmpty(r.Level)) row["level"] = r.Level;
        if (r.Point is { Length: 3 } p) row["point"] = new JArray(Round(p[0], 3), Round(p[1], 3), Round(p[2], 3));
        row["item1"] = ItemJson(r.Item1);
        row["item2"] = ItemJson(r.Item2);
        return row;
    }

    private static JToken ItemJson(ClashItemInfo? item)
    {
        if (item == null) return JValue.CreateNull();
        var o = new JObject();
        if (!string.IsNullOrEmpty(item.Id)) o["id"] = item.Id;
        o["name"] = Clip(item.Name, MaxPathChars);
        if (!string.IsNullOrEmpty(item.Path)) o["path"] = item.Path;
        return o;
    }

    /// <summary>
    /// A short location for an item: its ancestors' names root first, joined by " > ". When too long, keeps the root
    /// (usually the model file) and the nearest levels: "site.nwc > … > Level 2 > Piping".
    /// </summary>
    public static string ShortPath(IEnumerable<string> ancestorsRootFirst, int maxChars = MaxPathChars)
    {
        var parts = ancestorsRootFirst.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        if (parts.Count == 0) return "";
        var full = string.Join(" > ", parts);
        if (full.Length <= maxChars) return full;
        var head = parts[0];
        var tail = new List<string>();
        var length = head.Length + " > … > ".Length;
        for (var i = parts.Count - 1; i >= 1; i--)
        {
            var add = parts[i].Length + (tail.Count == 0 ? 0 : 3);
            if (length + add > maxChars) break;
            tail.Insert(0, parts[i]);
            length += add;
        }
        var shortPath = tail.Count == 0 ? head + " > …" : head + " > … > " + string.Join(" > ", tail);
        return Clip(shortPath, maxChars);
    }

    public static string Clip(string? s, int maxChars)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s!.Length <= maxChars ? s : s.Substring(0, maxChars - 1) + "…";
    }

    public static bool Contains(string? haystack, string needle)
        => haystack != null && haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

    private static double Round(double value, int digits)
        => double.IsNaN(value) || double.IsInfinity(value) ? 0 : Math.Round(value, digits);
}
