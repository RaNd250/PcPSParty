// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Models;
using SquadDock.Core.SquadBridge;

namespace SquadDock.Core.ViewModels;

/// <summary>UI-thread foreground-only, selected existing conversation messaging.
/// Cache is bounded and memory-only, scoped to a native login generation.
/// The UI may refresh a visible selected conversation; no background loop,
/// read receipts, disk persistence or automatic send retry is performed here.</summary>
public sealed class ConversationViewModel : ViewModelBase, IDisposable
{
    internal const int MaxCachedThreads = 32;
    internal const int MaxCachedMessagesPerThread = ConversationJson.MaxMessages * 5;
    private const long MaxCachedCharsPerThread = 4_000_000;
    private const long MaxCachedChars = 8_000_000;
    private sealed record ThreadCache(IReadOnlyList<PsnTextMessage> Messages, bool Complete, long Chars, long Touched);
    private readonly Dictionary<ConversationKey, ThreadCache> _cache = new();
    private long _touch;
    private readonly IConversationBridge? _bridge;
    private CancellationTokenSource? _operation;
    private TaskCompletionSource<bool>? _operationFinished;
    private bool _isSending;
    private long? _session;
    private long _generation, _selectionGeneration, _selectionRequestGeneration;
    private IReadOnlyList<PsnConversation> _conversations = Array.Empty<PsnConversation>();
    private IReadOnlyList<PsnTextMessage> _messages = Array.Empty<PsnTextMessage>();
    private PsnConversation? _selected;
    private bool _complete = true;
    private string _status = "Sign in to load existing conversations.";
    private bool _disposed;

    public ConversationViewModel(ISquadBridge? bridge) => _bridge = bridge as IConversationBridge;
    internal ConversationViewModel(IConversationBridge bridge) => _bridge = bridge;

    public bool IsAvailable => !_disposed && _bridge?.IsMessagingAvailable == true;
    public bool IsBusy => _operation is not null;
    public bool IsSending => _isSending;
    public bool CanSend => IsAvailable && !IsBusy && _selected is not null && CurrentSession;
    public bool CanLoadOlder => CanSend && !_complete && _messages.Count > 0;
    private bool CurrentSession => _session is long session && _bridge?.ConversationSession == session;

    public IReadOnlyList<PsnConversation> Conversations => _conversations;
    public IReadOnlyList<PsnTextMessage> Messages => _messages;
    public PsnConversation? Selected => _selected;
    public string StatusMessage { get => _status; private set => Set(ref _status,value); }

    private void NotifyControls()
    {
        RaiseOnUiThread(nameof(IsAvailable)); RaiseOnUiThread(nameof(IsBusy)); RaiseOnUiThread(nameof(IsSending));
        RaiseOnUiThread(nameof(CanSend)); RaiseOnUiThread(nameof(CanLoadOlder));
    }

    // Publish the complete view atomically before notifying: no intermediate UI
    // event can see another thread's message list under the newly selected title.
    private void SetView(PsnConversation? selected, IReadOnlyList<PsnTextMessage> messages, bool complete, string status)
    {
        bool selectedChanged = !Equals(_selected, selected);
        bool messagesChanged = !ReferenceEquals(_messages, messages);
        bool statusChanged = _status != status;
        _selected = selected; _messages = messages; _complete = complete; _status = status;
        if (selectedChanged) RaiseOnUiThread(nameof(Selected));
        if (messagesChanged) RaiseOnUiThread(nameof(Messages));
        if (statusChanged) RaiseOnUiThread(nameof(StatusMessage));
        NotifyControls();
    }

    /// <summary>Cancel work without replacing ownership of an outstanding native request.</summary>
    public void Cancel()
    {
        // Invalidate a queued selection too: leaving the foreground while a
        // previous request settles must not start a later read in the background.
        ++_selectionRequestGeneration;
        _operation?.Cancel();
    }

    public void Clear()
    {
        ++_generation; ++_selectionGeneration;
        Cancel();
        _session = null;
        _cache.Clear(); _touch = 0;
        _conversations = Array.Empty<PsnConversation>();
        SetView(null, Array.Empty<PsnTextMessage>(), true, "Sign in to load existing conversations.");
        RaiseOnUiThread(nameof(Conversations));
    }

    // Native login generation, not online ID or UI display name, owns the cache.
    // Never use stale IDs even if a caller has not yet observed account change.
    private bool CheckSession(bool establish = false)
    {
        if (_disposed) return false;
        if (!IsAvailable || _bridge is null)
        {
            Clear(); StatusMessage = "Messaging is unavailable in this native build."; return false;
        }
        if (!CurrentSession)
        {
            Clear();
            if (!establish || IsBusy) return false;
            _session = _bridge.ConversationSession;
        }
        return true;
    }

