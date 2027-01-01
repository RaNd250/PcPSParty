// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Models;
using SquadDock.Core.SquadBridge;

namespace SquadDock.Core.ViewModels;

/// <summary>UI-thread foreground-only, selected existing conversation messaging.
/// Clear must be called on account changes/sign-out/window shutdown.
/// No persistence, read receipts, background polling, or automatic send retry.</summary>
public sealed class ConversationViewModel : ViewModelBase, IDisposable
{
    private readonly IConversationBridge? _bridge;
    private CancellationTokenSource? _operation;
    private long? _session;
    private IReadOnlyList<PsnConversation> _conversations = Array.Empty<PsnConversation>();
    private IReadOnlyList<PsnTextMessage> _messages = Array.Empty<PsnTextMessage>();
    private PsnConversation? _selected;
    private bool _complete = true;
    private string _status = "Sign in and refresh existing conversations.";
    private bool _disposed;

    public ConversationViewModel(ISquadBridge? bridge) => _bridge = bridge as IConversationBridge;
    internal ConversationViewModel(IConversationBridge bridge) => _bridge = bridge;

    public bool IsAvailable => !_disposed && _bridge?.IsMessagingAvailable == true;
    public bool IsBusy => _operation is not null;
    public bool CanSend => IsAvailable && !IsBusy && _selected is not null && CurrentSession;
    public bool CanLoadOlder => CanSend && !_complete && _messages.Count > 0;
    private bool CurrentSession => _session is long session && _bridge?.ConversationSession == session;

    public IReadOnlyList<PsnConversation> Conversations { get => _conversations; private set => Set(ref _conversations,value); }
    public IReadOnlyList<PsnTextMessage> Messages { get => _messages; private set => Set(ref _messages,value); }
    public PsnConversation? Selected { get => _selected; private set => Set(ref _selected,value); }
    public string StatusMessage { get => _status; private set => Set(ref _status,value); }

    private void NotifyControls()
    {
        RaiseOnUiThread(nameof(IsAvailable)); RaiseOnUiThread(nameof(IsBusy));
        RaiseOnUiThread(nameof(CanSend)); RaiseOnUiThread(nameof(CanLoadOlder));
    }

    /// <summary>Cancel work without replacing ownership of an outstanding native request.</summary>
    public void Cancel() => _operation?.Cancel();

    public void Clear()
    {
        Cancel();
        _session = null;
        Conversations = Array.Empty<PsnConversation>();
        Selected = null;
        Messages = Array.Empty<PsnTextMessage>();
        _complete = true;
        StatusMessage = "Sign in and refresh existing conversations.";
        NotifyControls();
    }

    public async Task RefreshConversationsAsync(CancellationToken token = default)
    {
        if (_disposed || IsBusy) return;
        if (!IsAvailable || _bridge is null)
        {
            Clear(); StatusMessage = "Messaging is unavailable in this native build."; return;
        }
        // Never preserve a selection across refresh or identity changes; the user
        // must choose a conversation from the actual session's listing again.
        Clear();
        long session = _bridge.ConversationSession;
        await Execute(async ct =>
        {
            var result = await _bridge.ListConversationsAsync(session,ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested || !SameSession(session)) return;
            if (result.Success)
            {
                _session = session;
                Conversations = result.Value!;
                StatusMessage = Conversations.Count == 0 ? "No existing conversations." : "Choose a direct or group conversation.";
            }
            else StatusMessage = ErrorText(result.Error);
        },token).ConfigureAwait(true);
    }

    public async Task<bool> SelectAsync(ConversationKey key,CancellationToken token = default)
    {
        if (_disposed || IsBusy || !CurrentSession || !IsAvailable || _bridge is null) return false;
        var chosen = Conversations.SingleOrDefault(x=>x.Key == key);
        if (chosen is null) return false;
        Selected = chosen; Messages = Array.Empty<PsnTextMessage>(); _complete = true; NotifyControls();
        return await ReadAsync("",false,token).ConfigureAwait(true);
    }

