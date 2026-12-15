#if NAVIS2022 || NAVIS2023 || NAVIS2024 || NAVIS2025 || NAVIS2026 || NAVIS2027
using System;
using System.Linq;
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using NW = Autodesk.Navisworks.Api;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// One clash test's results, counted by status, then one capped page. Read-only: a stale or never-run test is
/// reported as such, never run.
/// </summary>
public sealed class GetClashResultsHandler : INwdCommand
{
    public string Name => "get_clash_results";
    public bool IsReadOnly => true;

    public NwdCommandResult Execute(NwdCommandContext ctx, JObject p)
    {
        var meta = new NwdResponseMeta { TargetId = ctx.TargetId, NavisworksYear = ctx.NavisworksYear };
        var doc = NW.Application.ActiveDocument;
        if (doc is null)
            return NwdCommandResult.Fail(Guid.Empty, "NO_DOCUMENT", "no active Navisworks document", meta);
        var testQuery = (string?)p["test"];
        if (string.IsNullOrWhiteSpace(testQuery))
            return NwdCommandResult.Fail(Guid.Empty, "INVALID_ARGUMENT", "test is required: a clash test id or name from nwd_list_clash_tests", meta);

        ClashResultQuery query;
        try
        {
            query = ClashReport.Query(p["offset"]?.Value<int>() ?? 0, p["limit"]?.Value<int>() ?? ClashReport.DefaultResultLimit,
                (string?)p["status"], (string?)p["item_contains"]);
        }
        catch (ArgumentException ex) { return NwdCommandResult.Fail(Guid.Empty, "INVALID_ARGUMENT", ex.Message, meta); }

        var data = ClashReader.TestsData(doc);
        if (data is null)
            return NwdCommandResult.Fail(Guid.Empty, "CLASH_UNAVAILABLE", ClashReader.UnavailableMessage, meta);

        var entries = ClashReader.AllTests(doc, data);
        var infos = entries.Select(e => e.Info).ToList();
        int index;
        try { index = ClashReport.ResolveTest(infos, testQuery!); }
        catch (ArgumentException ex) { return NwdCommandResult.Fail(Guid.Empty, "INVALID_ARGUMENT", ex.Message, meta); }
        if (index < 0)
            return NwdCommandResult.Fail(Guid.Empty, "NOT_FOUND", ClashReport.TestNotFound(infos, testQuery!), meta);

        var entry = entries[index];
        var ids = new ModelItemIdMap(doc);
        var grid = ClashReader.ActiveGrid(doc);
        var page = ClashReport.ResultsPage(entry.Info, ClashReader.Results(entry.Test), query, ClashReader.Units(doc),
            r => ClashReader.StatusOf(r.Result),
            (r, text) => ClashReader.Matches(r.Result, text),
            r => ClashReader.Materialize(r, ids, grid),
            () => ctx.PastDeadline);
        return NwdCommandResult.Success(Guid.Empty, page, meta);
    }
}
#endif
