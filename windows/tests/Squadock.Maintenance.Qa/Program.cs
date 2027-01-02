// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Security.AccessControl;
using SquadDock.Windows.Desktop;

if(!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("SQUADOCK_DISPOSABLE_MAINTENANCE_QA")!="1")
    return 99;
if(args is ["--observe"])
    return BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker)?0:1;
if(args is ["--absent"])
    return BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker)?1:0;
if(args is not ["--disposable-test"]) return 99;

static void Require(bool good,string step)
{
    if(!good) throw new InvalidOperationException(step);
    Console.WriteLine("PASS "+step);
}
static async Task Probe(string argument)
{
    string path=Environment.ProcessPath??throw new InvalidOperationException("No test process path.");
    var info=new ProcessStartInfo(path){UseShellExecute=false};
    if(Path.GetFileNameWithoutExtension(path).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
        info.ArgumentList.Add(typeof(Program).Assembly.Location);
    info.ArgumentList.Add(argument);
    using var child=Process.Start(info)??throw new InvalidOperationException("No child.");
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
    await child.WaitForExitAsync(timeout.Token);
    Require(child.ExitCode==0,"separate process "+argument);
}
static void ContentionDenied()
{
    bool refused=false;
    try{using var unexpected=BetaTransactionMaintenance.Acquire();}
    catch(System.ComponentModel.Win32Exception){refused=true;}
    Require(refused,"exclusive acquisition denied");
}
Require(!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker),"initial transaction marker absent");
Require(!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker),"initial Inno marker absent");
Require(BetaTransactionMaintenance.ExactAcl(new RawSecurityDescriptor(BetaTransactionMaintenance.Sddl)),"exact synthetic ACL");
Require(!BetaTransactionMaintenance.ExactAcl(new RawSecurityDescriptor("O:BAG:BAD:P(A;;0x001f0001;;;SY)(A;;0x001f0001;;;BA)(A;;GA;;;AU)")),"reject mutating ordinary user");
Require(!BetaTransactionMaintenance.ExactAcl(new RawSecurityDescriptor("O:BUG:BAD:P(A;;0x001f0001;;;SY)(A;;0x001f0001;;;BA)(A;;0x00120000;;;AU)")),"reject untrusted owner");
using(var marker=BetaTransactionMaintenance.Acquire())
{
    Require(marker.VerifyOwned(),"kernel ACL, exclusive handle and inheritance verified");
    await Probe("--observe");
    ContentionDenied();
    using(var inno=new Mutex(false,BetaTransactionMaintenance.MachineInstallerMarker,out bool fresh))
    {
        Require(fresh,"independent Inno marker can coexist");
        Require(BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker),"Inno marker visible");
        await Probe("--observe");
    }
    Require(!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker),"Inno lock released");
    Require(marker.VerifyOwned(),"transaction marker retained past Inno release");
    await Probe("--observe");
}
await Probe("--absent");
using(var wrongType=new EventWaitHandle(false,EventResetMode.ManualReset,BetaTransactionMaintenance.Marker,out bool fresh))
{
    Require(fresh,"wrong-type synthetic collision created");
    Require(BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker),"unknown object fails closed");
    ContentionDenied();
}
await Probe("--absent");
return 0;
