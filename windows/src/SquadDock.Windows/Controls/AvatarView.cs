// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Automation;
using System.Net.Http;
using global::Windows.Storage.Streams;

namespace SquadDock.Windows.Controls;

/// <summary>Only the bridge-provided validated HTTPS avatar is rendered. If it is absent or fails, initials remain visible with an honest tooltip.</summary>
public sealed class AvatarView : UserControl
{
    public static readonly DependencyProperty InitialsProperty = DependencyProperty.Register(nameof(Initials), typeof(string), typeof(AvatarView), new PropertyMetadata("?", Changed));
    public static readonly DependencyProperty AvatarUrlProperty = DependencyProperty.Register(nameof(AvatarUrl), typeof(Uri), typeof(AvatarView), new PropertyMetadata(null, Changed));
    public string Initials { get => (string)GetValue(InitialsProperty); set => SetValue(InitialsProperty, value); }
    public Uri? AvatarUrl { get => (Uri?)GetValue(AvatarUrlProperty); set => SetValue(AvatarUrlProperty, value); }
    private readonly TextBlock _initials = new() { Text = "?", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Image _photo = new() { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
    private Uri? _loadedUri;
    private long _loadedGeneration = -1;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false }) { Timeout = TimeSpan.FromSeconds(10) };
    private sealed record CachedAvatar(Task<byte[]?> Bytes, DateTimeOffset Expires);
    private static readonly Dictionary<Uri, CachedAvatar> Cache = new();
    private static CancellationTokenSource CacheLifetime = new();
    private static long CacheGeneration;
    public static void ResetCache()
    {
        CancellationTokenSource old;
        lock (Cache)
        {
            old = CacheLifetime;
            CacheLifetime = new CancellationTokenSource();
            CacheGeneration++;
            Cache.Clear();
        }
        old.Cancel(); old.Dispose();
    }
    private static readonly SemaphoreSlim Downloads = new(4);
    private const int MaxBytes = 1024 * 1024;
    private static bool Allowed(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
        new[] { "playstation.com", "playstation.net", "sony.com", "sonyentertainmentnetwork.com" }.Any(d => uri.IdnHost == d || uri.IdnHost.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));
    private static Task<byte[]?> LoadAsync(Uri uri)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(uri, out var cached) && cached.Expires > DateTimeOffset.UtcNow &&
                (!cached.Bytes.IsCompletedSuccessfully || cached.Bytes.Result is not null)) return cached.Bytes;
            Cache.Remove(uri);
            if (Cache.Count >= 64) Cache.Remove(Cache.Keys.First());
            var bytes = DownloadAsync(uri, CacheLifetime.Token);
            Cache[uri] = new CachedAvatar(bytes, DateTimeOffset.UtcNow.AddMinutes(10));
            return bytes;
        }
    }
    private static async Task<byte[]?> DownloadAsync(Uri uri, CancellationToken lifetime)
    {
#if SQUADDOCK_QA_FIXTURE
        await Task.Yield();
        if (lifetime.IsCancellationRequested) return null;
        if (uri.AbsoluteUri == "https://image.playstation.com/squadock-fixture.png")
            return Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAACAAAAAgCAIAAAD8GO2jAAAAUUlEQVR4nGPQWJACRzZRd+CIWuIMNDUdyGWgqelQC2hnOsgCmpqOYgGNYpuBpqZDLaBpSmWgqemj+WA0H4zmg9F8MJoPRvPBaD4YzQdDJx8AAPAVPEygz7mQAAAAAElFTkSuQmCC");
        return null;
#else
        bool acquired = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await Downloads.WaitAsync(timeout.Token).ConfigureAwait(false);
            acquired = true;
            for (int i = 0; i < 4; i++)
            {
                if (!Allowed(uri)) return null;
                using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is Uri next)
                { uri = next.IsAbsoluteUri ? next : new Uri(uri, next); continue; }
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes ||
                    response.Content.Headers.ContentType?.MediaType is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif" or "image/bmp")) return null;
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream(); byte[] chunk = new byte[8192];
                int count; while ((count = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
                { if (buffer.Length + count > MaxBytes) return null; buffer.Write(chunk, 0, count); }
                return buffer.Length > 0 ? buffer.ToArray() : null;
            }
        }
        catch (Exception) { }
        finally { if (acquired) Downloads.Release(); }
        return null;
#endif
    }
    public AvatarView()
    {
        var grid = new Grid(); grid.Children.Add(_initials); grid.Children.Add(_photo);
        var border = new Border { CornerRadius = new CornerRadius(8), Child = grid, Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 219, 228, 238)) };
        _initials.Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 40, 63, 91));
        Content = border;
        ToolTipService.SetToolTip(this, "Profile avatar unavailable — initials shown.");
    }
    private static void Changed(DependencyObject dependency, DependencyPropertyChangedEventArgs args) => ((AvatarView)dependency).Update();
    private async void Update()
    {
        _initials.Text = string.IsNullOrWhiteSpace(Initials) ? "?" : Initials;
        Uri? uri = AvatarUrl;
        long generation;
        lock (Cache) generation = CacheGeneration;
        if (uri == _loadedUri && generation == _loadedGeneration) return;
        _loadedGeneration = generation;
        _loadedUri = uri; _photo.Source = null; _photo.Visibility = Visibility.Collapsed; _initials.Visibility = Visibility.Visible;
        ToolTipService.SetToolTip(this, "Profile avatar unavailable — initials shown.");
        AutomationProperties.SetName(_photo, "Profile avatar unavailable");
        if (uri is null || !Allowed(uri)) return;
        try
        {
            var bytes = await LoadAsync(uri);
            if (bytes is null || _loadedUri != uri || generation != CacheGeneration) return;
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes); await writer.StoreAsync(); await writer.FlushAsync(); writer.DetachStream();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage { DecodePixelWidth = 72, DecodePixelHeight = 72 };
            await bitmap.SetSourceAsync(stream);
            if (_loadedUri != uri || generation != CacheGeneration || bitmap.PixelWidth == 0) return;
            _photo.Source = bitmap; _photo.Visibility = Visibility.Visible; _initials.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(_photo, "PlayStation profile avatar");
            ToolTipService.SetToolTip(this, "PlayStation profile avatar");
        }
        catch (Exception)
        {
            if (_loadedUri == uri && generation == CacheGeneration) { _photo.Source = null; ToolTipService.SetToolTip(this, "Profile avatar could not load — initials shown."); }
        }
    }
}
