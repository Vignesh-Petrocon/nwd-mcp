using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Infrastructure;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.Tools;

/// <summary>
/// Clash Detective, read-only. Both tools read the tests and results already saved in the open model: they never run,
/// compact or reset a test, never change a result's status and never write to the document. A test that is out of date
/// or never run is reported as such, for the person to re-run in Navisworks.
/// </summary>
[McpServerToolType]
public sealed class ClashTools
{
    private readonly PluginClient _client;

    public ClashTools(PluginClient client) => _client = client;

    [McpServerTool(Name = "nwd_list_clash_tests", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("Start here for any clash question: \"any clashes?\", \"how many clashes?\", \"which clash tests are there?\". " +
        "Lists the Clash Detective tests of the open model (interference / conflict / hard and clearance checks) with each test's " +
        "freshness (up_to_date, out_of_date, partial, never_run), last run, type, tolerance, the two selections A and B, and result " +
        "counts by status (new, active, reviewed, approved, resolved). summary totals every test first; open = new + active. " +
        "Says so when the model has no clash tests. Read-only: reads the results saved in the model and never runs, compacts or " +
        "resets a test, so tell the user when a test is out of date or never run instead of asking to run it here. " +
        "Then use nwd_get_clash_results with a test id for the clashes themselves.")]
    public Task<string> ListClashTests(
        [Description("Most test rows to return (default 25, at most 100). summary always counts every test.")] int maxTests = ClashReport.DefaultTestLimit,
        CancellationToken ct = default)
        => Call("list_clash_tests", new JObject { ["max_tests"] = ClashReport.ClampTestLimit(maxTests) }, ct);

    [McpServerTool(Name = "nwd_get_clash_results", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("The clashes of one Clash Detective test, a page at a time: counts by status first, then each clash's name, status, " +
        "distance (negative = penetration depth, in the model's units), group, nearest grid intersection and level, clash point, and " +
        "the two clashing items (name, short tree path, item id for nwd_get_item_properties). Use status for \"how many active " +
        "clashes in test X?\" and itemContains for \"what is clashing with the pipe rack?\" (matches either item's name, its " +
        "ancestors or its model file, case-insensitive). Pages are small: follow next_offset for more. Read-only: never runs a " +
        "test or changes a status; a note says when results are out of date or the test was never run.")]
    public Task<string> GetClashResults(
        [Description("The test: its id from nwd_list_clash_tests, its name, or folder/name.")] string test,
        [Description("Only results with this status: new, active, reviewed, approved, resolved, or open (new and active). Omit for all.")] string? status = null,
        [Description("Only clashes where either item's name, an ancestor's name or the model file contains this text.")] string? itemContains = null,
        [Description("Skip this many matching results (from next_offset).")] int offset = 0,
        [Description("Results per page (default 10, at most 50).")] int limit = ClashReport.DefaultResultLimit,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(test))
            return Task.FromResult(Error("INVALID_ARGUMENT", "test is required: a clash test id or name from nwd_list_clash_tests."));
        ClashResultQuery query;
        try { query = ClashReport.Query(offset, limit, status, itemContains); }
        catch (ArgumentException ex) { return Task.FromResult(Error("INVALID_ARGUMENT", ex.Message)); }

        var p = new JObject { ["test"] = test.Trim(), ["offset"] = query.Offset, ["limit"] = query.Limit };
        if (query.Status != null) p["status"] = query.Status;
        if (query.ItemContains != null) p["item_contains"] = query.ItemContains;
        return Call("get_clash_results", p, ct);
    }

    private static string Error(string code, string message)
        => JsonConvert.SerializeObject(new { ok = false, error = new { code, message } }, Formatting.None);

    private async Task<string> Call(string command, JObject p, CancellationToken ct)
    {
        try
        {
            var data = await _client.SendAsync(command, p, ct);
            return JsonConvert.SerializeObject(data, Formatting.None);
        }
        catch (NwdGatewayException ex)
        {
            return Error(ex.Code, ex.Message);
        }
    }
}
