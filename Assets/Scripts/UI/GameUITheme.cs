using UnityEngine;

namespace Platformer.UI
{
    /// <summary>
    /// Cohesive 3-color UI theme tokens for the 2D side-scroller:
    /// Primary (Cyan-Teal), Accent (Warm Amber), Dark Backdrop (Deep Slate).
    /// Reuse these constants across uGUI components instead of hardcoding colors.
    /// </summary>
    public static class GameUITheme
    {
        // Core 3-Color Palette
        public static readonly Color Primary = new Color(0.18f, 0.77f, 0.71f, 1f);        // #2EC4B6
        public static readonly Color Accent = new Color(1.00f, 0.62f, 0.11f, 1f);         // #FF9F1C
        public static readonly Color DarkBackdrop = new Color(0.06f, 0.09f, 0.16f, 0.86f); // #0F172A @ 86%

        // Neutral & Semantic Support
        public static readonly Color PanelSurface = new Color(0.10f, 0.14f, 0.24f, 0.92f);
        public static readonly Color TextPrimary = new Color(0.95f, 0.97f, 0.99f, 1f);
        public static readonly Color TextMuted = new Color(0.68f, 0.75f, 0.85f, 0.90f);
        public static readonly Color Success = new Color(0.22f, 0.84f, 0.48f, 1f);
        public static readonly Color Warning = new Color(1.00f, 0.76f, 0.20f, 1f);
        public static readonly Color Danger = new Color(0.95f, 0.30f, 0.35f, 1f);
        public static readonly Color HitFlash = new Color(0.95f, 0.22f, 0.26f, 0.38f);

        // Motion & Layout Constants
        public const float PanelFadeDuration = 0.20f;
        public const float ButtonHoverScale = 1.05f;
        public const float ButtonPressScale = 0.94f;
        public const float ButtonTweenDuration = 0.10f;
        public const float OnboardingFadeDuration = 0.45f;
        public const float PopupDuration = 0.85f;
        public const float PopupRiseDistance = 48f;
    }
}
