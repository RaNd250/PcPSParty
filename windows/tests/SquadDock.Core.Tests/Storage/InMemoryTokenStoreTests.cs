// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Psn;
using SquadDock.Core.Storage;
using Xunit;

namespace SquadDock.Core.Tests.Storage;

public class InMemoryTokenStoreTests
{
    [Fact]
    public void Load_BeforeAnySave_ReturnsNull()
    {
        var store = new InMemoryTokenStore();
        Assert.Null(store.Load());
    }

    [Fact]
    public void Save_ThenLoad_ReturnsTheSameTokens()
    {
        var store = new InMemoryTokenStore();
        var tokens = new PsnTokens("access", "refresh", 12345, "account");
        store.Save(tokens);
        Assert.Equal(tokens, store.Load());
    }

    [Fact]
    public void Save_Overwrite_ReplacesThePreviousValue()
    {
        var store = new InMemoryTokenStore();
        store.Save(new PsnTokens("first", null, 1, null));
        store.Save(new PsnTokens("second", null, 2, null));
        Assert.Equal("second", store.Load()!.AccessToken);
    }

    [Fact]
    public void Clear_RemovesAnySavedTokens()
    {
        var store = new InMemoryTokenStore();
        store.Save(new PsnTokens("access", null, 1, null));
        store.Clear();
        Assert.Null(store.Load());
    }

    [Fact]
    public void Clear_WithoutAnyPriorSave_IsANoOp()
    {
        var store = new InMemoryTokenStore();
        store.Clear();
        Assert.Null(store.Load());
    }

    [Fact]
    public void Save_Null_Throws()
    {
        var store = new InMemoryTokenStore();
        Assert.Throws<ArgumentNullException>(() => store.Save(null!));
    }
}
