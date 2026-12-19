namespace MainMenuMods
{
    internal enum PanelSide { Compact, Left, Right }

    internal static class PanelLayout
    {
        public const float Width = 340f;
        public const float DockedScale = 0.75f;
        public const float Gutter = 18f;
        public const float Margin = 20f;

        // Screen units are normalized to an 800-high display. Reserve enough
        // space for the menu and both margins before opening a side panel.
        public static PanelSide Choose(float screenWidth, float leftSpace, float rightSpace)
        {
            const float minimumSideSpace = Width * DockedScale + Gutter + Margin;
            if (screenWidth < 1360f || (leftSpace < minimumSideSpace && rightSpace < minimumSideSpace))
                return PanelSide.Compact;
            return rightSpace >= minimumSideSpace ? PanelSide.Right : PanelSide.Left;
        }
    }
}
