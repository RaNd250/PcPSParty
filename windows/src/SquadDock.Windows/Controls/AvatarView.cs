// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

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
    public AvatarView()
    {
        var grid = new Grid(); grid.Children.Add(_initials); grid.Children.Add(_photo);
        var border = new Border { CornerRadius = new CornerRadius(8), Child = grid, Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 219, 228, 238)) };
        _initials.Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 40, 63, 91));
        Content = border;
        ToolTipService.SetToolTip(this, "Profile avatar unavailable — initials shown.");
    }
    private static void Changed(DependencyObject dependency, DependencyPropertyChangedEventArgs args) => ((AvatarView)dependency).Update();
    private void Update()
    {
        _initials.Text = string.IsNullOrWhiteSpace(Initials) ? "?" : Initials;
        Uri? uri = AvatarUrl;
        if (uri == _loadedUri) return;
        _loadedUri = uri; _photo.Source = null; _photo.Visibility = Visibility.Collapsed; _initials.Visibility = Visibility.Visible;
        ToolTipService.SetToolTip(this, "Profile avatar unavailable — initials shown.");
        if (uri is null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return;
        string host = uri.IdnHost.ToLowerInvariant();
        if (!new[] { "playstation.com", "playstation.net", "sony.com", "sonyentertainmentnetwork.com" }.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal))) return;
        try
        {
            var bitmap = new BitmapImage { DecodePixelWidth = 72, DecodePixelHeight = 72 };
            bitmap.ImageOpened += (_, _) => { if (ReferenceEquals(_photo.Source, bitmap)) { _photo.Visibility = Visibility.Visible; _initials.Visibility = Visibility.Collapsed; ToolTipService.SetToolTip(this, "PlayStation profile avatar"); } };
            bitmap.ImageFailed += (_, _) => { if (ReferenceEquals(_photo.Source, bitmap)) { _photo.Source = null; _photo.Visibility = Visibility.Collapsed; _initials.Visibility = Visibility.Visible; ToolTipService.SetToolTip(this, "Profile avatar could not load — initials shown."); } };
            _photo.Source = bitmap; bitmap.UriSource = uri;
        }
        catch (Exception) { _photo.Source = null; }
    }
}