    public async Task RefreshConversationsAsync(CancellationToken token = default)
    {
        if (token.IsCancellationRequested || !CheckSession(establish: true) || IsBusy || _bridge is null || _session is not long session) return;
        long generation = _generation, selectionGeneration = _selectionGeneration;
        bool current() => SameSession(session,generation) && _selectionGeneration==selectionGeneration;
        await Execute(async ct =>
        {
            var result = await _bridge.ListConversationsAsync(session,ct).ConfigureAwait(true);
            if (!current()) return;
            if (ct.IsCancellationRequested) { ReportUnconfirmed(false,true); return; }
            if (!result.Success) { ReportFailure(result.Error); return; }
            var received = result.Value!;
            var list = SameList(_conversations,received) ? _conversations : received;
            bool listChanged = !ReferenceEquals(_conversations,list);
            var keys = list.Select(x=>x.Key).ToHashSet();
            foreach (var key in _cache.Keys.Where(key=>!keys.Contains(key)).ToArray()) _cache.Remove(key);
            var chosen = _selected is { } selected ? list.FirstOrDefault(x=>x.Key == selected.Key) : null;
            _conversations = list;
            if (chosen is not null)
            {
                // The native list is authoritative about membership and metadata;
                // refreshing it need not refetch or erase already fetched history.
                SetView(chosen, Messages, _complete, "Conversations refreshed.");
            }
            else
            {
                ++_selectionGeneration;
                SetView(null, Array.Empty<PsnTextMessage>(), true,
                    list.Count == 0 ? "No existing conversations." : "Choose a direct or group conversation.");
            }
            if (listChanged) RaiseOnUiThread(nameof(Conversations));
        },token,current).ConfigureAwait(true);
    }

    public async Task<bool> SelectAsync(ConversationKey key,CancellationToken token = default)
    {
        if (token.IsCancellationRequested || !CheckSession() || IsSending || _bridge is null || _session is not long session) return false;
        var chosen = Conversations.SingleOrDefault(x=>x.Key == key);
        if (chosen is null) return false;
        long generation = _generation, selectionGeneration = ++_selectionGeneration;
        long requestGeneration = ++_selectionRequestGeneration;
        // A user may change threads during a read or a list refresh. Show only
        // that thread's cache immediately, then wait for cancellation to settle
        // before issuing another native request. Never cancel an explicit send.
        Task? previous = _operationFinished?.Task;
        if (previous is not null) _operation?.Cancel();
        if (_cache.TryGetValue(key,out var entry))
        {
            _cache[key] = entry with { Touched = ++_touch };
            SetView(chosen, entry.Messages, entry.Complete, "Showing cached messages; refreshing…");
        }
        else SetView(chosen, Array.Empty<PsnTextMessage>(), true, "Loading conversation…");
        if (previous is not null) await previous.ConfigureAwait(true);
        if (token.IsCancellationRequested || _selectionRequestGeneration!=requestGeneration || !SameSelection(session,generation,key,selectionGeneration) || IsBusy) return false;
        return await ReadAsync("",false,token).ConfigureAwait(true);
    }

    public Task<bool> RefreshSelectedAsync(CancellationToken token = default) => ReadAsync("",false,token);

    public Task<bool> LoadOlderAsync(CancellationToken token = default) => CanLoadOlder
        ? ReadAsync(Messages[0].Id,true,token) : Task.FromResult(false);

    private async Task<bool> ReadAsync(string before,bool older,CancellationToken token)
    {
        if (token.IsCancellationRequested || !CheckSession() || !CanSend || _bridge is null || _session is not long session || Selected is not { } selected) return false;
        long generation = _generation, selectionGeneration = _selectionGeneration;
        bool current() => SameSelection(session,generation,selected.Key,selectionGeneration);
        bool ok = false;
        await Execute(async ct =>
        {
            var result = await _bridge.ReadThreadAsync(session,selected.Key,before,ct).ConfigureAwait(true);
            if (!current()) return;
            if (ct.IsCancellationRequested) { ReportUnconfirmed(false,true); return; }
            if (!result.Success) { ReportFailure(result.Error); return; }
            var page=result.Value!;
            var old = _cache.GetValueOrDefault(selected.Key);
            var merged = MergeMessages(old?.Messages ?? Array.Empty<PsnTextMessage>(),page.Messages,older);
            // Preserve a previously complete cached history when refreshing the
            // newest page; a limited recent page does not mean history was lost.
            bool complete = page.Complete || (old?.Complete ?? false) || (older && !page.Messages.Any(x=>x.Id!=before));
            var entry = Store(selected.Key,merged,complete);
            PublishThread(entry,entry.Messages.Count == 0 ? "No messages in this conversation." : "Conversation loaded.",updateLatest: !older);
            ok=true;
        },token,current).ConfigureAwait(true);
        return ok;
    }

