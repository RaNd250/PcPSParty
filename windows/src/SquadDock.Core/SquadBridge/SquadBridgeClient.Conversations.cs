// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;
using SquadDock.Core.Models;

namespace SquadDock.Core.SquadBridge;

public sealed partial class SquadBridgeClient
{
    private long _conversationSession;
    private object? _activeMessaging;
    private int _messagingInvalidating;
    private readonly HashSet<ConversationKey> _listedConversations = new();

    public long ConversationSession { get { lock (_gate) return _conversationSession; } }

    public bool IsMessagingAvailable
    {
        get { lock (_gate) return !_disposed && _native is IConversationNativeApi api && api.HasMessagingExports; }
    }

    // Existing login/re-login/sign-out/dispose take the gate. Retire the
    // messaging lease before they touch native lifetime; Monitor.Wait releases
    // the gate so the worker can finish and voice callbacks can keep progressing.
    private void InvalidateConversationSessionLocked()
    {
        if (_disposed) return;
        _conversationSession++;
        _listedConversations.Clear();
        _messagingInvalidating++;
        try
        {
            if (_activeMessaging is not null && _native is IConversationNativeApi api)
                SafeCancelLocked(api);
            while (_activeMessaging is not null) Monitor.Wait(_gate);
        }
        finally { _messagingInvalidating--; }
    }

    private void SafeCancelLocked(IConversationNativeApi api)
    {
        try { api.CancelMessaging(_handle); } catch (Exception) { /* Sanitized, no logging. */ }
    }

    private delegate int MessageCall(IConversationNativeApi api, IntPtr handle, out IntPtr json, out IntPtr error);

    public Task<ConversationResult<IReadOnlyList<PsnConversation>>> ListConversationsAsync(long session, CancellationToken token)
        => RunMessaging(session, null, (IConversationNativeApi api, IntPtr h, out IntPtr j, out IntPtr e) => api.ListConversations(h,out j,out e),
            ConversationJson.Conversations, token, true);

    public Task<ConversationResult<ConversationPage>> ReadThreadAsync(long session, ConversationKey key, string before, CancellationToken token)
    {
        if (key is null || !ConversationJson.ValidId(key.GroupId) || !ConversationJson.ValidId(key.ThreadId) ||
            (before is null || (before.Length != 0 && !ConversationJson.ValidId(before))))
            return Task.FromResult(new ConversationResult<ConversationPage>(null,ConversationError.Invalid));
        return RunMessaging(session,key,(IConversationNativeApi api,IntPtr h,out IntPtr j,out IntPtr e) =>
            api.ReadThread(h,key.GroupId,key.ThreadId,before,out j,out e),ConversationJson.Thread,token);
    }

    public Task<ConversationResult<PsnTextMessage>> SendTextAsync(long session, ConversationKey key, string text, CancellationToken token)
    {
        if (key is null || !ConversationJson.ValidId(key.GroupId) || !ConversationJson.ValidId(key.ThreadId) ||
            !ConversationJson.ValidText(text))
            return Task.FromResult(new ConversationResult<PsnTextMessage>(null,ConversationError.Invalid));
        return RunMessaging(session,key,(IConversationNativeApi api,IntPtr h,out IntPtr j,out IntPtr e) =>
            api.SendText(h,key.GroupId,key.ThreadId,text.Trim(),out j,out e),ConversationJson.ReadMessage,token);
    }

    private async Task<ConversationResult<T>> RunMessaging<T>(long session, ConversationKey? key, MessageCall call,
        Func<string,T?> parse, CancellationToken token, bool listing = false) where T : class
    {
        var lease = new object();
        IConversationNativeApi api;
        IntPtr handle;
        lock (_gate)
        {
            if (_disposed || _messagingInvalidating != 0 || session != _conversationSession || _native.IsSignedIn(_handle) == 0)
                return new(null,ConversationError.SessionChanged);
            if (_native is not IConversationNativeApi m || !m.HasMessagingExports) return new(null,ConversationError.Unavailable);
            if (token.IsCancellationRequested) return new(null,ConversationError.Cancelled);
            if (_activeMessaging is not null) return new(null,ConversationError.Busy);
            if (key is not null && !_listedConversations.Contains(key)) return new(null,ConversationError.Invalid);
            if (listing) _listedConversations.Clear();
            _activeMessaging = lease; api = m; handle = _handle;
        }

        // Register cancellation on this lease only. It cannot cancel a later request
        // or call native after close. The ordinary audio gate is NOT held during I/O.
        try
        {
            using var registration = token.Register(() =>
            {
                lock (_gate)
                    if (ReferenceEquals(_activeMessaging,lease) && !_disposed)
                        SafeCancelLocked(api);
            });
            var value = await Task.Run<ConversationResult<T>>(() =>
            {
                if (token.IsCancellationRequested) return new ConversationResult<T>(null,ConversationError.Cancelled);
                IntPtr json = IntPtr.Zero;
                try
                {
                    var code = call(api,handle,out json,out _).ToSquadBridgeError();
                    if (token.IsCancellationRequested) return new(null,ConversationError.Cancelled);
                    if (code != SquadBridgeError.Ok || json == IntPtr.Zero)
                        return new(null,code switch
                        {
                            SquadBridgeError.NotSignedIn or SquadBridgeError.NotOpen=>ConversationError.SessionChanged,
                            SquadBridgeError.InvalidArg=>ConversationError.Invalid,
                            SquadBridgeError.Busy=>ConversationError.Busy,
                            _=>ConversationError.Failed
                        });
                    T? parsed = parse(Marshal.PtrToStringUTF8(json) ?? "");
                    return parsed is null ? new(null,ConversationError.Failed) : new(parsed,ConversationError.None);
                }
                catch (EntryPointNotFoundException) { return new(null,ConversationError.Unavailable); }
                catch (Exception) { return new(null,ConversationError.Failed); }
                finally { if (json != IntPtr.Zero) _native.FreeString(json); }
            }).ConfigureAwait(false);
            lock (_gate)
            {
                if (session != _conversationSession || _disposed || _messagingInvalidating != 0) return new(null,ConversationError.SessionChanged);
                if (token.IsCancellationRequested) return new(null,ConversationError.Cancelled);
                if (listing && value.Value is IReadOnlyList<PsnConversation> conversations && value.Success)
                    foreach (var c in conversations) _listedConversations.Add(c.Key);
                return value;
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeMessaging,lease)) _activeMessaging = null;
                Monitor.PulseAll(_gate);
            }
        }
    }
}
