// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Models;
using SquadDock.Core.SquadBridge;
using SquadDock.Core.ViewModels;
using Xunit;

namespace SquadDock.Core.Tests.ViewModels;

public sealed class ConversationViewModelTests
{
    private static readonly ConversationKey Dm=new("group-synthetic","thread-synthetic");
    private static readonly ConversationKey Group=new("group-synthetic2","thread-synthetic2");
    private static PsnTextMessage Msg(string id,string body="example") => new(id,true,body,"user","123",true,null);
    private static PsnConversation Thread(ConversationKey key, bool group=false) =>
        new(key,group,group?"Group":"DM",Array.Empty<ConversationMember>(),null,null,false,false);
    private static PsnTextMessage Dated(string id,int seconds,string body="example") =>
        Msg(id,body) with { SentAtUtc=DateTimeOffset.UnixEpoch.AddSeconds(seconds) };
    private static ConversationResult<ConversationPage> Page(bool complete,params PsnTextMessage[] messages) =>
        new(new(messages,complete),ConversationError.None);
    private sealed class Fake : IConversationBridge
    {
        public bool IsMessagingAvailable { get; set; }=true;
        public long ConversationSession { get; set; }=1;
        public int Sends, Reads;
        public ConversationKey? Target;
        public string? Before;
        public ConversationError SendError, ListError, ReadError;
        public IReadOnlyList<PsnConversation> List = new[]{Thread(Dm),Thread(Group,true)};
        public Func<ConversationKey,string,ConversationResult<ConversationPage>>? Read;
        public CancellationToken LastToken;
        public TaskCompletionSource<ConversationResult<ConversationPage>>? Pending;
        public TaskCompletionSource<ConversationResult<PsnTextMessage>>? PendingSend;
        public Task<ConversationResult<IReadOnlyList<PsnConversation>>> ListConversationsAsync(long session,CancellationToken token)
            => Task.FromResult(new ConversationResult<IReadOnlyList<PsnConversation>>(ListError==ConversationError.None?List:null,ListError));
        public Task<ConversationResult<ConversationPage>> ReadThreadAsync(long session,ConversationKey key,string before,CancellationToken token)
        {
            Reads++; Before=before; Target=key; LastToken=token;
            return Pending?.Task ?? Task.FromResult(ReadError!=ConversationError.None
                ? new ConversationResult<ConversationPage>(null,ReadError)
                : Read?.Invoke(key,before) ?? Page(before.Length>0,Msg(before.Length==0?"newest":"older")));
        }
        public Task<ConversationResult<PsnTextMessage>> SendTextAsync(long session,ConversationKey key,string text,CancellationToken token)
        {
            Sends++; Target=key; LastToken=token;
            return PendingSend?.Task ?? Task.FromResult(SendError==ConversationError.None
                ? new ConversationResult<PsnTextMessage>(Msg("sent",text),ConversationError.None)
                : new ConversationResult<PsnTextMessage>(null,SendError));
        }
    }
    [Fact]
    public async Task SelectingAnExistingDmOrGroupIsRequired()
    {
        var fake=new Fake(); using var vm=new ConversationViewModel(fake);
        Assert.False(await vm.SendAsync("no target"));
        await vm.RefreshConversationsAsync();
        Assert.Equal(2,vm.Conversations.Count);
        Assert.False(await vm.SelectAsync(new("party-voice","guessed-thread")));
        Assert.False(await vm.SendAsync("no target"));
        Assert.True(await vm.SelectAsync(Dm));
        Assert.False(vm.Selected!.IsGroup);
        Assert.True(await vm.SendAsync("hello"));
        Assert.Equal(Dm,fake.Target);
        Assert.True(await vm.SelectAsync(Group));
        Assert.True(vm.Selected!.IsGroup);
        Assert.True(await vm.SendAsync("group text"));
        Assert.Equal(Group,fake.Target);
        Assert.Equal(2,fake.Sends);
    }
    [Fact]
    public async Task LengthLimitsAndAmbiguousSendNeverRetry()
    {
        var fake=new Fake(); using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm);
        Assert.False(await vm.SendAsync(new string('x',513)));
        Assert.False(await vm.SendAsync("   "));
        Assert.False(await vm.SendAsync("x\0y"));
        Assert.False(await vm.SendAsync("\uD800"));
        Assert.Equal(0,fake.Sends);
        fake.SendError=ConversationError.Failed;
        Assert.False(await vm.SendAsync("delivery unknown"));
        Assert.Equal(1,fake.Sends);
        Assert.DoesNotContain(vm.Messages,m=>m.Text=="delivery unknown");
        Assert.Contains("not confirmed",vm.StatusMessage);
    }
    [Fact]
    public async Task PaginationUsesOldestMessageAndStops()
    {
        var fake=new Fake(); using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm);
        Assert.True(vm.CanLoadOlder);
        Assert.True(await vm.LoadOlderAsync());
        Assert.Equal("newest",fake.Before);
        Assert.Equal(new[]{"older","newest"},vm.Messages.Select(x=>x.Id));
        Assert.False(vm.CanLoadOlder);
    }
    [Fact]
    public async Task ClearAndNewSessionDiscardLateData()
    {
        var fake=new Fake(); using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync();
        fake.Pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var task=vm.SelectAsync(Dm);
        fake.ConversationSession++;
        vm.Clear();
        fake.Pending.SetResult(new(new(new[]{Msg("private","late data")},true),ConversationError.None));
        Assert.False(await task);
        Assert.Empty(vm.Messages); Assert.Empty(vm.Conversations);
        Assert.False(vm.CanSend);
    }
    [Fact]
    public async Task CachedSelectionIsImmediateAndFailedReadPreservesIt()
    {
        var fake=new Fake { Read=(key,_)=>Page(false,Msg(key==Dm?"dm-one":"group-one")) };
        using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm); await vm.SelectAsync(Group);
        Assert.Equal("group-one",Assert.Single(vm.Messages).Id);
        fake.Pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var task=vm.SelectAsync(Dm);
        Assert.Equal(Dm,vm.Selected?.Key);
        Assert.Equal("dm-one",Assert.Single(vm.Messages).Id);
        Assert.Contains("cached",vm.StatusMessage);
        fake.Pending.SetResult(new(null,ConversationError.Failed));
        Assert.False(await task);
        Assert.Equal("dm-one",Assert.Single(vm.Messages).Id);
        Assert.Contains("cached",vm.StatusMessage);
        Assert.True(vm.CanSend);
    }
    [Fact]
    public async Task SameSessionListRefreshPreservesSelectionAndHistoryButRemovesDeletedThread()
    {
        var fake=new Fake(); using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm); await vm.LoadOlderAsync();
        var cached=vm.Messages;
        fake.List=new[]{Thread(Dm) with { Name="Renamed" },Thread(Group,true)};
        await vm.RefreshConversationsAsync();
        Assert.Equal("Renamed",vm.Selected?.DisplayName);
        Assert.Same(cached,vm.Messages);
        fake.ListError=ConversationError.Failed;
        await vm.RefreshConversationsAsync();
        Assert.Same(cached,vm.Messages); Assert.Equal(2,vm.Conversations.Count);
        Assert.Contains("cached",vm.StatusMessage);
        fake.ListError=ConversationError.None; fake.List=new[]{Thread(Group,true)};
        await vm.RefreshConversationsAsync();
        Assert.Null(vm.Selected); Assert.Empty(vm.Messages);
        fake.List=new[]{Thread(Dm),Thread(Group,true)};
        await vm.RefreshConversationsAsync();
        fake.ReadError=ConversationError.Failed;
        Assert.False(await vm.SelectAsync(Dm)); Assert.Empty(vm.Messages);
    }
    [Fact]
    public async Task LatestRefreshMergesOlderAndConfirmedSendByIdAndOrdersTimestamps()
    {
        var fake=new Fake { Read=(_,before)=>before.Length>0?Page(true,Dated("1",1)):Page(false,Dated("2",2),Dated("3",3)) };
        using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm); await vm.LoadOlderAsync();
        Assert.True(await vm.SendAsync("confirmed"));
        fake.Read=(_,_)=>Page(false,Dated("4",4),Dated("2",2,"updated"),Dated("3",3),Dated("sent",5,"confirmed"));
        Assert.True(await vm.RefreshSelectedAsync());
        Assert.Equal(new[]{"1","2","3","4","sent"},vm.Messages.Select(x=>x.Id));
        Assert.Equal("updated",vm.Messages[1].Text);
        Assert.False(vm.CanLoadOlder);
    }
    [Fact]
    public async Task UnchangedReadAndListKeepObjectReferencesAndProviderPreviewUpdates()
    {
        var fake=new Fake{ Read=(_,_)=>Page(false,Dated("last",1)) };
        using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); var list=vm.Conversations;
        fake.List=new[]{Thread(Dm),Thread(Group,true)};
        await vm.RefreshConversationsAsync(); Assert.Same(list,vm.Conversations);
        await vm.SelectAsync(Dm); var cached=vm.Messages; list=vm.Conversations;
        Assert.Equal("last",vm.Selected?.Latest?.Id);
        Assert.True(await vm.RefreshSelectedAsync());
        Assert.Same(cached,vm.Messages); Assert.Same(list,vm.Conversations);
    }
    [Fact]
    public void UndatedItemsKeepIncomingPageAnchors()
    {
        var merged=ConversationViewModel.MergeMessages(new[]{Msg("a"),Msg("c"),Msg("sent")},new[]{Msg("b"),Msg("c","fresh"),Msg("d")},false);
        Assert.Equal(new[]{"a","b","c","d","sent"},merged.Select(x=>x.Id));
        Assert.Equal("fresh",merged[2].Text);
    }
    [Fact]
    public async Task SwitchingWhileReadOutstandingCancelsAndWaitsForNativeCompletion()
    {
        var fake=new Fake{ Read=(key,_)=>Page(false,Msg(key==Dm?"dm":"group")) };
        using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm); await vm.SelectAsync(Group); await vm.SelectAsync(Dm);
        var pending=new TaskCompletionSource<ConversationResult<ConversationPage>>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.Pending=pending;
        var poll=vm.RefreshSelectedAsync(); int reads=fake.Reads; var token=fake.LastToken;
        var switchTask=vm.SelectAsync(Group);
        Assert.True(token.IsCancellationRequested); Assert.Equal(reads,fake.Reads);
        Assert.Equal("group",Assert.Single(vm.Messages).Id);
        Assert.Equal(Group,vm.Selected?.Key);
        fake.Pending=null; pending.SetResult(Page(true,Msg("private-late")));
        Assert.False(await poll); Assert.True(await switchTask);
        Assert.Equal(reads+1,fake.Reads); Assert.Equal(Group,fake.Target);
        Assert.DoesNotContain(vm.Messages,m=>m.Id=="private-late");
    }
    [Fact]
    public async Task LeavingForegroundCancelsQueuedSelectionBeforeNativeReadStarts()
    {
        var fake=new Fake(); using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm);
        var pending=new TaskCompletionSource<ConversationResult<ConversationPage>>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.Pending=pending;
        var poll=vm.RefreshSelectedAsync(); int reads=fake.Reads;
        var switchTask=vm.SelectAsync(Group);
        vm.Cancel(); fake.Pending=null; pending.SetResult(Page(true,Msg("late")));
        Assert.False(await poll); Assert.False(await switchTask);
        Assert.Equal(reads,fake.Reads); Assert.Equal(Group,vm.Selected?.Key);
        Assert.Empty(vm.Messages);
    }
    [Fact]
    public async Task ExplicitSendCannotBeReplacedByAnotherSelectionOrPoll()
    {
        var fake=new Fake(); using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm);
        fake.PendingSend=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var send=vm.SendAsync("hello");
        Assert.True(vm.IsSending); Assert.False(await vm.SelectAsync(Group));
        Assert.False(await vm.RefreshSelectedAsync());
        Assert.False(fake.LastToken.IsCancellationRequested);
        fake.PendingSend.SetResult(new(Msg("confirmed","hello"),ConversationError.None));
        Assert.True(await send); Assert.Equal(Dm,vm.Selected?.Key); Assert.Equal(1,fake.Sends);
        Assert.False(vm.IsSending);
    }
    [Fact]
    public async Task SessionChangeClearsAllCachedThreadsEvenWithoutUiNotification()
    {
        var fake=new Fake(); using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm); await vm.SelectAsync(Group);
        fake.ConversationSession++; fake.ReadError=ConversationError.Failed;
        Assert.False(await vm.SendAsync("must not send")); Assert.Equal(0,fake.Sends);
        Assert.Empty(vm.Messages); Assert.Empty(vm.Conversations); Assert.Null(vm.Selected);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm);
        Assert.Empty(vm.Messages);
    }
    [Fact]
    public async Task CacheEvictsLeastRecentlyUsedThreadsAtBound()
    {
        var keys=Enumerable.Range(0,ConversationViewModel.MaxCachedThreads+1).Select(i=>new ConversationKey($"g{i}",$"t{i}")).ToArray();
        var fake=new Fake{ List=keys.Select(k=>Thread(k)).ToArray(), Read=(key,_)=>Page(true,Msg(key.ThreadId)) };
        using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync();
        foreach(var key in keys) await vm.SelectAsync(key);
        fake.ReadError=ConversationError.Failed;
        await vm.SelectAsync(keys[1]); Assert.Equal(keys[1].ThreadId,Assert.Single(vm.Messages).Id);
        await vm.SelectAsync(keys[0]); Assert.Empty(vm.Messages);
    }
    [Fact]
    public async Task CacheMessageBoundRetainsNewestEntries()
    {
        int count=ConversationViewModel.MaxCachedMessagesPerThread+10;
        var fake=new Fake { Read=(_,_)=>Page(false,Enumerable.Range(0,count).Select(i=>Dated($"m{i}",i+1)).ToArray()) };
        using var vm=new ConversationViewModel(fake);
        await vm.RefreshConversationsAsync(); await vm.SelectAsync(Dm);
        Assert.Equal(ConversationViewModel.MaxCachedMessagesPerThread,vm.Messages.Count);
        Assert.Equal("m10",vm.Messages[0].Id);
        Assert.False(vm.CanLoadOlder);
    }
    [Fact]
    public void ParsingDoesNotExposeNonTextOrSensitiveToString()
    {
        const string data="""{"messages":[{"id":"private-id","kind":"other","text":"hidden plaintext","sent_at_ms":"invalid"},{"id":"public-id","kind":"text","text":"hello"}],"complete":true}""";
        var page=ConversationJson.Thread(data)!;
        Assert.Equal(2,page.Messages.Count);
        Assert.Equal("Unsupported message",page.Messages[0].DisplayText);
        Assert.Empty(page.Messages[0].Text);
        Assert.DoesNotContain("private-id",page.Messages[0].ToString());
        Assert.DoesNotContain("hello",page.Messages[1].ToString());
        Assert.Null(ConversationJson.Thread("{broken"));
    }
}