    /// <summary>Called exactly once on an explicit Send gesture. No optimistic echo,
    /// auto resend, or implicit recipient inference.</summary>
    public async Task<bool> SendAsync(string text,CancellationToken token = default)
    {
        if (token.IsCancellationRequested || !CheckSession() || !CanSend || _bridge is null || _session is not long session || Selected is not { } selected) return false;
        if (!ConversationJson.ValidText(text)) { StatusMessage="Enter text of 1–512 UTF-16 code units."; return false; }
        long generation = _generation, selectionGeneration = _selectionGeneration;
        bool current() => SameSelection(session,generation,selected.Key,selectionGeneration);
        bool ok=false;
        await Execute(async ct =>
        {
            var result=await _bridge.SendTextAsync(session,selected.Key,text.Trim(),ct).ConfigureAwait(true);
            if (!current()) return;
            if (result.Error == ConversationError.SessionChanged) { Clear(); return; }
            if (ct.IsCancellationRequested || !result.Success)
            { StatusMessage="Send not confirmed. Refresh before sending again."; return; }
            var confirmed=result.Value!;
            if (!confirmed.IsText || !confirmed.IsOwnMessage)
            { StatusMessage="Send not confirmed. Refresh before sending again."; return; }
            var old = _cache.GetValueOrDefault(selected.Key);
            var entry = Store(selected.Key,MergeMessages(old?.Messages ?? Array.Empty<PsnTextMessage>(),new[]{confirmed},false),old?.Complete ?? false);
            PublishThread(entry,"Message sent.",updateLatest:true,confirmedSend:confirmed); ok=true;
        },token,current,sending:true).ConfigureAwait(true);
        return ok;
    }

    private bool SameSession(long session,long generation) => !_disposed && _generation==generation && _session==session && _bridge?.ConversationSession==session;
    private bool SameSelection(long session,long generation,ConversationKey key,long selectionGeneration) =>
        SameSession(session,generation) && _selectionGeneration==selectionGeneration && Selected?.Key==key;

    private async Task Execute(Func<CancellationToken,Task> work,CancellationToken external,Func<bool> current,bool sending=false)
    {
        if (_operation is not null || _disposed || external.IsCancellationRequested) return;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(external);
        var finished=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _operation=cts; _operationFinished=finished; _isSending=sending; NotifyControls();
        try { await work(cts.Token).ConfigureAwait(true); }
        catch (OperationCanceledException) { if (current()) ReportUnconfirmed(sending,cts.IsCancellationRequested); }
        catch (Exception) { if (current()) ReportUnconfirmed(sending,cts.IsCancellationRequested); }
        finally
        {
            _operation=null; _operationFinished=null; _isSending=false;
            if (_session is not null && !CurrentSession) Clear();
            NotifyControls();
            finished.TrySetResult(true);
        }
    }

    private void ReportUnconfirmed(bool sending,bool cancelled)
    {
        if (sending) StatusMessage="Send not confirmed. Refresh before sending again.";
        else StatusMessage=CachedStatus(cancelled ? "Request cancelled." : "Request not confirmed.");
    }

    private void ReportFailure(ConversationError error)
    {
        if (error == ConversationError.SessionChanged) { Clear(); return; }
        StatusMessage=CachedStatus(ErrorText(error));
    }

    private string CachedStatus(string message) => Messages.Count > 0 || Conversations.Count > 0
        ? message + " Showing cached content." : message;

    private static string ErrorText(ConversationError error) => error switch
    {
        ConversationError.Unavailable=>"Messaging is unavailable in this native build.",
        ConversationError.SessionChanged=>"Sign in to load existing conversations.",
        ConversationError.Cancelled=>"Request cancelled.",
        ConversationError.Busy=>"Please wait for the other messaging request.",
        ConversationError.Invalid=>"Refresh and select an existing conversation.",
        _=>"Could not confirm the messaging request. Refresh and try again."
    };

