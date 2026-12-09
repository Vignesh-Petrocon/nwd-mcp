// EIP fork (EIP decision DEC-0135): the person approves every change an AI app makes through this plug-in.
//
// Any program running as the person can read the discovery file and drive this plug-in over TCP, so the approval
// can't live in EIP's launcher alone. Unless IT's policy makes Navisworks read-only (then the dispatcher refuses every
// write), each write command is checked here, on the connection's own thread, before it is passed to Navisworks:
// - the three changes EIP allows (hide or show items, show all, save a viewpoint) are asked of the person through the
//   EIP Tools Store: the first call is refused with "waiting for approval", and once the person allows it there, the
//   same call again runs, once;
// - every other write (opening or importing files, send_code, baked tools) is refused, as in EIP's package (D4);
// - without an EIP Tools Store that checks the licence first (1.11.0 or later, running as this person), nothing changes.
// The Tools Store decides whether the organisation, the licence and the computer allow changes at all; the pipe it
// answers on can ask, never approve.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Security;

/// <summary>The EIP Tools Store's licence pipe: one JSON line out, one back; null when it can't be reached or isn't EIP's.</summary>
public interface IEipBroker
{
    string? Request(string json);
}

public sealed class EipChangeGate
{
    /// <summary>This server's tool id on EIP: its licence, and its approvals in the Tools Store.</summary>
    public const string ToolId = "nwd-mcp";

    /// <summary>The changes a person may approve: the act list of EIP's package (eip/make_eip_package.py).</summary>
    public static readonly ISet<string> Act = new HashSet<string>(StringComparer.Ordinal) { "hide_items", "unhide_all", "save_viewpoint" };

    private readonly IEipBroker _broker;
    private readonly Func<MachinePolicy> _policy;
    private readonly string _user;
    private readonly string _computer;

    public EipChangeGate(IEipBroker broker, Func<MachinePolicy> policy, string user, string computer)
    {
        _broker = broker;
        _policy = policy;
        _user = user;
        _computer = computer;
    }

    /// <summary>The gate each transport starts with: this computer's Tools Store (tests set a fake).</summary>
    public static Func<EipChangeGate> Default { get; set; } = ForThisComputer;

    public static EipChangeGate ForThisComputer() =>
        new EipChangeGate(new EipBrokerPipe(), MachinePolicy.Read, Environment.UserDomainName + "\\" + Environment.UserName, Environment.MachineName);

    /// <summary>What happened at the gate: a refusal to answer with, or the go-ahead (and whether to report the run).</summary>
    public sealed class Outcome
    {
        public NwdError? Refusal { get; set; }
        /// <summary>The person approved this call: once it has run, EIP's audit hears it was sent.</summary>
        public bool Approved { get; set; }
        public string? Command { get; set; }
        public string? Client { get; set; }
        public string? Document { get; set; }
    }

    /// <summary>
    /// Checks one command before it is passed to Navisworks. <paramref name="command"/> is the handler's own name (not the
    /// envelope's spelling, which the registry matches without case). Null command: unknown, the dispatcher answers.
    /// </summary>
    public Outcome Check(INwdCommand? command, JObject? parameters, string? client, string? document)
    {
        var go = new Outcome();
        if (command == null) return go;
        var name = command.Name;
        if (_policy().ForcesReadOnly) return go; // the dispatcher refuses every write, as before
        if (name != "send_code" && (command.IsReadOnly || MachinePolicy.ViewOnlyCommands.Contains(name))) return go;

        client = Clip(string.IsNullOrWhiteSpace(client) ? "an AI app" : client!, 80);
        document = string.IsNullOrWhiteSpace(document) ? null : Clip(document!, 260);
        go.Command = name; go.Client = client; go.Document = document;

        if (!Act.Contains(name))
        {
            Event(name, document, client, "refused-never");
            go.Refusal = new NwdError { Code = "EIP_NEVER", Message = $"{name} is never available to AI apps through EIP: no setting allows it. Nothing ran. " +
                "Ask the person to do it themselves in Navisworks. You can still read the model." };
            return go;
        }

        var request = new JObject
        {
            ["op"] = "approval",
            ["key"] = KeyOf(name, parameters, document),
            ["toolId"] = ToolId,
            ["tool"] = name,
            ["document"] = document,
            ["client"] = client,
            ["summary"] = Summary(name, parameters),
        };
        JObject? reply = null;
        try { reply = _broker.Request(request.ToString(Formatting.None)) is { } line ? JObject.Parse(line) : null; }
        catch (JsonException) { }
        if (reply == null || reply.Value<bool?>("checked") != true)
        {
            go.Refusal = new NwdError
            {
                Code = "EIP_UNAVAILABLE",
                // eip-platform DEC-0139: only the installed Tools Store can approve, so a portable copy, or the console agent, isn't enough.
                Message = $"{name} didn't run: a change needs the EIP Tools Store (1.11.0 or later), installed with its Setup, running and signed in on {_computer}, " +
                          "to check the licence and ask the person. A portable copy can't approve changes. Nothing ran. You can still read the model.",
            };
            return go;
        }
        switch (reply.Value<string>("approval"))
        {
            case "approved":
                go.Approved = true;
                return go;
            case "denied":
                go.Refusal = new NwdError { Code = "APPROVAL_DENIED", Message = $"The person denied {name} in the EIP Tools Store, so it didn't run. The same request stays denied for up to 10 minutes; after that, sending it again asks the person again." };
                return go;
            case "refused":
                go.Refusal = new NwdError { Code = "EIP_NOT_ALLOWED", Message = $"EIP didn't run {name}: {reply.Value<string>("reason")} You can still read the model." };
                return go;
            default:
                go.Refusal = new NwdError
                {
                    Code = "APPROVAL_PENDING",
                    Message = $"Waiting for the person's approval of {name} in the EIP Tools Store on {_computer}. Nothing ran yet. " +
                              "Ask them to approve it there, then try exactly the same request again.",
                };
                return go;
        }
    }

