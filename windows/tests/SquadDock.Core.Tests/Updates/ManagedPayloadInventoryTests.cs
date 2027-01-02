// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class ManagedPayloadInventoryTests
{
    private static readonly string A = new('a',64), B = new('b',64), C = new('c',64);
    private static byte[] Bytes(params string[] lines) => Encoding.UTF8.GetBytes(string.Join('\n',lines)+"\n");
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static readonly byte[] Good = Bytes(A+"  Assets/Logo.png",B+"  Squadock.Windows.exe");
    [Fact]
    public void AuthenticatesCanonicalInventoryAndExactObservedClosure()
    {
        var hash=Hash(Good); var entries=ManagedPayloadInventory.ParseVerified(Good,hash);
        Assert.Equal(2,entries.Count);
        var actual=new[]{new ManagedPayloadEntry("Assets/Logo.png",A),new("Squadock.Windows.exe",B),new(ManagedPayloadInventory.FileName,hash)};
        Assert.True(ManagedPayloadInventory.VerifyObserved(entries,actual,hash));
        Assert.True(ManagedPayloadInventory.VerifyObserved(entries,[..actual,new("unins000.exe",C),new("unins000.dat",C)],hash,"unins000"));
        Assert.False(ManagedPayloadInventory.VerifyObserved(entries,[..actual,new("unins000.exe",C)],hash,"unins000"));
        Assert.False(ManagedPayloadInventory.VerifyObserved(entries,[..actual,new("unins999.exe",C),new("unins000.exe",C),new("unins000.dat",C)],hash,"unins000"));
    }
    [Fact]
    public void SeparateHelperInventoryRequiresItsOwnExactIndexAndNoUninstallerExtras()
    {
        byte[] bytes=Bytes(A+"  HELPER-BUILD-INFO.txt",B+"  Squadock.UpdateHelper.exe"); string hash=Hash(bytes);
        var expected=ManagedPayloadInventory.ParseVerified(bytes,hash,ManagedInventoryKind.Helper);
        var actual=new[]{new ManagedPayloadEntry("HELPER-BUILD-INFO.txt",A),new("Squadock.UpdateHelper.exe",B),new(ManagedPayloadInventory.HelperFileName,hash)};
        Assert.True(ManagedPayloadInventory.VerifyObserved(expected,actual,hash,kind:ManagedInventoryKind.Helper));
        Assert.False(ManagedPayloadInventory.VerifyObserved(expected,actual,hash));
        Assert.False(ManagedPayloadInventory.VerifyObserved(expected,[..actual,new("unins000.exe",C),new("unins000.dat",C)],hash,"unins000",ManagedInventoryKind.Helper));
        byte[] self=Bytes(A+"  HELPER-FILES.SHA256"); Assert.Throws<InvalidDataException>(()=>ManagedPayloadInventory.ParseVerified(self,Hash(self),ManagedInventoryKind.Helper));
    }
    [Fact]
    public void RejectsWrongSignedDigestBeforeParsing()
    {
        Assert.Throws<CryptographicException>(()=>ManagedPayloadInventory.ParseVerified(Good,C));
        byte[] changed=Good.ToArray(); changed[0]^=1;
        Assert.Throws<CryptographicException>(()=>ManagedPayloadInventory.ParseVerified(changed,Hash(Good)));
    }
    [Theory]
    [InlineData("../evil.exe")]
    [InlineData("/absolute.exe")]
    [InlineData("C:/payload.exe")]
    [InlineData("A\\evil.exe")]
    [InlineData("A//evil.exe")]
    [InlineData("A/../evil.exe")]
    [InlineData("COM1.dll")]
    [InlineData("A/NUL")]
    [InlineData("A/name.")]
    [InlineData("A/file:stream")]
    [InlineData("A/hidden name.exe")]
    [InlineData("PACKAGE-FILES.SHA256")]
    public void RejectsUnsafeOrSelfReferentialPath(string path)
    {
        byte[] bytes=Bytes(A+"  "+path);
        Assert.Throws<InvalidDataException>(()=>ManagedPayloadInventory.ParseVerified(bytes,Hash(bytes)));
    }
    [Fact]
    public void RejectsNonCanonicalOrderDuplicateCaseAndLineEnding()
    {
        foreach(var bytes in new[]{ Bytes(A+"  b.exe",B+"  a.exe"), Bytes(A+"  A.exe",B+"  a.exe"), Encoding.UTF8.GetBytes(A+"  a.exe\r\n"), Encoding.UTF8.GetBytes(A.ToUpperInvariant()+"  a.exe\n"), Encoding.UTF8.GetBytes(A+"  a.exe") })
            Assert.Throws<InvalidDataException>(()=>ManagedPayloadInventory.ParseVerified(bytes,Hash(bytes)));
    }
    [Fact]
    public void MissingExtraWrongHashOrDuplicateObservedRejectsClosure()
    {
        var hash=Hash(Good); var expected=ManagedPayloadInventory.ParseVerified(Good,hash);
        var fileA=new ManagedPayloadEntry("Assets/Logo.png",A); var fileB=new ManagedPayloadEntry("Squadock.Windows.exe",B); var index=new ManagedPayloadEntry(ManagedPayloadInventory.FileName,hash);
        Assert.False(ManagedPayloadInventory.VerifyObserved(expected,[fileA,index],hash));
        Assert.False(ManagedPayloadInventory.VerifyObserved(expected,[fileA,fileB,index,new("evil.dll",C)],hash));
        Assert.False(ManagedPayloadInventory.VerifyObserved(expected,[fileA,new("Squadock.Windows.exe",C),index],hash));
        Assert.False(ManagedPayloadInventory.VerifyObserved(expected,[fileA,fileB,index,new("assets/logo.png",A)],hash));
        Assert.False(ManagedPayloadInventory.VerifyObserved(expected,[fileA,fileB,new(ManagedPayloadInventory.FileName,C)],hash));
    }
}
