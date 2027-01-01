// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using SquadDock.Core.Psn;
using SquadDock.Core.Storage;
using Xunit;

namespace SquadDock.Core.Tests.Storage;

public sealed class FileTokenStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly string _path;

    public FileTokenStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "squaddock-filetokenstore-tests-" + Guid.NewGuid().ToString("N"));
        _path = Path.Combine(_directory, "nested", "tokens.bin");
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Load_BeforeAnySave_ReturnsNull()
    {
        var store = new FileTokenStore(_path, new FakeDataProtector());
        Assert.Null(store.Load());
    }

    [Fact]
    public void Save_ThenLoad_ReturnsTheSameTokens()
    {
        var store = new FileTokenStore(_path, new FakeDataProtector());
        var tokens = new PsnTokens("access", "refresh", 12345, "account");

        store.Save(tokens);

        Assert.Equal(tokens, store.Load());
    }

    [Fact]
    public void Save_CreatesTheParentDirectory()
    {
        var store = new FileTokenStore(_path, new FakeDataProtector());
        Assert.False(Directory.Exists(Path.GetDirectoryName(_path)));

        store.Save(new PsnTokens("access", null, 1, null));

        Assert.True(File.Exists(_path));
    }

    [Fact]
    public void Save_Overwrite_ReplacesThePreviousValue()
    {
        var store = new FileTokenStore(_path, new FakeDataProtector());
        store.Save(new PsnTokens("first", null, 1, null));
        store.Save(new PsnTokens("second", null, 2, null));

        Assert.Equal("second", store.Load()!.AccessToken);
    }

    [Fact]
    public void Clear_RemovesTheFile_SoLoadReturnsNull()
    {
        var store = new FileTokenStore(_path, new FakeDataProtector());
        store.Save(new PsnTokens("access", null, 1, null));

        store.Clear();

        Assert.False(File.Exists(_path));
        Assert.Null(store.Load());
    }

    [Fact]
    public void Clear_WithoutAnyPriorSave_IsANoOp()
    {
        var store = new FileTokenStore(_path, new FakeDataProtector());
        store.Clear();
        Assert.Null(store.Load());
    }

    [Fact]
    public void Load_WhenFileIsCorrupt_ReturnsNullInsteadOfThrowing()
    {
        var store = new FileTokenStore(_path, new FakeDataProtector());
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllBytes(_path, new byte[] { 1, 2, 3, 4, 5 });

        Assert.Null(store.Load());
    }

    [Fact]
    public void Load_WhenTheProtectorRejectsTheFile_ReturnsNullInsteadOfThrowing()
    {
        var protector = new FakeDataProtector();
        var store = new FileTokenStore(_path, protector);
        store.Save(new PsnTokens("access", null, 1, null));

        protector.ThrowOnUnprotect = true;

        Assert.Null(store.Load());
    }

    [Fact]
    public void Save_WhenTheProtectorFails_ThrowsAndWritesNoFile()
    {
        var protector = new FakeDataProtector { ThrowOnProtect = true };
        var store = new FileTokenStore(_path, protector);

        Assert.ThrowsAny<Exception>(() => store.Save(new PsnTokens("access", null, 1, null)));
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void Save_NeverWritesThePlaintextTokenToDisk()
    {
        const string secretAccessToken = "super-secret-access-token-value";
        var store = new FileTokenStore(_path, new FakeDataProtector());

        store.Save(new PsnTokens(secretAccessToken, "super-secret-refresh-token", 1, "account-id"));

        byte[] onDisk = File.ReadAllBytes(_path);
        string asUtf8 = Encoding.UTF8.GetString(onDisk);
        Assert.DoesNotContain(secretAccessToken, asUtf8, StringComparison.Ordinal);
        string asLatin1 = Encoding.Latin1.GetString(onDisk);
        Assert.DoesNotContain(secretAccessToken, asLatin1, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_NullPath_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new FileTokenStore(null!, new FakeDataProtector()));
    }

    [Fact]
    public void Constructor_EmptyPath_Throws()
    {
        Assert.Throws<ArgumentException>(() => new FileTokenStore(string.Empty, new FakeDataProtector()));
    }

    [Fact]
    public void Constructor_NullProtector_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new FileTokenStore(_path, null!));
    }

    [Fact]
    public void Save_Null_Throws()
    {
        var store = new FileTokenStore(_path, new FakeDataProtector());
        Assert.Throws<ArgumentNullException>(() => store.Save(null!));
    }
}
