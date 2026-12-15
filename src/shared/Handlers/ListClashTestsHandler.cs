#if NAVIS2022 || NAVIS2023 || NAVIS2024 || NAVIS2025 || NAVIS2026 || NAVIS2027
using System.Collections.Generic;
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using NW = Autodesk.Navisworks.Api;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>Clash Detective tests with result counts by status. Read-only: never runs, compacts or resets a test.</summary>
public sealed class ListClashTestsHandler : INwdCommand
{
    public string Name => "list_clash_tests";
    public bool IsReadOnly => true;

    public NwdCommandResult Execute(NwdCommandContext ctx, JObject p)
    {
        var meta = new NwdResponseMeta { TargetId = ctx.TargetId, NavisworksYear = ctx.NavisworksYear };
        var doc = NW.Application.ActiveDocument;
        if (doc is null)
            return NwdCommandResult.Fail(System.Guid.Empty, "NO_DOCUMENT", "no active Navisworks document", meta);
        var data = ClashReader.TestsData(doc);
        if (data is null)
            return NwdCommandResult.Fail(System.Guid.Empty, "CLASH_UNAVAILABLE", ClashReader.UnavailableMessage, meta);

        var maxTests = p["max_tests"]?.Value<int>() ?? ClashReport.DefaultTestLimit;
        var tests = new List<ClashTestInfo>();
        var stopped = false;
        foreach (var entry in ClashReader.AllTests(doc, data))
        {
            if (ctx.PastDeadline) { stopped = true; break; }
            entry.Info.Counts = ClashReader.Count(entry.Test);
            tests.Add(entry.Info);
        }
        return NwdCommandResult.Success(System.Guid.Empty,
            ClashReport.TestList(tests, ClashReader.Units(doc), maxTests, stopped), meta);
    }
}
#endif
