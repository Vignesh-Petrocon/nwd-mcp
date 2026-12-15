#if NAVIS2022 || NAVIS2023 || NAVIS2024 || NAVIS2025 || NAVIS2026 || NAVIS2027
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api.Clash;
using Bimwright.Nwd.Shared.Infrastructure;
using NW = Autodesk.Navisworks.Api;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// Reads Clash Detective through the public API, strictly read-only: it uses only getters of DocumentClash.TestsData,
/// ClashTest and ClashResult. It never calls a Tests* method (all of them edit, run, compact or reset tests), never
/// creates a clash instance and never opens a transaction.
/// </summary>
internal static class ClashReader
{
    internal sealed class TestEntry
    {
        public TestEntry(ClashTest test, ClashTestInfo info) { Test = test; Info = info; }
        public ClashTest Test { get; }
        public ClashTestInfo Info { get; }
    }

    internal sealed class ResultEntry
    {
        public ResultEntry(ClashResult result, string? group) { Result = result; Group = group; }
        public ClashResult Result { get; }
        public string? Group { get; }
    }

    /// <summary>The document's clash tests, or null where Clash Detective isn't available.</summary>
    public static DocumentClashTests? TestsData(NW.Document doc)
    {
        try { return doc.GetClash()?.TestsData; }
        catch (Exception) { return null; }
    }

    public const string UnavailableMessage =
        "Clash Detective is not available in this Navisworks session (it ships with Navisworks Manage).";

    public static string Units(NW.Document doc)
    {
        try { return doc.Units.ToString(); }
        catch (Exception) { return "unknown"; }
    }

    /// <summary>Every clash test, folders walked, in Clash Detective order. Results aren't counted here.</summary>
    public static List<TestEntry> AllTests(NW.Document doc, DocumentClashTests data)
    {
        var list = new List<TestEntry>();
        // Value.TestsRoot is the read-only live tree in every year 2022-2027 (2027 dropped DocumentClashTests.Tests).
        var root = data.Value?.TestsRoot;
        if (root != null) Walk(doc, root.Children, "", null, list);
        return list;
    }

    private static void Walk(NW.Document doc, NW.SavedItemCollection items, string encodedPrefix, string? folder, List<TestEntry> list)
    {
        foreach (NW.SavedItem si in items)
        {
            var encoded = encodedPrefix + "/" + SavedItemResolver.Escape(si.DisplayName ?? "");
            if (si is ClashTest test) // a ClashTest is a GroupItem too: its children are results, not tests
                list.Add(new TestEntry(test, Info(doc, test, SavedItemResolver.Id(test.Guid, encoded), folder)));
            else if (si is NW.GroupItem group)
                Walk(doc, group.Children, encoded, folder == null ? group.DisplayName : folder + "/" + group.DisplayName, list);
        }
    }

    private static ClashTestInfo Info(NW.Document doc, ClashTest test, string id, string? folder)
    {
        var type = test.TestType.ToString().ToLowerInvariant();
        if (test.TestType == ClashTestType.Custom && !string.IsNullOrEmpty(test.CustomTestName))
            type += ": " + test.CustomTestName;
        return new ClashTestInfo
        {
            Id = id,
            Name = test.DisplayName,
            Folder = folder,
            Status = test.Status.ToString().ToLowerInvariant(),
            TestType = type,
            Tolerance = test.Tolerance,
            LastRun = test.LastRun,
            SelectionA = Describe(doc, test.SelectionA),
            SelectionB = Describe(doc, test.SelectionB),
        };
    }

