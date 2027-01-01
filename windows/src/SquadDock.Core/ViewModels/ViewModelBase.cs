// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SquadDock.Core.ViewModels;

/// <summary>
/// Common INotifyPropertyChanged plumbing for the bridge-backed view models.
/// Captures <see cref="SynchronizationContext.Current"/> at construction time
/// (the WinUI shell constructs every view model on the UI thread, which
/// Program.cs already installs a DispatcherQueueSynchronizationContext on) so
/// that property-change notifications raised from a worker thread — an
/// <see cref="SquadDock.Core.SquadBridge.ISquadBridge"/> status callback can
/// fire on a bridge-owned native thread at any time, and the async action
/// methods below offload blocking bridge calls to the thread pool — are
/// always marshaled back to that captured context before touching anything a
/// XAML binding or event handler reads. In a test host with no
/// SynchronizationContext installed, notifications simply run synchronously
/// on the calling thread, which keeps tests deterministic.
/// </summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }
        field = value;
        RaiseOnUiThread(propertyName);
    }

    protected void RaiseOnUiThread([CallerMemberName] string? propertyName = null)
    {
        if (_uiContext is not null && _uiContext != SynchronizationContext.Current)
        {
            _uiContext.Post(_ => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName)), null);
        }
        else
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