    public Task<bool> RefreshSelectedAsync(CancellationToken token = default) => ReadAsync("",false,token);

    public Task<bool> LoadOlderAsync(CancellationToken token = default) => CanLoadOlder
        ? ReadAsync(Messages[0].Id,true,token) : Task.FromResult(false);

    private async Task<bool> ReadAsync(string before,bool older,CancellationToken token)
    {
        if (!CanSend || _bridge is null || _session is not long session || Selected is not { } selected) return false;
        bool ok = false;
        await Execute(async ct =>
        {
            var result = await _bridge.ReadThreadAsync(session,selected.Key,before,ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested || !SameSelection(session,selected.Key)) return;
            if (!result.Success) { StatusMessage=ErrorText(result.Error); return; }
            var page=result.Value!;
            // Keep at most five bounded native pages; never crawl automatically.
            // Retain newest data, even when the user requests older messages.
            Messages=(older ? page.Messages.Concat(Messages) : page.Messages)
                .DistinctBy(x=>x.Id).TakeLast(ConversationJson.MaxMessages*5).ToArray();
            _complete=page.Complete || (older && !page.Messages.Any(x=>x.Id!=before)) || Messages.Count>=ConversationJson.MaxMessages*5;
            StatusMessage="Conversation loaded."; ok=true;
        },token).ConfigureAwait(true);
        return ok;
    }

    /// <summary>Called exactly once on an explicit Send gesture. No optimistic echo,
    /// auto resend, or implicit recipient inference.</summary>
    public async Task<bool> SendAsync(string text,CancellationToken token = default)
    {
        if (!CanSend || _bridge is null || _session is not long session || Selected is not { } selected) return false;
        if (!ConversationJson.ValidText(text)) { StatusMessage="Enter text of 1–512 UTF-16 code units."; return false; }
        bool ok=false;
        await Execute(async ct =>
        {
            var result=await _bridge.SendTextAsync(session,selected.Key,text.Trim(),ct).ConfigureAwait(true);
            if (!SameSelection(session,selected.Key)) return;
            if (ct.IsCancellationRequested || !result.Success)
            { StatusMessage="Send not confirmed. Refresh before sending again."; return; }
            var confirmed=result.Value!;
            if (!confirmed.IsText || !confirmed.IsOwnMessage)
            { StatusMessage="Send not confirmed. Refresh before sending again."; return; }
            Messages=Messages.Append(confirmed).DistinctBy(x=>x.Id).TakeLast(ConversationJson.MaxMessages*5).ToArray();
            StatusMessage="Message sent."; ok=true;
        },token).ConfigureAwait(true);
        return ok;
    }

    private bool SameSession(long session) => !_disposed && _bridge?.ConversationSession == session;
    private bool SameSelection(long session,ConversationKey key) => SameSession(session) && _session==session && Selected?.Key==key;

    private async Task Execute(Func<CancellationToken,Task> work,CancellationToken external)
    {
        if (_operation is not null || _disposed || external.IsCancellationRequested) return;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(external);
        _operation=cts; NotifyControls();
        try { await work(cts.Token).ConfigureAwait(true); }
        catch (OperationCanceledException) { if (!cts.IsCancellationRequested) StatusMessage="Request not confirmed."; }
        catch (Exception) { if (!cts.IsCancellationRequested) StatusMessage="Request not confirmed."; }
        finally
        {
            _operation=null;
            if (_session is not null && !CurrentSession) Clear();
            NotifyControls();
        }
    }

    private static string ErrorText(ConversationError error) => error switch
    {
        ConversationError.Unavailable=>"Messaging is unavailable in this native build.",
        ConversationError.SessionChanged=>"Sign in and refresh conversations.",
        ConversationError.Cancelled=>"Request cancelled.",
        ConversationError.Busy=>"Please wait for the other messaging request.",
        ConversationError.Invalid=>"Refresh and select an existing conversation.",
        _=>"Could not confirm the messaging request. Refresh and try again."
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed=true; Clear();
    }
}