    private static string Describe(NW.Document doc, ClashSelection? clashSelection)
    {
        var selection = clashSelection?.Selection;
        if (selection == null || selection.IsClear) return "nothing selected";
        var parts = new List<string>();
        if (selection.HasSelectionSources)
        {
            foreach (NW.SelectionSource source in selection.SelectionSources)
            {
                string name;
                try { name = doc.SelectionSets.ResolveSelectionSource(source)?.DisplayName ?? source.ToString(); }
                catch (Exception) { name = source.ToString(); }
                parts.Add("set " + name);
            }
        }
        if (selection.HasExplicitSelection)
        {
            var items = selection.ExplicitSelection;
            var names = items.Take(2).Select(NameOf).Where(n => n.Length > 0);
            parts.Add(items.Count + (items.Count == 1 ? " item" : " items") + " (" + string.Join(", ", names) +
                (items.Count > 2 ? ", …" : "") + ")");
        }
        if (clashSelection!.SelfIntersect) parts.Add("self-intersect");
        return parts.Count == 0 ? "nothing selected" : string.Join("; ", parts);
    }

    /// <summary>A test's results, groups flattened (each result keeps its group's name).</summary>
    public static IEnumerable<ResultEntry> Results(ClashTest test)
    {
        foreach (NW.SavedItem si in test.Children)
        {
            if (si is ClashResult result)
                yield return new ResultEntry(result, null);
            else if (si is ClashResultGroup group)
                foreach (NW.SavedItem child in group.Children)
                    if (child is ClashResult grouped)
                        yield return new ResultEntry(grouped, group.DisplayName);
        }
    }

    public static string StatusOf(ClashResult result) => result.Status.ToString().ToLowerInvariant();

    public static ClashCounts Count(ClashTest test)
    {
        var counts = new ClashCounts();
        foreach (var r in Results(test)) counts.Add(StatusOf(r.Result));
        return counts;
    }

    /// <summary>The item shown for one side of a clash: the composite object when there is one, else the geometry.</summary>
    private static NW.ModelItem? Shown(NW.ModelItem? composite, NW.ModelItem? item) => composite ?? item;

    /// <summary>Whether either item, its geometry or one of its ancestors has a name containing <paramref name="text"/>.</summary>
    public static bool Matches(ClashResult result, string text)
        => ItemMatches(result.Item1 ?? result.CompositeItem1, text) || ItemMatches(result.Item2 ?? result.CompositeItem2, text);

    private static bool ItemMatches(NW.ModelItem? item, string text)
    {
        for (var at = item; at != null; at = at.Parent)
            if (ClashReport.Contains(at.DisplayName, text)) return true;
        return false;
    }

    public static ClashResultInfo Materialize(ResultEntry entry, ModelItemIdMap ids, NW.GridSystem? grid)
    {
        var r = entry.Result;
        var info = new ClashResultInfo
        {
            Name = r.DisplayName,
            Status = StatusOf(r),
            Distance = r.Distance,
            Group = entry.Group,
            Item1 = Item(Shown(r.CompositeItem1, r.Item1), ids),
            Item2 = Item(Shown(r.CompositeItem2, r.Item2), ids),
        };
        var center = r.Center;
        if (center != null)
        {
            info.Point = new[] { center.X, center.Y, center.Z };
            if (grid != null)
            {
                try
                {
                    var at = grid.ClosestIntersection(center);
                    if (at != null)
                    {
                        info.Grid = at.DisplayName;
                        info.Level = at.Level?.DisplayName;
                    }
                }
                catch (Exception) { /* no grid location: leave it out */ }
            }
        }
        return info;
    }

    public static NW.GridSystem? ActiveGrid(NW.Document doc)
    {
        try { return doc.Grids?.ActiveSystem; }
        catch (Exception) { return null; }
    }

    private static ClashItemInfo? Item(NW.ModelItem? item, ModelItemIdMap ids)
    {
        if (item == null) return null;
        var ancestors = new List<string>();
        for (var at = item.Parent; at != null; at = at.Parent) ancestors.Add(NameOf(at));
        ancestors.Reverse();
        string? id;
        try { id = ids.IdOf(item); }
        catch (Exception) { id = null; }
        return new ClashItemInfo { Id = id, Name = NameOf(item), Path = ClashReport.ShortPath(ancestors) };
    }

    private static string NameOf(NW.ModelItem item)
        => !string.IsNullOrEmpty(item.DisplayName) ? item.DisplayName : item.ClassDisplayName ?? "";
}
#endif
