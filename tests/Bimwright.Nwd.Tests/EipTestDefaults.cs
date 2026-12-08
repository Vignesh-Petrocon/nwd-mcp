using System.Runtime.CompilerServices;
using Bimwright.Nwd.Shared.Security;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// EIP fork: transports made by the tests never reach this computer's real EIP Tools Store. Their gate has no Tools Store,
/// so a write is refused (EIP_UNAVAILABLE), as on a computer without one.
/// </summary>
internal static class EipTestDefaults
{
    private sealed class NoToolsStore : IEipBroker { public string? Request(string json) => null; }

    [ModuleInitializer]
    internal static void NoRealToolsStore() =>
        EipChangeGate.Default = () => new EipChangeGate(new NoToolsStore(), MachinePolicy.Read, @"TEST\user", "TEST-PC");
}
