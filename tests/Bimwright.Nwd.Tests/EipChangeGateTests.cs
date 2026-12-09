using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Security;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// EIP fork (DEC-0135): the plug-in asks the person, through the EIP Tools Store, before every change, whichever client
/// sends it. Only EIP's three changes can be approved; every other write is refused; without a Tools Store that checks the
/// licence first, nothing changes.
/// </summary>
public sealed class EipChangeGateTests
{
#pragma warning disable CA1416
    private static readonly MachinePolicy Writable = MachinePolicy.FromValue(0, RegistryValueKind.DWord);
    private static readonly MachinePolicy ReadOnly = MachinePolicy.FromValue(1, RegistryValueKind.DWord);
#pragma warning restore CA1416

    private sealed class Command : INwdCommand
    {
        public Command(string name, bool readOnly) { Name = name; IsReadOnly = readOnly; }
        public string Name { get; }
        public bool IsReadOnly { get; }
        public NwdCommandResult Execute(NwdCommandContext context, JObject parameters) => throw new NotSupportedException();
    }

    private sealed class FakeBroker : IEipBroker
    {
        public string? Answer = """{"ok":true,"approval":"pending","checked":true}""";
        public readonly List<JObject> Requests = new();
        public string? Request(string json)
        {
            var r = JObject.Parse(json);
            Requests.Add(r);
            return r.Value<string>("op") == "ai-event" ? """{"ok":true}""" : Answer;
        }
        public IEnumerable<JObject> Asked => Requests.Where(r => r.Value<string>("op") == "approval");
        public IEnumerable<string?> Events => Requests.Where(r => r.Value<string>("op") == "ai-event").Select(r => r.Value<string>("outcome"));
    }

    private static EipChangeGate Gate(FakeBroker broker, MachinePolicy? policy = null) =>
        new(broker, () => policy ?? Writable, "DOMAIN\\alice", "DESKTOP-TEST");

    private static readonly Command Hide = new("hide_items", false);
    private static JObject Ids(params string[] ids) => new() { ["item_ids"] = new JArray(ids), ["hide"] = true };

    [Fact]
    public void Reads_AndViewOnlyCommands_PassWithoutAsking()
    {
        var broker = new FakeBroker();
        var gate = Gate(broker);
        Assert.Null(gate.Check(new Command("get_model_tree", true), null, "claude-ai", "Dummy01.nwd").Refusal);
        Assert.Null(gate.Check(new Command("goto_viewpoint", false), null, "claude-ai", "Dummy01.nwd").Refusal);
        Assert.Null(gate.Check(null, null, "claude-ai", null).Refusal); // unknown: the dispatcher answers
        Assert.Empty(broker.Requests);
    }

    [Fact]
    public void UnderAReadOnlyPolicy_TheDispatcherStillRefuses_AndNobodyIsAsked()
    {
        var broker = new FakeBroker();
        var outcome = Gate(broker, ReadOnly).Check(Hide, Ids("a"), "claude-ai", "Dummy01.nwd");
        Assert.Null(outcome.Refusal);
        Assert.False(outcome.Approved);
        Assert.Empty(broker.Requests);
    }

    [Theory]
    [InlineData("send_code")]
    [InlineData("open_file")]
    [InlineData("import_model")]
    [InlineData("run_baked_tool")]
    [InlineData("apply_bake")]
    public void EveryOtherWrite_IsRefused_WithoutAsking(string name)
    {
        var broker = new FakeBroker();
        var refusal = Gate(broker).Check(new Command(name, false), new JObject(), "claude-ai", "Dummy01.nwd").Refusal;
        Assert.Equal("EIP_NEVER", refusal!.Code);
        Assert.Contains("no setting allows it", refusal.Message); // DEC-0138: not a switch anyone can turn on
        Assert.Empty(broker.Asked);
        Assert.Equal(new[] { "refused-never" }, broker.Events);
    }

    [Fact]
    public void AChange_IsAsked_ThenRuns_OnceApproved_AndIsAudited()
    {
        var broker = new FakeBroker();
        var gate = Gate(broker);
        var first = gate.Check(Hide, Ids("a", "b"), "claude-ai", "Dummy01.nwd");
        Assert.Equal("APPROVAL_PENDING", first.Refusal!.Code);
        Assert.Contains("EIP Tools Store on DESKTOP-TEST", first.Refusal.Message);
        var asked = Assert.Single(broker.Asked);
        Assert.Equal("nwd-mcp", asked.Value<string>("toolId"));
        Assert.Equal("hide_items", asked.Value<string>("tool"));
        Assert.Equal("Dummy01.nwd", asked.Value<string>("document"));
        Assert.Equal("Hide 2 items in the view", asked.Value<string>("summary"));
        Assert.Equal(64, asked.Value<string>("key")!.Length);

        broker.Answer = """{"ok":true,"approval":"approved","checked":true}""";
        var retry = gate.Check(Hide, Ids("a", "b"), "claude-ai", "Dummy01.nwd");
        Assert.Null(retry.Refusal);
        Assert.True(retry.Approved);
        gate.Ran(retry);
        Assert.Equal(new[] { "sent" }, broker.Events);
    }

