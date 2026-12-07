"""Builds the EIP "MCP server" package of this fork (see eip/README.md).

Usage: python -I eip/make_eip_package.py <server-publish-dir> <out.zip> <year>=<plugin-output-dir> [...]
       e.g. 2027=src/plugin-navis27/bin/Release/net48
"""
import hashlib, json, os, sys, zipfile

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
VERSION = "2.5.2"
SERIES = {2022: 19, 2023: 20, 2024: 21, 2025: 22, 2026: 23, 2027: 24}  # Navisworks Nw series by year

server_dir, out = sys.argv[1], sys.argv[2]
years = {}
for arg in sys.argv[3:]:
    y, d = arg.split("=", 1)
    years[int(y)] = d

manifest = {
    "schemaVersion": 1,
    "start": "server/Bimwright.Nwd.Server.exe",
    "args": [],
    "transport": "stdio",
    "env": {"BIMWRIGHT_NWD_NO_UPDATE_CHECK": "1", "BIMWRIGHT_NWD_READ_ONLY": "1"},
    "readOnly": {"machinePolicy": {"key": "HKLM\\Software\\Policies\\NwdMcp", "value": "ReadOnly", "equals": 1}},
    "clients": ["claude-desktop", "claude-code", "vscode"],
}
blocks = "\n".join(
    f"""  <Components>
    <RuntimeRequirements OS="Win64" Platform="NAVMAN" SeriesMin="Nw{SERIES[y]}" SeriesMax="Nw{SERIES[y]}" />
    <ComponentEntry AppName="EIP.NwdMcp.Plugin.Navis{y % 100}" AppType="ManagedPlugin" ModuleName="./Contents/{y}/EIP.NwdMcp.Plugin.Navis{y % 100}.dll" />
  </Components>""" for y in sorted(years))
contents = f"""<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0" AppVersion="{VERSION}" AutodeskProduct="Navisworks" Name="EIP.NwdMcp" Description="nwd-mcp gateway plugin for Autodesk Navisworks Manage (EIP fork, read-only machine policy)" ProductCode="{{4E1D7C2A-8B3F-4A6E-9C5D-2F7B0E8A1D34}}" UpgradeCode="{{7A2C9E4B-1D6F-4B8A-A3E5-6C0D9F2B7E18}}">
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
