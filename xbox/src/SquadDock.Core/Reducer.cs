// Pure reducer. Must stay behaviourally identical to xbox/core/squaddock_state.py.
// It never starts, requests or simulates a live action: activating party, friends or
// voice items only records an "unavailable" notice.

namespace SquadDock.Core
{
    public static class Reducer
    {
        private static readonly int[] TextScales = { 100, 125, 150 };

        public static AppState Reduce(AppState state, AppAction action)
        {
            if (state == null || action == null)
            {
                return state;
            }

            AppState next;
            switch (action.Kind)
            {
                case ActionKind.Navigate:
                    next = state.Clone();
                    next.Screen = action.Screen;
                    next.Notice = NoticeCode.None;
                    return next;

                case ActionKind.CycleScreen:
                    if (action.Step == 0)
                    {
                        return state;
                    }
                    next = state.Clone();
                    next.Screen = (Screen)((((int)state.Screen + action.Step) % 4 + 4) % 4);
                    next.Notice = NoticeCode.None;
                    return next;

                case ActionKind.MoveFocus:
                    if (action.Step == 0)
                    {
                        return state;
                    }
                    next = state.Clone();
                    int count = state.ItemCount();
                    int moved = state.FocusIndex + action.Step;
                    if (count == 0)
                    {
                        moved = 0;
                    }
                    else if (moved < 0)
                    {
                        moved = 0;
                    }
                    else if (moved > count - 1)
                    {
                        moved = count - 1;
                    }
                    next.SetFocus(state.Screen, moved);
                    next.Notice = NoticeCode.None;
                    return next;

                case ActionKind.Activate:
                    if (state.ItemCount() == 0)
                    {
                        return state;
                    }
                    next = state.Clone();
                    switch (state.Screen)
                    {
                        case Screen.Party:
                            next.Notice = NoticeCode.LivePartyUnavailable;
                            break;
                        case Screen.Friends:
                            next.Notice = NoticeCode.LiveFriendsUnavailable;
                            break;
                        case Screen.Voice:
                            next.Notice = NoticeCode.VoiceCaptureNotImplemented;
                            break;
                        default:
                            next.Notice = NoticeCode.None;
                            ApplySetting(state, next);
                            break;
                    }
                    return next;

                case ActionKind.Dismiss:
                    if (state.Notice == NoticeCode.None)
                    {
                        return state;
                    }
                    next = state.Clone();
                    next.Notice = NoticeCode.None;
                    return next;

                default:
                    return state;
            }
        }

        private static void ApplySetting(AppState from, AppState next)
        {
            switch (from.FocusFor(Screen.Settings))
            {
                case AppState.SettingTextScale:
                    int at = System.Array.IndexOf(TextScales, from.TextScale);
                    next.TextScale = TextScales[(at + 1) % TextScales.Length];
                    break;
                case AppState.SettingHighContrast:
                    next.HighContrast = !from.HighContrast;
                    break;
                case AppState.SettingReduceMotion:
                    next.ReduceMotion = !from.ReduceMotion;
                    break;
            }
        }
    }
}