    /// <summary>After an approved call ran: EIP's audit log hears it was sent to Navisworks.</summary>
    public void Ran(Outcome outcome)
    {
        if (outcome.Approved && outcome.Command != null) Event(outcome.Command, outcome.Document, outcome.Client ?? "an AI app", "sent");
    }

    private void Event(string tool, string? document, string client, string outcome)
    {
        try
        {
            _broker.Request(new JObject
            {
                ["op"] = "ai-event", ["toolId"] = ToolId, ["tool"] = tool, ["document"] = document, ["client"] = client, ["outcome"] = outcome,
            }.ToString(Formatting.None));
        }
        catch (Exception) { /* the audit never stops the answer */ }
    }

    /// <summary>This exact request: tool id, Windows user, command, its parameters as canonical JSON, and the document.</summary>
    public string KeyOf(string command, JObject? parameters, string? document)
    {
        var text = $"{ToolId}\n{_user}\n{command}\n{Canonical(parameters)}\n{document}";
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text)).Select(b => b.ToString("X2")));
    }

    /// <summary>JSON with object keys sorted at every level and no spaces, so key order never changes the request.</summary>
    public static string Canonical(JToken? token) => Sorted(token)?.ToString(Formatting.None) ?? "null";

    private static JToken? Sorted(JToken? token) => token switch
    {
        null => null,
        JObject o => new JObject(o.Properties().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new JProperty(p.Name, Sorted(p.Value)))),
        JArray a => new JArray(a.Select(Sorted)),
        _ => token.DeepClone(),
    };

    /// <summary>What the person reads: the change in words, from what Navisworks will be asked to do.</summary>
    public static string Summary(string command, JObject? p)
    {
        switch (command)
        {
            case "hide_items":
                var count = (p?["item_ids"] as JArray)?.Count ?? 0;
                var hide = p?.Value<bool?>("hide") ?? true;
                return $"{(hide ? "Hide" : "Show")} {count} item{(count == 1 ? "" : "s")} in the view";
            case "unhide_all":
                return "Show every hidden item in the view";
            case "save_viewpoint":
                return $"Save the current view as the viewpoint \"{Clip(p?.Value<string>("name") ?? "", 80)}\"";
            default:
                return command;
        }
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";
}

/// <summary>
/// The EIP Tools Store's pipe, <c>EIP.Licensing.&lt;user&gt;</c>. Only the installed Tools Store's own process counts: any
/// program running as the person could open a pipe of that name and answer "approved", so the server's process is
/// checked against the Tools Store's install path. A program that replaces EIP's installed files is beyond any check made
/// as the same person.
/// </summary>
public sealed class EipBrokerPipe : IEipBroker
{
    private static readonly TimeSpan ConnectWithin = TimeSpan.FromSeconds(2), AnswerWithin = TimeSpan.FromSeconds(10);

    public static string PipeName => "EIP.Licensing." + Environment.UserName;

    public static string ToolsStoreExe => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EIP.ToolsStore", "current", "EIP.ToolsStore.exe");

    public string? Request(string json)
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
            pipe.Connect((int)ConnectWithin.TotalMilliseconds);
            if (!IsToolsStore(pipe)) return null;
            var bytes = new UTF8Encoding(false).GetBytes(json + "\n");
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            var read = Task.Run(() => reader.ReadLine());
            return read.Wait(AnswerWithin) ? read.Result : null; // the pipe is closed on the way out, which ends the read
        }
        catch (Exception) { return null; }
    }

    private static bool IsToolsStore(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid)) return false;
        using var server = Process.GetProcessById((int)pid);
        var path = server.MainModule?.FileName;
        return path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(ToolsStoreExe), StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);
}