    [Theory]
    [InlineData("""{"ok":true,"approval":"denied","checked":true}""", "APPROVAL_DENIED")]
    [InlineData("""{"ok":true,"approval":"refused","reason":"Your organisation lets AI apps only read through this tool.","checked":true}""", "EIP_NOT_ALLOWED")]
    [InlineData("""{"ok":true,"approval":"approved"}""", "EIP_UNAVAILABLE")] // an older Tools Store, which didn't check the licence
    [InlineData("""{"ok":false,"error":"This EIP agent can't ask for approvals: changes need the EIP Tools Store, running and signed in."}""", "EIP_UNAVAILABLE")]
    [InlineData(null, "EIP_UNAVAILABLE")] // no Tools Store, or not EIP's
    [InlineData("not json", "EIP_UNAVAILABLE")]
    public void AnythingButAnApprovalFromAToolsStoreThatChecked_RefusesTheChange(string? answer, string code)
    {
        var outcome = Gate(new FakeBroker { Answer = answer }).Check(Hide, Ids("a"), "claude-ai", "Dummy01.nwd");
        Assert.Equal(code, outcome.Refusal!.Code);
        if (code == "EIP_UNAVAILABLE") Assert.Contains("A portable copy can't approve changes", outcome.Refusal.Message); // DEC-0139
        Assert.False(outcome.Approved);
    }

    [Fact]
    public void TheKey_IsThisExactRequest_WhateverTheKeyOrder()
    {
        var gate = Gate(new FakeBroker());
        var a = JObject.Parse("""{"item_ids":["x","y"],"hide":true}""");
        var b = JObject.Parse("""{"hide":true,"item_ids":["x","y"]}""");
        Assert.Equal(gate.KeyOf("hide_items", a, "Dummy01.nwd"), gate.KeyOf("hide_items", b, "Dummy01.nwd"));
        Assert.NotEqual(gate.KeyOf("hide_items", a, "Dummy01.nwd"), gate.KeyOf("hide_items", a, "Dummy02.nwd"));
        Assert.NotEqual(gate.KeyOf("hide_items", a, "Dummy01.nwd"), gate.KeyOf("hide_items", JObject.Parse("""{"item_ids":["y","x"],"hide":true}"""), "Dummy01.nwd"));
        Assert.NotEqual(gate.KeyOf("hide_items", a, null), new EipChangeGate(new FakeBroker(), () => Writable, "DOMAIN\\bob", "PC").KeyOf("hide_items", a, null));
    }

    [Fact]
    public void ThePlugInsActList_IsTheEipPackagesActList()
    {
        // eip/make_eip_package.py: ACT = ["nwd_hide_items", …], the server's tool names for these commands.
        var script = File.ReadAllText(Path.Combine(Root(), "eip", "make_eip_package.py"));
        var act = Regex.Match(script, @"^ACT = \[(?<list>[^\]]*)\]", RegexOptions.Multiline).Groups["list"].Value;
        var tools = Regex.Matches(act, "\"nwd_(?<name>[a-z_]+)\"").Select(m => m.Groups["name"].Value).OrderBy(n => n);
        Assert.Equal(EipChangeGate.Act.OrderBy(n => n), tools);
    }

    [Fact]
    public void EveryPlugInCommand_PassesIsAskedOrIsRefused_AsThePackageClassesIt()
    {
        // The other way round from the act list: nothing the package calls a read may be refused here.
        var script = File.ReadAllText(Path.Combine(Root(), "eip", "make_eip_package.py"));
        string[] List(string name) => Regex.Matches(
                Regex.Match(script, "^" + name + @" = \[(?<list>[^\]]*)\]", RegexOptions.Multiline | RegexOptions.Singleline).Groups["list"].Value,
                "\"nwd_(?<name>[a-z_]+)\"")
            .Select(m => m.Groups["name"].Value).ToArray();
        var read = List("READ");
        var never = List("NEVER");
        Assert.NotEmpty(read);
        Assert.NotEmpty(never);

        foreach (var info in NwdCommandCatalog.All)
        {
            var broker = new FakeBroker();
            var outcome = Gate(broker).Check(new Command(info.Name, info.IsReadOnly), new JObject(), "claude-ai", "Dummy01.nwd");
            if (read.Contains(info.Name))
            {
                Assert.True(outcome.Refusal == null, info.Name + " is a read in the package but the plug-in refuses it");
                Assert.Empty(broker.Asked);
            }
            else if (EipChangeGate.Act.Contains(info.Name)) Assert.Equal("APPROVAL_PENDING", outcome.Refusal!.Code);
            else
            {
                Assert.True(info.IsReadOnly == false, info.Name + " isn't in the package's READ list");
                Assert.Equal("EIP_NEVER", outcome.Refusal!.Code);
                // a server tool of the same name is never in the package too (apply_bake is accept_bake_suggestion)
                if (info.Name != "apply_bake") Assert.Contains(info.Name, never);
            }
        }
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "eip", "make_eip_package.py"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
