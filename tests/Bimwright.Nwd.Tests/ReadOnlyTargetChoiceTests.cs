using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// EIP fork: with two Navisworks open, a read-only gateway can still choose which one to read. EIP's launcher starts the
/// server with fixed arguments, so --target pid:&lt;n&gt; can't pin one; nwd_switch_target stays under --read-only and
/// changes only the binding, never a model.
/// </summary>
public sealed class ReadOnlyTargetChoiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nwd-ro-target-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<int, ProcessProbe> _processes = new();

    public ReadOnlyTargetChoiceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private void Write(int pid, int year)
    {
        var start = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc).AddMinutes(pid);
        _processes[pid] = new ProcessProbe(ProcessState.Alive, start);
        File.WriteAllText(Path.Combine(_dir, $"navis-{year}-{pid}.json"), $$"""
        { "schema_version": 3, "host_app": "navisworks", "host_year": {{year}}, "pid": {{pid}},
          "process_start_utc": "{{start:O}}", "transport": "tcp",
          "target_id": "navis-{{year}}-{{pid}}", "navisworks_year": {{year}}, "process_id": {{pid}},
          "host_product": "Manage", "port": 1, "auth_token": "token",
          "last_heartbeat_utc": "{{DateTimeOffset.UtcNow.UtcDateTime:O}}" }
        """);
    }

    private PluginClient Client(bool readOnly = true) => new(
        new NwdMcpConfig { DescriptorDirectory = _dir, ReadOnly = readOnly, TimeoutMs = 3000 },
        pid => _processes.TryGetValue(pid, out var p) ? p : new ProcessProbe(ProcessState.Gone, null),
        _ => null);

    [Fact]
    public void ReadOnly_KeepsTheSwitch_ButNoWrite()
    {
        var names = Program.ResolveToolMethodsForRegistration(new NwdMcpConfig { Toolsets = new() { "all" }, ReadOnly = true, EnableSendCode = true })
            .Select(m => m.GetCustomAttributes(typeof(ModelContextProtocol.Server.McpServerToolAttribute), false)
                .Cast<ModelContextProtocol.Server.McpServerToolAttribute>().Single().Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("nwd_switch_target", names);
        Assert.Contains("nwd_list_available_targets", names);
        foreach (var write in new[] { "nwd_hide_items", "nwd_save_viewpoint", "nwd_open_file", "nwd_import_model", "nwd_send_code" })
            Assert.DoesNotContain(write, names);
    }

    [Fact]
    public async Task TwoOpen_ReadOnly_TheAgentChoosesOne_AndCanMoveToTheOther()
    {
        Write(1, 2027); Write(2, 2027);
        var client = Client();
        var ex = await Assert.ThrowsAsync<NwdGatewayException>(() => client.SendAsync("get_document_info", new JObject(), CancellationToken.None));
        Assert.Equal("AMBIGUOUS_TARGET", ex.Code); // nothing sent until the agent chooses

        var chosen = JObject.Parse(await new MetaTools(client).SwitchTarget("pid:2"));
        Assert.NotEqual(false, (bool?)chosen["ok"]);
        Assert.True((bool?)chosen["read_only"]);
        Assert.Null(chosen["document_next_step"]); // no "verify before writes" for a read-only gateway
        Assert.Equal(2, (int?)client.CurrentTargetState()["bound_pid"]);

        // Leaving an explicitly chosen, live instance still needs rebind=true, as upstream.
        var refused = JObject.Parse(await new MetaTools(client).SwitchTarget("pid:1"));
        Assert.Equal("TARGET_REBIND_REQUIRED", (string?)refused["error"]?["code"]);
        JObject.Parse(await new MetaTools(client).SwitchTarget("pid:1", rebind: true));
        Assert.Equal(1, (int?)client.CurrentTargetState()["bound_pid"]);
    }

    [Fact]
    public async Task AWritableGateway_StillAsksToVerifyBeforeWrites()
    {
        Write(1, 2027); Write(2, 2027);
        var chosen = JObject.Parse(await new MetaTools(Client(readOnly: false)).SwitchTarget("pid:2"));
        Assert.Null(chosen["read_only"]);
        Assert.NotNull(chosen["document_next_step"]);
    }
}
