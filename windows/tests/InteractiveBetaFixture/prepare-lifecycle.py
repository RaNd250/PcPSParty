#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-or-later
"""Prepare exact QA-only external host first, then link reviewed host hash into fixture helper."""
import argparse, base64, pathlib, re
p=argparse.ArgumentParser()
p.add_argument("--source",type=pathlib.Path,required=True)
p.add_argument("--spki",type=pathlib.Path,required=True)
p.add_argument("--commit",required=True)
p.add_argument("--phase",choices=["host","helper"],required=True)
p.add_argument("--manifest-sha256")
a=p.parse_args()
root=a.source.resolve()
if (root/".git").exists() or root.name!="interactive-source" or not (root/"QA-SOURCE-COPY-ONLY").is_file():raise SystemExit("not isolated QA archive")
pin=a.spki.read_bytes()
if not 300<=len(pin)<=2048 or not re.fullmatch(r"[0-9a-f]{40}",a.commit):raise SystemExit("invalid test pin/source")
test=root/"windows/tests/Squadock.Lifecycle.Qa"
trust=test/"QaLifecycleTrust.cs"
def replace(path,old,new):
    s=path.read_text(encoding="utf-8")
    if s.count(old)!=1:raise SystemExit("review required, changed source anchor: "+path.name)
    path.write_text(s.replace(old,new),encoding="utf-8")
if a.phase=="host":
    if a.manifest_sha256 is not None:raise SystemExit("host must not embed future self hash")
    replace(trust,"internal static string PublicSpkiBase64=>string.Empty;",f'internal static string PublicSpkiBase64=>"{base64.b64encode(pin).decode()}";')
    replace(trust,"internal static string SourceCommit=>string.Empty;",f'internal static string SourceCommit=>"{a.commit}";')
    replace(test/"Squadock.Lifecycle.Qa.csproj","  <ItemGroup>",'''  <ItemGroup>
    <Compile Include="../../src/SquadDock.Windows/Desktop/QaInteractiveFixture.cs" Link="Desktop/QaInteractiveFixture.cs" />''')
    replace(test/"Program.cs",'        if(args is not ["--qa-remove-owned-helper-elevated",var pipeName])return 5;', '        if(!QaInteractiveFixture.Enabled||args is not ["--qa-remove-owned-helper-elevated",var pipeName])return 5;')
else:
    if not a.manifest_sha256 or not re.fullmatch(r"[0-9a-f]{64}",a.manifest_sha256):raise SystemExit("exact reviewed external host manifest digest required")
    replace(trust,"internal static string ExpectedHostManifestSha256=>string.Empty;",f'internal static string ExpectedHostManifestSha256=>"{a.manifest_sha256}";')
    helper=root/"windows/src/Squadock.UpdateHelper"
    marker="  <ItemGroup>"
    includes="\n".join(f'    <Compile Include="../../tests/Squadock.Lifecycle.Qa/{name}.cs" Link="LifecycleQA/{name}.cs" />' for name in ("QaLifecycleClosure","QaLifecyclePeerProof","QaLifecycleProtocol","QaLifecycleLauncher","QaLifecycleTrust"))
    replace(helper/"Squadock.UpdateHelper.csproj",marker,marker+"\n"+includes)
    replace(helper/"Program.cs","            if(!QaInteractiveFixture.Enabled)return 5;",'''            if(!QaInteractiveFixture.Enabled)return 5;
            if(args is ["--qa-remove-owned-helper"])
                return QaLifecycleLauncher.RunNormalAsync(args).GetAwaiter().GetResult();''')
