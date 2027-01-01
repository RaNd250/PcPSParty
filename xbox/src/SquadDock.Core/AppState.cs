// SquadDock Xbox prototype - pure UI state (C# port of xbox/core/squaddock_state.py).
// No UWP, network, audio or storage dependencies: this file set is compiled both into
// the UWP app and into the plain .NET conformance runner. Conservative C# 7.3 only.

namespace SquadDock.Core
{
    public enum Screen
    {
        Party = 0,
        Friends = 1,
        Voice = 2,
        Settings = 3
    }

    public enum NoticeCode
    {
        None = 0,
        LivePartyUnavailable,
        LiveFriendsUnavailable,
        VoiceCaptureNotImplemented
    }

    public enum ActionKind
    {
        Unknown = 0,
        Navigate,
        CycleScreen,
        MoveFocus,
        Activate,
        Dismiss
    }

    public sealed class AppAction
    {
        public ActionKind Kind { get; private set; }
        public Screen Screen { get; private set; }
        public int Step { get; private set; }

        private AppAction(ActionKind kind, Screen screen, int step)
        {
            Kind = kind;
            Screen = screen;
            Step = step;
        }

        public static readonly AppAction Activate = new AppAction(ActionKind.Activate, Screen.Party, 0);
        public static readonly AppAction Dismiss = new AppAction(ActionKind.Dismiss, Screen.Party, 0);
        public static readonly AppAction Unknown = new AppAction(ActionKind.Unknown, Screen.Party, 0);

        public static AppAction Navigate(Screen screen)
        {
            return new AppAction(ActionKind.Navigate, screen, 0);
        }

        // delta == 0 is ignored by the reducer; any other sign is normalised to +1/-1.
        public static AppAction CycleScreen(int delta)
        {
            return new AppAction(ActionKind.CycleScreen, Screen.Party, Sign(delta));
        }

        public static AppAction MoveFocus(int delta)
        {
            return new AppAction(ActionKind.MoveFocus, Screen.Party, Sign(delta));
        }

        // Builds an action from the wire form used by xbox/core/vectors.json.
        // Unknown types or unknown screen names become AppAction.Unknown (ignored).
        public static AppAction FromWire(string type, string screen, int delta)
        {
            switch (type)
            {
                case "navigate":
                    Screen parsed;
                    return Wire.TryParseScreen(screen, out parsed) ? Navigate(parsed) : Unknown;
                case "cycleScreen":
                    return CycleScreen(delta);
                case "moveFocus":
                    return MoveFocus(delta);
                case "activate":
                    return Activate;
                case "dismiss":
                    return Dismiss;
                default:
                    return Unknown;
            }
        }

        private static int Sign(int delta)
        {
            return delta > 0 ? 1 : (delta < 0 ? -1 : 0);
        }
    }

    public static class Wire
    {
        public static string ToWire(Screen screen)
        {
            switch (screen)
            {
                case Screen.Party: return "party";
                case Screen.Friends: return "friends";
                case Screen.Voice: return "voice";
                default: return "settings";
            }
        }

        public static bool TryParseScreen(string text, out Screen screen)
        {
            switch (text)
            {
                case "party": screen = Screen.Party; return true;
                case "friends": screen = Screen.Friends; return true;
                case "voice": screen = Screen.Voice; return true;
                case "settings": screen = Screen.Settings; return true;
                default: screen = Screen.Party; return false;
            }
        }

        // Returns null for NoticeCode.None, matching JSON null in the vectors.
        public static string ToWire(NoticeCode notice)
        {
            switch (notice)
            {
                case NoticeCode.LivePartyUnavailable: return "LIVE_PARTY_UNAVAILABLE";
                case NoticeCode.LiveFriendsUnavailable: return "LIVE_FRIENDS_UNAVAILABLE";
                case NoticeCode.VoiceCaptureNotImplemented: return "VOICE_CAPTURE_NOT_IMPLEMENTED";
                default: return null;
            }
        }
    }

    public sealed class AppState
    {
        public const int VoiceItemCount = 2;
        public const int SettingsItemCount = 3;
        public const int SettingTextScale = 0;
        public const int SettingHighContrast = 1;
        public const int SettingReduceMotion = 2;

        private int[] _focus;
        private int[] _counts;

        public Screen Screen { get; internal set; }
        public NoticeCode Notice { get; internal set; }
        public int TextScale { get; internal set; }
        public bool HighContrast { get; internal set; }
        public bool ReduceMotion { get; internal set; }

        private AppState()
        {
        }

        public static AppState Initial(int partyCount, int friendCount)
        {
            AppState state = new AppState();
            state.Screen = Screen.Party;
            state.Notice = NoticeCode.None;
            state.TextScale = 100;
            state.HighContrast = false;
            state.ReduceMotion = false;
            state._focus = new int[4];
            state._counts = new int[]
            {
                partyCount < 0 ? 0 : partyCount,
                friendCount < 0 ? 0 : friendCount,
                VoiceItemCount,
                SettingsItemCount
            };
            return state;
        }

        public int ItemCount(Screen screen)
        {
            return _counts[(int)screen];
        }

        public int ItemCount()
        {
            return ItemCount(Screen);
        }

        public int FocusFor(Screen screen)
        {
            return _focus[(int)screen];
        }

        public int FocusIndex
        {
            get { return FocusFor(Screen); }
        }

        internal void SetFocus(Screen screen, int index)
        {
            _focus[(int)screen] = index;
        }

        internal AppState Clone()
        {
            AppState copy = (AppState)MemberwiseClone();
            copy._focus = (int[])_focus.Clone();
            copy._counts = (int[])_counts.Clone();
            return copy;
        }
    }
}
