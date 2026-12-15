# EIP fork of nwd-mcp

This fork of [bimwright/nwd-mcp](https://github.com/bimwright/nwd-mcp) (Apache-2.0, 2.5.2) is published through EIP's
Tools Store as a Navisworks Manage "MCP server" tool (EIP decision DEC-0127, desktop MCP plan decision 9).

## What the fork changes

On branch `eip/machine-policy` from tag `v2.5.2` (see `NOTICE`):

- **A machine policy.** `HKLM\SOFTWARE\Policies\NwdMcp`, value `ReadOnly` (DWORD) = 1:
  - the server starts read-only and without `send_code`, whatever its flags, file or variables say;
  - the Navisworks plug-in refuses every write command and `send_code` (`POLICY_READ_ONLY`), whichever gateway sends
    them, so a server started by hand can't write either. It keeps the three view-only commands the server's own
    read-only mode keeps: `clear_selection`, `select_items_by_search` and `goto_viewpoint`;
  - the plug-in reads it on every command, so IT's change applies without restarting Navisworks;
  - a key that can't be read, or a value of the wrong type, fails closed to read-only.
- **No update lookup.** `BIMWRIGHT_NWD_NO_UPDATE_CHECK=1` (or `--no-update-check`) turns off the GitHub release lookup
  of `nwd_health_check(check_updates=true)`. It answers "not checked", and nothing leaves the computer.

Only administrators can write under `HKLM\SOFTWARE\Policies` (Group Policy, Intune). The policy is optional: where it
isn't set, EIP's launcher still starts the server, and every change needs the person's approval as below (EIP decision
DEC-0137). `ReadOnly=1` locks the computer read-only; a value EIP doesn't know, or can't read, refuses to start.

- **The person approves each change, from any client** (EIP decision DEC-0135, on branch `eip/machine-policy`). Unless the
  policy makes Navisworks read-only, the plug-in checks every write command before passing it to Navisworks, on the
  connection's own thread (`src/shared/Security/EipChangeGate.cs`):
  - EIP's three changes (`hide_items`, `unhide_all`, `save_viewpoint`) are asked of the person through the EIP Tools
    Store. The first call is refused with `APPROVAL_PENDING`; once the person allows it there, the same call runs, once.
    `APPROVAL_DENIED` and `EIP_NOT_ALLOWED` (the organisation, the licence or the computer doesn't allow changes) don't run;
  - every other write (`open_file`, `import_model`, `send_code`, baked tools) is refused with `EIP_NEVER`;
  - without the EIP Tools Store 1.11.0 or later running as the person, which checks the licence before asking, every
    write is refused with `EIP_UNAVAILABLE`. Only the installed Tools Store's own process is trusted on its pipe.

  So a client that reaches the plug-in without EIP's launcher (any program that reads the discovery file) is asked too.
  With no policy key at all, writes now need the same approval: they no longer run unasked.

- **Choosing between two open Navisworks, read-only.** Upstream drops `nwd_switch_target` under `--read-only` and
  expects `--target pid:<n>` at start. EIP's launcher starts the server with fixed arguments, so nothing could pin an
  instance, and with two Navisworks open every call returned AMBIGUOUS_TARGET. The fork keeps `nwd_switch_target` under
  read-only (`Program.ReadOnlySelectionTools`): it changes only which Navisworks the server reads, never a model, and
  its `verify=true` is one health check. Its answer says `"read_only": true` instead of asking to verify before writes.
- **Read-only Clash Detective tools** (eip-platform DEC-0154 follow-up). `nwd_list_clash_tests` and
  `nwd_get_clash_results` (`src/server/Tools/ClashTools.cs`, `src/shared/Handlers/ClashReader.cs`, shaped by the
  API-free `src/shared/Infrastructure/ClashReport.cs`) let EIP's assistant answer "is there any clash?". They read only
  getters of `DocumentClash.TestsData`: no `Tests*` method (each one edits, runs, compacts or resets tests), no
  transaction. A stale or never-run test is reported, never run. Both are annotated read-only, are commands the plug-in
  marks read-only (so `ReadOnly=1` and the change gate pass them), and are in the package's `READ` list. Answers are
  small for a pay-per-token model: counts first, pages of 10 (at most 50) cut at 5,000 characters of rows.
- **Its own identity**, so it can sit beside bimwright's own nwd-mcp on the same computer (`src/shared/EipIdentity.cs`):
  - the bundle is `EIP.NwdMcp.bundle`, with its own ProductCode and UpgradeCode;
  - the plug-in assemblies are `EIP.NwdMcp.Plugin.NavisNN`. With the same names as bimwright's, .NET Framework would
    hand one copy's already-loaded assembly to the other, so only one copy's code would run;
  - the Navisworks plug-ins use developer ID `EIPN` and show as "nwd-mcp (EIP)", so Navisworks loads both;
  - the plug-in writes its discovery file to `%LOCALAPPDATA%\Bimwright\nwd-mcp-eip`, and the server keeps its data
    there too, so EIP's server only ever finds EIP's plug-in.

## Building the EIP package (Navisworks Manage 2022–2027)

The plug-ins build against the `Speckle.Navisworks.API` NuGet package (no Navisworks needed); every year targets
.NET Framework 4.8.

```powershell
dotnet publish src/server/Bimwright.Nwd.Server.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o out/server
dotnet build src/plugin-navis27/Bimwright.Nwd.Plugin.Navis27.csproj -c Release
python -I eip/make_eip_package.py out/server out/nwd-mcp-2.5.12-eip.zip 2027=src/plugin-navis27/bin/Release/net48
```

The EIP package carries every year, 2022–2027: build each `plugin-navisNN` project the
same way and pass one `<year>=<plugin output>` pair per year. Each year's DLLs go to `Contents/<year>/`, with one NAVMAN
block per year (`Nw19`–`Nw24`). Only 2027 has run live in Navisworks; upstream has run 2025.

The package:
- `eip-mcp.json` starts `server/Bimwright.Nwd.Server.exe` over stdio, with `BIMWRIGHT_NWD_NO_UPDATE_CHECK=1`,
  `readOnly.machinePolicy` on the key above, and an `act` section (schema 2): `"approval": "addin"`, no dry run
  (`"dryRunArgument": null`), and every tool classed read, act or never. It sets no read-only variable: that would
  make EIP's launcher start it read-only and the act section would never apply;
- the script's `VERSION` is the package's EIP version, which the bundle carries as its AppVersion;
- `addin/EIP.NwdMcp.bundle` is a plain bundle, with no `eip-plugin.json`: Navisworks has no EIP loader, so EIP places
  it in ApplicationPlugins and its launcher is the licence gate;
- LICENSE and NOTICE travel with both halves.
