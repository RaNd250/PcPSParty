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
    private sealed class Fake : IConversationBridge
    {
        public bool IsMessagingAvailable { get; set; }=true;
        public long ConversationSession { get; set; }=1;
        public int Sends;
        public ConversationKey? Target;
        public string? Before;
        public ConversationError SendError;
        public TaskCompletionSource<ConversationResult<ConversationPage>>? Pending;
        public Task<ConversationResult<IReadOnlyList<PsnConversation>>> ListConversationsAsync(long session,CancellationToken token)
            => Task.FromResult(new ConversationResult<IReadOnlyList<PsnConversation>>(new[]{
                new PsnConversation(Dm,false,"DM",Array.Empty<ConversationMember>(),null,null,false,false),
                new PsnConversation(Group,true,"Group",Array.Empty<ConversationMember>(),null,null,false,false)},ConversationError.None));
        public Task<ConversationResult<ConversationPage>> ReadThreadAsync(long session,ConversationKey key,string before,CancellationToken token)
        {
            Before=before; Target=key;
            return Pending?.Task ?? Task.FromResult(new ConversationResult<ConversationPage>(
                new(new[]{Msg(before.Length==0?"newest":"older")},before.Length>0),ConversationError.None));
        }
        public Task<ConversationResult<PsnTextMessage>> SendTextAsync(long session,ConversationKey key,string text,CancellationToken token)
        {
            Sends++; Target=key;
            return Task.FromResult(SendError==ConversationError.None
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
