// Colour palette as plain hex constants so contrast can be checked offline
// (xbox/core/test_guards.py computes WCAG ratios straight from these lines).
// State is never signalled by colour alone: the UI also adds text and a focus border.

namespace SquadDock.Core
{
    public static class Palette
    {
        // Standard theme
        public const string NormalBackground = "#101418";
        public const string NormalSurface = "#1C232B";
        public const string NormalText = "#F2F5F8";
        public const string NormalMutedText = "#B8C4D0";
        public const string NormalAccent = "#5CC8FF";
        public const string NormalFocus = "#FFD84D";
        public const string NormalNoticeBackground = "#3A2E00";
        public const string NormalNoticeText = "#FFE9A6";

        // High-contrast theme (selected in Settings; does not read the OS setting yet)
        public const string HighContrastBackground = "#000000";
        public const string HighContrastSurface = "#000000";
        public const string HighContrastText = "#FFFFFF";
        public const string HighContrastMutedText = "#FFFFFF";
        public const string HighContrastAccent = "#FFFFFF";
        public const string HighContrastFocus = "#FFE600";
        public const string HighContrastNoticeBackground = "#000000";
        public const string HighContrastNoticeText = "#FFE600";
    }
}
