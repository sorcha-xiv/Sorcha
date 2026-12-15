namespace Sorcha;

// The studio's spacing scale, in unscaled pixels (multiply by the UI scale). Every padding, inset and gap the studio sets
// by hand is one of these steps, so panels, rows and cards line up the same way everywhere:
// - Hairline: only keeps two edges apart (a popup under its row, a card's title row under its picture).
// - Tight: inside one row or card (a mark's inset from its frame, a hovered icon's backing), the gap between stacked
//   list rows (StudioTheme.RowGap), the extra padding of an Action button, and a menu's inset around its items'
//   highlights and gap around a separator (StudioTheme.Menus.cs).
// - Inset: the theme's ItemSpacing (also the gap between cards), and an edge inset: a row's icon column from its edge
//   (StudioTheme.IconColumns), controls drawn over a picture.
// - Gap: between panels (StudioLayout), the padding of a floating preview, and the space around the inspector's dividers
//   (SorchaWindow.Panels.cs), which leave its list more height.
// - Panel: every studio panel's padding (StudioTheme.BeginPanel), and the space above and below a divider between its
//   bands (StudioTheme.PanelDivider); a scroll area's scrollbar sits in its right side (StableScroll).
// Text inside a framed control keeps the theme's FramePadding (the button standard, StudioTheme.Buttons.cs). Strokes and
// corner rounding are not spacing and keep their own values.
internal static class StudioSpacing
{
    public const float Hairline = 2f;
    public const float Tight = 4f;
    public const float Inset = 8f;
    public const float Gap = 12f;
    public const float Panel = 20f;
}
