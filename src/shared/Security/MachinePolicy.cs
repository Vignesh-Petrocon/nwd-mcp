// EIP fork: a machine policy that makes nwd-mcp read-only on this computer.
//
// HKLM\SOFTWARE\Policies\NwdMcp, value ReadOnly (DWORD) = 1: the server starts read-only whatever its flags say, and
// the Navisworks plug-in refuses every write command and send_code, even from a gateway started by hand. Only
// administrators can write under HKLM\SOFTWARE\Policies (Group Policy, Intune). A key that exists but can't be read,
// or a ReadOnly value of the wrong type, fails closed to read-only. ReadOnly = 0, or no key, changes nothing.
using System;
using System.Collections.Generic;
using Microsoft.Win32;

#pragma warning disable CA1416 // the registry is read only on Windows (checked in Read); FromValue compares an enum

namespace Bimwright.Nwd.Shared.Security;

public enum MachinePolicyState { NotSet, ReadOnly, Unreadable }

public sealed class MachinePolicy
{
    public const string KeyPath = @"SOFTWARE\Policies\NwdMcp";
    public const string ValueName = "ReadOnly";
    public static string Display => @"HKLM\" + KeyPath + " " + ValueName;

    public static readonly MachinePolicy None = new MachinePolicy(MachinePolicyState.NotSet, "no machine policy");

    /// <summary>
    /// Commands that change only the view or the selection, never the model: the same three the server keeps in its
    /// own read-only mode (README, "Read-Only Mode").
    /// </summary>
    public static readonly ISet<string> ViewOnlyCommands =
        new HashSet<string>(StringComparer.Ordinal) { "clear_selection", "select_items_by_search", "goto_viewpoint" };

    public MachinePolicy(MachinePolicyState state, string detail) { State = state; Detail = detail; }

    public MachinePolicyState State { get; }
    public string Detail { get; }
    public bool ForcesReadOnly => State != MachinePolicyState.NotSet;

    public string RefusalMessage(string command) =>
        $"{command} is refused: read-only is enforced by this computer's policy ({Detail}); ask your IT administrator. Nothing ran.";

    /// <summary>True when the policy refuses this command (a write, or send_code), given whether it only reads.</summary>
    public bool Refuses(string command, bool isReadOnly) =>
        ForcesReadOnly && (command == "send_code" || (!isReadOnly && !ViewOnlyCommands.Contains(command)));

    /// <summary>Reads the policy from the 64-bit HKLM view. Never throws.</summary>
    public static MachinePolicy Read()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return None;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(KeyPath, false);
            if (key == null) return None;
            var value = key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return FromValue(value, value == null ? (RegistryValueKind?)null : key.GetValueKind(ValueName));
        }
        catch (Exception e)
        {
            return new MachinePolicy(MachinePolicyState.Unreadable, Display + " could not be read (" + e.GetType().Name + ")");
        }
    }

    /// <summary>The rule, apart from the registry so it can be tested anywhere.</summary>
    public static MachinePolicy FromValue(object? value, RegistryValueKind? kind)
    {
        if (value == null) return None;
        if (kind != RegistryValueKind.DWord || !(value is int i))
            return new MachinePolicy(MachinePolicyState.Unreadable, Display + " is not a DWORD");
        if (i == 0) return None;
        if (i == 1) return new MachinePolicy(MachinePolicyState.ReadOnly, Display + " = 1");
        return new MachinePolicy(MachinePolicyState.Unreadable, Display + " = " + i + ", expected 0 or 1");
    }
}
