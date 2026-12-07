// EIP fork: this build's own identity, so it never collides with bimwright's nwd-mcp on the same computer.
//
// Both can be installed side by side in ApplicationPlugins. They differ in:
// - the bundle (EIP.NwdMcp.bundle, its own ProductCode) and the plug-in assemblies (EIP.NwdMcp.Plugin.NavisNN): .NET
//   Framework hands back an already-loaded assembly of the same name, so with equal names only one copy's code would run;
// - the Navisworks plug-in IDs (developer ID EIPN), so Navisworks loads both;
// - the discovery folder, so EIP's server only ever finds and talks to EIP's plug-in.
using System;
using System.IO;

namespace Bimwright.Nwd.Shared;

public static class EipIdentity
{
    /// <summary>Navisworks developer ID of this build's plug-ins (bimwright's is BMWR).</summary>
    public const string DeveloperId = "EIPN";

    /// <summary>The folder under %LOCALAPPDATA%\Bimwright for this build's discovery files and server data.</summary>
    public const string DataFolder = "nwd-mcp-eip";

    /// <summary>%LOCALAPPDATA%\Bimwright\nwd-mcp-eip: where this build's plug-in writes its discovery file.</summary>
    public static string DataDirectory(string localAppData) => Path.Combine(localAppData, "Bimwright", DataFolder);
}