    // New provider copies win for duplicate IDs. Preserve page anchors for
    // undated items, while sorting entries with valid timestamps chronologically.
    internal static IReadOnlyList<PsnTextMessage> MergeMessages(IReadOnlyList<PsnTextMessage> existing,IReadOnlyList<PsnTextMessage> incoming,bool older)
    {
        var ordered=existing.ToList();
        var known=ordered.Select(m=>m.Id).ToHashSet(StringComparer.Ordinal);
        var pending=new List<PsnTextMessage>();
        string? anchor=null;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var message in incoming)
        {
            if(!seen.Add(message.Id)) continue;
            if(!known.Contains(message.Id)) { pending.Add(message); continue; }
            int index=ordered.FindIndex(m=>m.Id==message.Id);
            if(pending.Count>0) { ordered.InsertRange(index,pending); pending.Clear(); }
            index=ordered.FindIndex(m=>m.Id==message.Id);
            ordered[index]=message; anchor=message.Id;
        }
        if(pending.Count>0)
        {
            int index=anchor is not null ? ordered.FindIndex(m=>m.Id==anchor)+1 : older ? 0 : ordered.Count;
            ordered.InsertRange(index,pending);
        }
        var dated=new Queue<PsnTextMessage>(ordered.Where(x=>x.SentAtUtc.HasValue).OrderBy(x=>x.SentAtUtc));
        return ordered.Select(x=>x.SentAtUtc.HasValue ? dated.Dequeue() : x).ToArray();
    }

    private static bool SameList(IReadOnlyList<PsnConversation> a,IReadOnlyList<PsnConversation> b) =>
        a.Count == b.Count && a.Zip(b).All(pair => pair.First.Key==pair.Second.Key &&
            pair.First.IsGroup==pair.Second.IsGroup && pair.First.Name==pair.Second.Name &&
            Equals(pair.First.Latest,pair.Second.Latest) && pair.First.UpdatedAtUtc==pair.Second.UpdatedAtUtc &&
            pair.First.Unread==pair.Second.Unread && pair.First.Favorite==pair.Second.Favorite &&
            pair.First.Members.SequenceEqual(pair.Second.Members));

    private void PublishThread(ThreadCache entry,string status,bool updateLatest,PsnTextMessage? confirmedSend=null)
    {
        var selected=Selected;
        bool listChanged=false;
        if(updateLatest && selected is not null && entry.Messages.LastOrDefault() is { } latest)
        {
            var preview=selected.Latest;
            // Only use returned provider data. Do not infer a read receipt or
            // override a newer list preview if the latest read is lagging.
            bool safe=preview is null || preview.Id==latest.Id ||
                (preview.SentAtUtc is { } oldTime && latest.SentAtUtc is { } newTime && newTime>=oldTime) ||
                entry.Messages.Any(m=>m.Id==preview.Id) ||
                (confirmedSend?.Id==latest.Id && preview.SentAtUtc is null);
            if(safe && !Equals(preview,latest))
            {
                var updated=selected with { Latest=latest, UpdatedAtUtc=latest.SentAtUtc ?? selected.UpdatedAtUtc };
                _conversations=_conversations.Select(x=>x.Key==updated.Key?updated:x).ToArray();
                selected=updated; listChanged=true;
            }
        }
        SetView(selected,entry.Messages,entry.Complete,status);
        if(listChanged) RaiseOnUiThread(nameof(Conversations));
    }

    private static long Size(PsnTextMessage message) => (long)message.Id.Length+message.Text.Length+message.SenderOnlineId.Length+message.SenderAccountId.Length;

    private ThreadCache Store(ConversationKey key,IReadOnlyList<PsnTextMessage> messages,bool complete)
    {
        long chars=0; int first=messages.Count;
        // Keep newest data; reaching a local bound stops pagination for this
        // cached history. No unbounded pages or payload retention.
        for(int i=messages.Count-1;i>=0 && messages.Count-i<=MaxCachedMessagesPerThread;i--)
        {
            long next=Size(messages[i]);
            if(chars+next>MaxCachedCharsPerThread) break;
            chars+=next; first=i;
        }
        var retained=first==0 ? messages : messages.Skip(first).ToArray();
        if(_cache.TryGetValue(key,out var previous) && previous.Messages.SequenceEqual(retained)) retained=previous.Messages;
        var entry=new ThreadCache(retained,complete || first>0 || retained.Count>=MaxCachedMessagesPerThread,chars,++_touch);
        _cache[key]=entry;
        long total=_cache.Values.Sum(x=>x.Chars);
        foreach(var victim in _cache.Where(x=>x.Key!=key).OrderBy(x=>x.Value.Touched).ToArray())
        {
            if(_cache.Count<=MaxCachedThreads && total<=MaxCachedChars) break;
            _cache.Remove(victim.Key); total-=victim.Value.Chars;
        }
        return entry;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed=true; Clear();
    }
}
