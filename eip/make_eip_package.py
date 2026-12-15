"""Builds the EIP "MCP server" package of this fork (see eip/README.md).

Usage: python -I eip/make_eip_package.py <server-publish-dir> <out.zip> <year>=<plugin-output-dir> [...]
       e.g. 2027=src/plugin-navis27/bin/Release/net48
"""
import hashlib, json, os, sys, zipfile

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
VERSION = "2.5.12"  # EIP's version of the package: the bundle's AppVersion, the same as the version uploaded to EIP
SERIES = {2022: 19, 2023: 20, 2024: 21, 2025: 22, 2026: 23, 2027: 24}  # Navisworks Nw series by year

server_dir, out = sys.argv[1], sys.argv[2]
years = {}
for arg in sys.argv[3:]:
    y, d = arg.split("=", 1)
    years[int(y)] = d

# EIP's "Read and act" (eip-platform DEC-0133, DEC-0135): with IT's NwdMcp policy at ReadOnly=1 the server and the add-in
# stay read-only, as before. Otherwise the add-in asks the person, through the EIP Tools Store, before each change, from
# any client ("approval": "addin", src/shared/Security/EipChangeGate.cs, whose Act list a test keeps equal to ACT below).
# EIP's launcher still refuses the never tools and checks the licence, and leaves the asking to the add-in.
READ = [  # exactly what this fork's read-only mode keeps: the tools annotated ReadOnly, and nwd_switch_target (DEC-0129)
    "nwd_batch_get_properties", "nwd_clear_selection", "nwd_create_bake_issue_draft", "nwd_execute_search_set",
    "nwd_find_items", "nwd_find_items_by_name", "nwd_get_current_selection", "nwd_get_current_target",
    "nwd_get_current_viewpoint", "nwd_get_document_info", "nwd_get_item_properties", "nwd_get_model_statistics",
    "nwd_get_model_tree", "nwd_get_report_history", "nwd_get_selection_set_items", "nwd_goto_viewpoint",
    "nwd_health_check", "nwd_list_available_targets", "nwd_list_bake_suggestions", "nwd_list_baked_tools",
    "nwd_list_recent_files", "nwd_list_sets", "nwd_list_viewpoints", "nwd_report_task_result",
    "nwd_select_items_by_search", "nwd_switch_target",
    "nwd_list_clash_tests", "nwd_get_clash_results",  # Clash Detective, read-only: never runs a test
]
ACT = ["nwd_hide_items", "nwd_unhide_all", "nwd_save_viewpoint"]  # changes to the open model, each one approved
NEVER = ["nwd_open_file", "nwd_import_model", "nwd_send_code", "nwd_run_baked_tool",
         "nwd_accept_bake_suggestion", "nwd_dismiss_bake_suggestion"]

manifest = {
    "schemaVersion": 2,
    "start": "server/Bimwright.Nwd.Server.exe",
    "args": [],
    "transport": "stdio",
    "env": {"BIMWRIGHT_NWD_NO_UPDATE_CHECK": "1"},
    "readOnly": {"machinePolicy": {"key": "HKLM\\Software\\Policies\\NwdMcp", "value": "ReadOnly", "equals": 1}},
    "act": {
        "policyAllows": 0,
        "approval": "addin",
        "dryRunArgument": None,  # nwd-mcp has no dry run (eip-platform DEC-0141): EIP offers no preview
        "tools": {**{t: "read" for t in READ}, **{t: "act" for t in ACT}, **{t: "never" for t in NEVER}},
    },
    "clients": ["claude-desktop", "claude-code", "vscode"],
}
blocks = "\n".join(
    f"""  <Components>
    <RuntimeRequirements OS="Win64" Platform="NAVMAN" SeriesMin="Nw{SERIES[y]}" SeriesMax="Nw{SERIES[y]}" />
    <ComponentEntry AppName="EIP.NwdMcp.Plugin.Navis{y % 100}" AppType="ManagedPlugin" ModuleName="./Contents/{y}/EIP.NwdMcp.Plugin.Navis{y % 100}.dll" />
  </Components>""" for y in sorted(years))
contents = f"""<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0" AppVersion="{VERSION}" AutodeskProduct="Navisworks" Name="EIP.NwdMcp" Description="nwd-mcp gateway plugin for Autodesk Navisworks Manage (EIP fork: machine policy, and each change approved through EIP)" ProductCode="{{4E1D7C2A-8B3F-4A6E-9C5D-2F7B0E8A1D34}}" UpgradeCode="{{7A2C9E4B-1D6F-4B8A-A3E5-6C0D9F2B7E18}}">
  <CompanyDetails Name="Bimwright" />
{blocks}
</ApplicationPackage>
"""

if os.path.exists(out):
    os.remove(out)
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("eip-mcp.json", json.dumps(manifest, indent=2))
    for f in sorted(os.listdir(server_dir)):
        if not f.endswith(".pdb") and os.path.isfile(os.path.join(server_dir, f)):
            z.write(os.path.join(server_dir, f), "server/" + f)
    bundle = "addin/EIP.NwdMcp.bundle"  # its own name: bimwright's own copy can sit beside it
    z.writestr(bundle + "/PackageContents.xml", contents)
    for y, d in sorted(years.items()):
        for f in sorted(os.listdir(d)):  # the DLLs only: no symbols, no satellite folders
            if f.endswith(".dll"):
                z.write(os.path.join(d, f), f"{bundle}/Contents/{y}/{f}")
    for f in ("LICENSE", "NOTICE"):
        if os.path.exists(os.path.join(REPO, f)):
            z.write(os.path.join(REPO, f), "server/" + f)
            z.write(os.path.join(REPO, f), bundle + "/" + f)

with zipfile.ZipFile(out) as z:
    names = z.namelist()
print(out, os.path.getsize(out), "bytes,", len(names), "files, sha256", hashlib.sha256(open(out, "rb").read()).hexdigest())
for n in names:
    print(" ", n)
