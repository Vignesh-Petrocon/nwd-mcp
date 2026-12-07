using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Security;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// EIP fork: HKLM\SOFTWARE\Policies\NwdMcp ReadOnly = 1 makes nwd-mcp read-only on the computer: the server starts
/// read-only whatever it is told, and the plug-in refuses writes and send_code from any gateway.
/// </summary>
public sealed class MachinePolicyTests
{
#pragma warning disable CA1416
    private static readonly MachinePolicy On = MachinePolicy.FromValue(1, RegistryValueKind.DWord);

    [Theory]
    [InlineData(null, null, MachinePolicyState.NotSet)]
    [InlineData(0, RegistryValueKind.DWord, MachinePolicyState.NotSet)]
    [InlineData(1, RegistryValueKind.DWord, MachinePolicyState.ReadOnly)]
    [InlineData(2, RegistryValueKind.DWord, MachinePolicyState.Unreadable)]
    [InlineData("1", RegistryValueKind.String, MachinePolicyState.Unreadable)]
    public void The_value_decides_the_state(object? value, RegistryValueKind? kind, MachinePolicyState expected)
        => Assert.Equal(expected, MachinePolicy.FromValue(value, kind).State);
#pragma warning restore CA1416

    [Theory]
    [InlineData("hide_items", false, true)]
    [InlineData("save_viewpoint", false, true)]
    [InlineData("open_file", false, true)]
    [InlineData("send_code", false, true)]
    [InlineData("list_viewpoints", true, false)]
    [InlineData("clear_selection", false, false)]        // view-only, as in the server's own read-only mode
    [InlineData("select_items_by_search", false, false)]
    [InlineData("goto_viewpoint", false, false)]
    public void The_policy_refuses_writes_and_send_code(string command, bool isReadOnly, bool refused)
    {
        Assert.Equal(refused, On.Refuses(command, isReadOnly));
        Assert.False(MachinePolicy.None.Refuses(command, isReadOnly));
    }

    [Fact]
    public void The_plugin_refuses_a_write_before_its_handler_runs()
    {
        var runs = 0;
        var write = new Cmd("hide_items", false, () => runs++);
        var read = new Cmd("list_viewpoints", true, () => runs++);
        var dispatcher = new CommandDispatcher(new INwdCommand[] { write, read }.ToDictionary(c => c.Name), 1 << 20, () => On);

        var refused = dispatcher.Dispatch(new NwdCommandContext(), new NwdCommandEnvelope { Command = "hide_items" });
        Assert.False(refused.Ok);
        Assert.Equal("POLICY_READ_ONLY", refused.Error!.Code);
        Assert.Contains("ask your IT administrator", refused.Error.Message);
        Assert.Equal(0, runs);

        Assert.True(dispatcher.Dispatch(new NwdCommandContext(), new NwdCommandEnvelope { Command = "list_viewpoints" }).Ok);
        Assert.Equal(1, runs);
    }

    [Fact]
    public void The_server_starts_read_only_without_send_code_whatever_its_flags_say()
    {
        var config = NwdMcpConfig.Load(new[] { "--read-only", "false", "--enable-send-code" }, On);
        Assert.True(config.ReadOnly);
        Assert.False(config.EnableSendCode);

        var free = NwdMcpConfig.Load(new[] { "--enable-send-code" }, MachinePolicy.None);
        Assert.False(free.ReadOnly);
        Assert.True(free.EnableSendCode);
    }

    [Fact]
    public void No_update_check_is_set_by_its_flag()
    {
        Assert.True(NwdMcpConfig.Load(new[] { "--no-update-check" }, MachinePolicy.None).NoUpdateCheck);
        Assert.False(NwdMcpConfig.Load(Array.Empty<string>(), MachinePolicy.None).NoUpdateCheck);
    }

    [Fact]
    public async Task With_the_update_check_off_nothing_is_requested()
    {
        var handler = new CountingHandler();
        var check = new ReleaseUpdateCheck(new System.Net.Http.HttpClient(handler));
        ReleaseUpdateCheck.Disabled = true;
        try
        {
            var result = await check.CheckAsync(new JObject(), null, CancellationToken.None);
            Assert.Equal("not_checked", (string?)result["status"]);
            Assert.Equal("update_check_disabled_on_this_computer", (string?)result["lookup_reason"]);
            Assert.Equal(0, handler.Requests);
        }
        finally { ReleaseUpdateCheck.Disabled = false; }
    }

    private sealed class CountingHandler : System.Net.Http.HttpMessageHandler
    {
        public int Requests;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    private sealed class Cmd(string name, bool isReadOnly, Action run) : INwdCommand
    {
        public string Name => name;
        public bool IsReadOnly => isReadOnly;
        public NwdCommandResult Execute(NwdCommandContext context, JObject parameters)
        {
            run();
            return NwdCommandResult.Success(Guid.Empty, new JObject(), new NwdResponseMeta());
        }
    }
}
