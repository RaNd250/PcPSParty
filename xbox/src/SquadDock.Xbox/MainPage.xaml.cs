using System;
using SquadDock.Core;
using Windows.System;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace SquadDock.Xbox
{
    // Thin view over the pure reducer. It renders AppState, translates gamepad/keyboard
    // input into AppActions, and depends only on the service interfaces.
    public sealed partial class MainPage : Page
    {
        private static readonly Screen[] AllScreens =
            { Screen.Party, Screen.Friends, Screen.Voice, Screen.Settings };

        private AppState _state;
        private IPartyService _party;
        private IFriendsService _friends;
        private IAudioService _audio = new UnavailableAudioService();
        private bool _fixturesFailed;

        public MainPage()
        {
            InitializeComponent();
            Loaded += OnPageLoaded;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        private async void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnPageLoaded;
            FixtureData data;
            try
            {
                data = await FixtureLoader.LoadAsync();
            }
            catch (Exception)
            {
                _fixturesFailed = true;
                data = new FixtureData(new PartyMember[0], new Friend[0]);
            }

            OfflineFixtureService service = new OfflineFixtureService(data);
            _party = service;
            _friends = service;
            _state = AppState.Initial(_party.GetMembers().Count, _friends.GetFriends().Count);
            Render();
        }

        private void Dispatch(AppAction action)
        {
            if (_state == null)
            {
                return;
            }
            AppState next = Reducer.Reduce(_state, action);
            if (!ReferenceEquals(next, _state))
            {
                _state = next;
                Render();
            }
        }

        private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            AppAction action = null;
            switch (e.Key)
            {
                case VirtualKey.GamepadDPadUp:
                case VirtualKey.GamepadLeftThumbstickUp:
                case VirtualKey.Up:
                    action = AppAction.MoveFocus(-1);
                    break;
                case VirtualKey.GamepadDPadDown:
                case VirtualKey.GamepadLeftThumbstickDown:
                case VirtualKey.Down:
                    action = AppAction.MoveFocus(1);
                    break;
                case VirtualKey.GamepadDPadLeft:
                case VirtualKey.GamepadLeftThumbstickLeft:
                case VirtualKey.GamepadLeftShoulder:
                case VirtualKey.Left:
                case VirtualKey.PageUp:
                    action = AppAction.CycleScreen(-1);
                    break;
                case VirtualKey.GamepadDPadRight:
                case VirtualKey.GamepadLeftThumbstickRight:
                case VirtualKey.GamepadRightShoulder:
                case VirtualKey.Right:
                case VirtualKey.PageDown:
                    action = AppAction.CycleScreen(1);
                    break;
                case VirtualKey.GamepadB:
                case VirtualKey.Escape:
                    action = AppAction.Dismiss;
                    break;
            }

            // A / Enter are left to the focused Button, which raises Click (see OnItemClick).
            if (action != null && _state != null)
            {
                AppState before = _state;
                Dispatch(action);
                // Swallow the key only when it did something, so an idle B press is not eaten.
                e.Handled = !ReferenceEquals(before, _state);
            }
        }

        private void OnItemClick(object sender, RoutedEventArgs e)
        {
            int index = (int)((FrameworkElement)sender).Tag;
            // Keep the reducer's focus in step with what was actually activated.
            while (_state.FocusIndex != index)
            {
                AppState moved = Reducer.Reduce(_state, AppAction.MoveFocus(index > _state.FocusIndex ? 1 : -1));
                if (ReferenceEquals(moved, _state))
                {
                    break;
                }
                _state = moved;
            }
            Dispatch(AppAction.Activate);
        }

        // ---- rendering -------------------------------------------------------------

        private void Render()
        {
            AppState s = _state;
            bool hc = s.HighContrast;
            string background = hc ? Palette.HighContrastBackground : Palette.NormalBackground;
            string text = hc ? Palette.HighContrastText : Palette.NormalText;
            string accent = hc ? Palette.HighContrastAccent : Palette.NormalAccent;
            double scale = s.TextScale / 100.0;

            RootGrid.Background = Brush(background);
            AppTitle.Foreground = Brush(text);
            AppTitle.FontSize = 44 * scale;
            SampleBadge.Foreground = Brush(hc ? Palette.HighContrastMutedText : Palette.NormalMutedText);
            SampleBadge.FontSize = 26 * scale;
            HintText.Foreground = Brush(hc ? Palette.HighContrastMutedText : Palette.NormalMutedText);
            HintText.FontSize = 24 * scale;
            HintText.Text = "D-pad up/down: move    A: select    B: dismiss notice    "
                + "D-pad left/right or LB/RB: switch section";

            RenderNav(s, text, accent, scale);
            ContentPanel.Children.Clear();
            switch (s.Screen)
            {
                case Screen.Party: RenderParty(s); break;
                case Screen.Friends: RenderFriends(s); break;
                case Screen.Voice: RenderVoice(s); break;
                default: RenderSettings(s); break;
            }
            RenderNotice(s);
        }

        private void RenderNav(AppState s, string text, string accent, double scale)
        {
            NavBar.Children.Clear();
            foreach (Screen screen in AllScreens)
            {
                bool selected = screen == s.Screen;
                TextBlock tab = new TextBlock();
                // Selection is shown by brackets and weight as well as colour.
                tab.Text = selected ? "[ " + Title(screen) + " ]" : Title(screen);
                tab.FontSize = 32 * scale;
                tab.FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;
                tab.Foreground = Brush(selected ? accent : text);
                tab.Margin = new Thickness(0, 0, 40, 0);
                tab.IsTapEnabled = false;
                AutomationProperties.SetName(tab, "Section " + Title(screen) + (selected ? ", current" : ""));
                NavBar.Children.Add(tab);
            }
        }

        private void RenderParty(AppState s)
        {
            AddHeading("Party (fictional sample members)", s);
            if (_fixturesFailed || s.ItemCount() == 0)
            {
                AddEmpty(_fixturesFailed ? "Sample data could not be loaded." : "No sample party members.", s);
                return;
            }
            int i = 0;
            foreach (PartyMember m in _party.GetMembers())
            {
                AddItem(i++, m.Name, m.Role + " - " + m.VoiceState,
                    "Live party actions are unavailable in this prototype.", s);
            }
        }

        private void RenderFriends(AppState s)
        {
            AddHeading("Friends (fictional sample friends)", s);
            if (_fixturesFailed || s.ItemCount() == 0)
            {
                AddEmpty(_fixturesFailed ? "Sample data could not be loaded." : "No sample friends.", s);
                return;
            }
            int i = 0;
            foreach (Friend f in _friends.GetFriends())
            {
                AddItem(i++, f.Name, f.Presence,
                    "Messaging and calls are unavailable in this prototype.", s);
            }
        }

        private void RenderVoice(AppState s)
        {
            AddHeading("Voice", s);
            AddBody(_audio.StatusText, s);
            AddItem(0, "Join voice - unavailable in this prototype", null,
                "Not implemented. Does not use the microphone.", s);
            AddItem(1, "Mute microphone - unavailable in this prototype", null,
                "Not implemented. The microphone is never requested.", s);
        }

        private void RenderSettings(AppState s)
        {
            AddHeading("Settings (not saved between launches)", s);
            AddItem(AppState.SettingTextScale, "Text size: " + s.TextScale + "%", "Select to cycle 100%, 125%, 150%",
                "Changes text size on this screen.", s);
            AddItem(AppState.SettingHighContrast, "High contrast: " + (s.HighContrast ? "On" : "Off"),
                "Select to switch. Does not follow the system setting yet.", "Switches to a black and white theme.", s);
            AddItem(AppState.SettingReduceMotion, "Reduce motion: " + (s.ReduceMotion ? "On" : "Off"),
                "Stored only; the prototype has no animations yet.", "Preference only.", s);
        }

        private void RenderNotice(AppState s)
        {
            string message = NoticeMessage(s.Notice);
            bool hc = s.HighContrast;
            NoticeBar.Background = Brush(hc ? Palette.HighContrastNoticeBackground : Palette.NormalNoticeBackground);
            NoticeBar.BorderBrush = Brush(hc ? Palette.HighContrastNoticeText : Palette.NormalNoticeText);
            NoticeText.Foreground = Brush(hc ? Palette.HighContrastNoticeText : Palette.NormalNoticeText);
            NoticeText.FontSize = 28 * (s.TextScale / 100.0);
            if (message == null)
            {
                NoticeBar.Visibility = Visibility.Collapsed;
                NoticeText.Text = string.Empty;
                return;
            }
            NoticeBar.Visibility = Visibility.Visible;
            NoticeText.Text = "Notice: " + message;
            AutomationPeer peer = FrameworkElementAutomationPeer.FromElement(NoticeText);
            if (peer == null)
            {
                peer = FrameworkElementAutomationPeer.CreatePeerForElement(NoticeText);
            }
            if (peer != null)
            {
                peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }

        private static string NoticeMessage(NoticeCode code)
        {
            switch (code)
            {
                case NoticeCode.LivePartyUnavailable:
                    return "Live party actions are unavailable in this prototype. This screen shows fictional sample data only.";
                case NoticeCode.LiveFriendsUnavailable:
                    return "Messaging and calling friends is unavailable in this prototype. These are fictional sample friends.";
                case NoticeCode.VoiceCaptureNotImplemented:
                    return "Voice is not implemented. The microphone is not requested and nothing is recorded.";
                default:
                    return null;
            }
        }

        private static string Title(Screen screen)
        {
            return Wire.ToWire(screen).Substring(0, 1).ToUpperInvariant() + Wire.ToWire(screen).Substring(1);
        }

        // ---- building blocks ---------------------------------------------------------

        private void AddHeading(string heading, AppState s)
        {
            ContentPanel.Children.Add(MakeText(heading, 36, s.HighContrast ? Palette.HighContrastText : Palette.NormalText,
                true, s, new Thickness(0, 0, 0, 16)));
        }

        private void AddBody(string body, AppState s)
        {
            ContentPanel.Children.Add(MakeText(body, 28, s.HighContrast ? Palette.HighContrastMutedText : Palette.NormalMutedText,
                false, s, new Thickness(0, 0, 0, 24)));
        }

        private void AddEmpty(string message, AppState s)
        {
            // Focusable placeholder so controller input still reaches the page handler.
            ContentControl holder = new ContentControl();
            holder.IsTabStop = true;
            holder.UseSystemFocusVisuals = true;
            holder.Content = MakeText(message, 28, s.HighContrast ? Palette.HighContrastText : Palette.NormalText,
                false, s, new Thickness(8));
            AutomationProperties.SetName(holder, message);
            holder.Loaded += delegate { holder.Focus(FocusState.Programmatic); };
            ContentPanel.Children.Add(holder);
        }

        private void AddItem(int index, string title, string detail, string help, AppState s)
        {
            bool hc = s.HighContrast;
            bool focused = index == s.FocusIndex;
            string text = hc ? Palette.HighContrastText : Palette.NormalText;
            string muted = hc ? Palette.HighContrastMutedText : Palette.NormalMutedText;

            StackPanel body = new StackPanel();
            // The marker repeats the focus state so it is never conveyed by colour alone.
            body.Children.Add(MakeText((focused ? "\u25BA " : "") + title, 30, text, true, s, new Thickness(0)));
            if (detail != null)
            {
                body.Children.Add(MakeText(detail, 24, muted, false, s, new Thickness(0, 4, 0, 0)));
            }

            Button button = new Button();
            button.Content = body;
            button.Tag = index;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Padding = new Thickness(24, 16, 24, 16);
            button.Margin = new Thickness(0, 0, 0, 16);
            button.MinHeight = 96;
            button.Background = Brush(hc ? Palette.HighContrastSurface : Palette.NormalSurface);
            button.BorderBrush = Brush(focused ? (hc ? Palette.HighContrastFocus : Palette.NormalFocus) : muted);
            button.BorderThickness = new Thickness(focused ? 6 : 2);
            button.UseSystemFocusVisuals = true;
            button.IsTabStop = true;
            AutomationProperties.SetName(button, detail == null ? title : title + ", " + detail);
            AutomationProperties.SetHelpText(button, help);
            button.Click += OnItemClick;
            button.Loaded += delegate
            {
                if (_state != null && index == _state.FocusIndex)
                {
                    button.Focus(FocusState.Programmatic);
                }
            };
            ContentPanel.Children.Add(button);
        }

        private static TextBlock MakeText(string text, double size, string color, bool bold, AppState s, Thickness margin)
        {
            TextBlock block = new TextBlock();
            block.Text = text;
            block.FontSize = size * (s.TextScale / 100.0);
            block.FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal;
            block.Foreground = Brush(color);
            block.TextWrapping = TextWrapping.Wrap;
            block.Margin = margin;
            return block;
        }

        private static SolidColorBrush Brush(string hex)
        {
            byte r = Convert.ToByte(hex.Substring(1, 2), 16);
            byte g = Convert.ToByte(hex.Substring(3, 2), 16);
            byte b = Convert.ToByte(hex.Substring(5, 2), 16);
            return new SolidColorBrush(Color.FromArgb(255, r, g, b));
        }
    }
}
