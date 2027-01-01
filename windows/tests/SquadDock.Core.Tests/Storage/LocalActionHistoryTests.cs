// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Storage;
using Xunit;
namespace SquadDock.Core.Tests.Storage;
public class LocalActionHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "history.json");
    [Fact] public void BoundedTypedPersistenceAndClear()
    {
        var h = new LocalActionHistory(FilePath);
        for (int i=0;i<LocalActionHistory.Limit+5;i++) h.Add(HistoryAction.CreateParty, HistoryResult.Succeeded);
        h.Add(HistoryAction.InviteFriends, HistoryResult.Succeeded, 2);
        Assert.Equal(LocalActionHistory.Limit,h.Entries.Count);
        Assert.True(h.StorageAvailable);
        var reloaded = new LocalActionHistory(FilePath);
        Assert.Equal(LocalActionHistory.Limit,reloaded.Entries.Count);
        Assert.Equal(2,reloaded.Entries[0].Count);
        Assert.Contains("Invite friends",reloaded.Entries[0].Summary);
        string raw=File.ReadAllText(FilePath);
        Assert.DoesNotContain("Summary",raw);
        Assert.DoesNotContain("AccountId",raw);
        Assert.DoesNotContain("Token",raw);
        reloaded.Clear(); Assert.Empty(reloaded.Entries); Assert.False(File.Exists(FilePath));
    }
    [Fact] public void InvalidTypesAndCountsAreNeverRecorded()
    {
        var h=new LocalActionHistory(FilePath);
        h.Add((HistoryAction)999,HistoryResult.Succeeded);
        h.Add(HistoryAction.Login,HistoryResult.Succeeded,123456);
        h.Add(HistoryAction.InviteFriends,(HistoryResult)999,2);
        Assert.Empty(h.Entries); Assert.False(File.Exists(FilePath));
    }
    [Fact] public void UnreadableOrCorruptHistoryDoesNotBreakApp()
    {
        Directory.CreateDirectory(_dir); File.WriteAllText(FilePath,"not json");
        var h=new LocalActionHistory(FilePath);
        Assert.False(h.StorageAvailable); Assert.Empty(h.Entries);
        h.Add(HistoryAction.Login,HistoryResult.Started); Assert.True(h.StorageAvailable);
        Assert.Single(new LocalActionHistory(FilePath).Entries);
        Directory.CreateDirectory(FilePath+".bad");
        var invalid=new LocalActionHistory(Path.Combine(FilePath+".bad","missing","..","..","history.json","blocked"));
        invalid.Add(HistoryAction.Login,HistoryResult.Started); Assert.False(invalid.StorageAvailable);
    }
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir,true); }
}
