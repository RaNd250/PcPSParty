#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-or-later
"""Transform ONLY a disposable git-archive copy. Never a real checkout."""
import argparse, base64, hashlib, pathlib, re
p=argparse.ArgumentParser()
p.add_argument("--source",type=pathlib.Path,required=True)
p.add_argument("--spki",type=pathlib.Path,required=True)
p.add_argument("--commit",required=True)
args=p.parse_args()
root=args.source.resolve()
if (root/".git").exists() or not (root/"QA-SOURCE-COPY-ONLY").is_file() or root.name!="interactive-source":
    raise SystemExit("refuse non-fixture source directory")
pin=args.spki.read_bytes()
if not 300<=len(pin)<=2048 or not re.fullmatch(r"[0-9a-f]{40}",args.commit):raise SystemExit("invalid fixture pin/source")
fingerprint=hashlib.sha256(pin).hexdigest()
desk=root/"windows/src/SquadDock.Windows/Desktop"
templates=root/"windows/tests/InteractiveBetaFixture"
def replace(path,old,new):
    s=path.read_text(encoding="utf-8")
    if s.count(old)!=1:raise SystemExit(f"review required: exact source anchor changed in {path.name}")
    path.write_text(s.replace(old,new),encoding="utf-8")
def generate(name):
    t=(templates/(name+".txt")).read_text(encoding="utf-8")
    t=t.replace("@@SPKI@@",base64.b64encode(pin).decode()).replace("@@FINGERPRINT@@",fingerprint).replace("@@COMMIT@@",args.commit)
    (desk/name).write_text(t,encoding="utf-8")
generate("QaInteractiveFixture.cs")
generate("QaInteractiveFixtureApp.cs")
helper=root/"windows/src/Squadock.UpdateHelper"
replace(helper/"Squadock.UpdateHelper.csproj",'    <!-- Shared protected update-only code, no WinUI/native PSN startup. -->','    <!-- QA-only generated source in isolated archive. -->\n    <Compile Include="..\\SquadDock.Windows\\Desktop\\QaInteractiveFixture.cs" Link="Desktop\\QaInteractiveFixture.cs" />')
replace(helper/"Squadock.UpdateHelper.csproj","Verified beta update helper (draft, disabled)","Disposable interactive QA helper — NOT FOR DISTRIBUTION")
replace(helper/"Squadock.UpdateHelper.csproj","<AssemblyTitle>Squadock Update Helper</AssemblyTitle>","<AssemblyTitle>Squadock Update Helper QA NOT FOR DISTRIBUTION</AssemblyTitle>")
replace(desk/"WindowsBetaHelperHost.cs","private static ReadOnlySpan<byte> CompiledReleaseSpki=>[];","private static ReadOnlySpan<byte> CompiledReleaseSpki=>QaInteractiveFixture.Pin;")
replace(desk/"WindowsBetaHelperHost.cs","private static bool AuditedHandoffReady=>false;","private static bool AuditedHandoffReady=>QaInteractiveFixture.Enabled;")
for name in ("BetaManualRepairActivation.cs","WindowsBetaConsentActivation.cs"):
    replace(desk/name,"internal static bool Enabled=>false;","internal static bool Enabled=>QaInteractiveFixture.Enabled;")
for name in ("BetaWindowsMaintenanceLease.cs","BetaWindowsRecoveryMaintenanceLease.cs"):
    replace(desk/name,"public bool AtomicInstallerHandoffVerified=>false;","public bool AtomicInstallerHandoffVerified=>QaInteractiveFixture.Enabled;")
replace(root/"windows/src/SquadDock.Core/Updates/HelperPayloadProbePolicy.cs","Squadock.UpdateHelper — PROTECTED UPDATE HELPER","Squadock.UpdateHelper — INTERACTIVE QA NOT FOR DISTRIBUTION")
replace(root/"windows/src/SquadDock.Core/Updates/InstalledPayloadProbePolicy.cs","Squadock.Windows — UNSIGNED PUBLIC BETA","Squadock.Windows — INTERACTIVE QA NOT FOR DISTRIBUTION")
replace(desk/"WindowsBetaNormalRuntime.cs","_client.DiscoverAndStageAsync,RequestProtectedHandoffAsync","QaInteractiveFixtureApp.DiscoverLocalAsync,RequestProtectedHandoffAsync")
# Only actual fixed early offline self-tests and explicit QA commands can run;
# no login/startup/GUI/network dispatch in these separately labeled artifacts.
program=root/"windows/src/SquadDock.Windows/Program.cs"
s=program.read_text(encoding="utf-8")
start=s.index("        // A separate unchecked Finish checkbox")
end=s.index('    [DllImport("advapi32.dll"',start)
s=s[:start]+'''        return QaInteractiveFixtureApp.RunAsync(args).GetAwaiter().GetResult();
    }

'''+s[end:]
program.write_text(s,encoding="utf-8")
replace(helper/"Program.cs",'        if (args.Length != 1 || args[0] != "--self-test") return 5;', '''        if (args.Length != 1 || args[0] != "--self-test")
        {
            if(!QaInteractiveFixture.Enabled)return 5;
            if(args.Length==1&&args[0]=="--manual-repair")
            {
                using var confirmation=ProtectedNormalRepairConfirmation.ConfirmPending(QaInteractiveFixture.Pin);
                return confirmation is not null&&confirmation.LaunchConfirmedRepairAsync().GetAwaiter().GetResult()?0:5;
            }
            if(WindowsBetaHelperHost.TryParseInvocation(args) is not null)
                return WindowsBetaHelperHost.RunInvocationAsync(args).GetAwaiter().GetResult()==SquadDock.Core.Updates.BetaExecutionDisposition.Completed?0:5;
            if(WindowsBetaHelperHost.TryParseRepairInvocation(args) is not null)
                return WindowsBetaHelperHost.RunRepairInvocationAsync(args).GetAwaiter().GetResult()==SquadDock.Core.Updates.BetaExecutionDisposition.Completed?0:5;
            if(WindowsBetaHelperHost.TryParseConsentInvocation(args,out _))
                return WindowsBetaHelperHost.RunConsentInvocationAsync(args).GetAwaiter().GetResult();
            return 5;
        }''')
replace(root/"windows/src/SquadDock.Windows/SquadDock.Windows.csproj","<Description>Squadock Windows companion</Description>","<Description>Disposable interactive QA app — NOT FOR DISTRIBUTION</Description>")
replace(root/"windows/src/SquadDock.Windows/SquadDock.Windows.csproj","<AssemblyTitle>Squadock</AssemblyTitle>","<AssemblyTitle>Squadock QA NOT FOR DISTRIBUTION</AssemblyTitle>")
iss=root/"windows/installer/SquadDock.iss"
replace(iss,"AppName=Squadock (Unsigned Beta)","AppName=Squadock (Interactive QA NOT FOR DISTRIBUTION)")
replace(iss,"UninstallDisplayName=Squadock (Unsigned Beta)","UninstallDisplayName=Squadock (Interactive QA NOT FOR DISTRIBUTION)")
replace(iss,"VersionInfoDescription=Squadock unsigned beta installer","VersionInfoDescription=Squadock interactive QA NOT FOR DISTRIBUTION")
print("Prepared isolated QA-only source; fingerprint "+fingerprint)
