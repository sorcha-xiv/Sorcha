using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace Sorcha;

// The studio's palette, ImGui style stack, panel placement and the grid its icon rows share; its buttons are in
// StudioTheme.Buttons.cs, its menus in StudioTheme.Menus.cs and its spacing scale in StudioSpacing.cs.
internal static partial class StudioTheme
{
    internal const int ThemeColorCount = 20;
    internal const int ThemeStyleCount = 11;
    internal const float ThemeRounding = 8f;
    // Unscaled. A scroll area's scrollbar sits in the panel's padding (StableScroll), so it is narrower than
    // StudioSpacing.Panel. ImGui insets the grab by up to 3 px on each side: at 8 px the grab was a 2 px line.
    internal const float ScrollbarWidth = 12f;

    internal static readonly Vector4 AccentGold = new(0.80f, 0.69f, 0.46f, 1f);
    internal static readonly Vector4 AccentGoldBright = new(0.94f, 0.83f, 0.60f, 1f);
    internal static readonly Vector4 Success = new(0.48f, 0.82f, 0.69f, 1f);
    internal static readonly Vector4 SelectionBackground = new(0.23f, 0.22f, 0.18f, 1f);
    internal static readonly Vector4 SelectionHovered = new(0.29f, 0.27f, 0.21f, 1f);
    internal static readonly Vector4 SelectionActive = new(0.36f, 0.32f, 0.23f, 1f);
    internal static readonly Vector4 PanelBackground = new(0.037f, 0.051f, 0.072f, 0.97f);
    // Popups (a picker row's popup, the dye grid) open over a panel's list, so they are opaque: Dalamud's default
    // popup background lets the cards and filters behind show through.
    internal static readonly Vector4 PopupBackground = PanelBackground with { W = 1f };
    internal static readonly Vector4 Surface = new(0.075f, 0.094f, 0.12f, 1f);
    internal static readonly Vector4 Border = new(0.26f, 0.30f, 0.35f, 0.85f);
    internal static readonly Vector4 Muted = new(0.62f, 0.68f, 0.74f, 1f);
    internal static readonly Vector4 Warning = new(0.95f, 0.72f, 0.32f, 1f);
    // A clickable address in a site's text (SiteText).
    internal static readonly Vector4 Link = new(0.55f, 0.76f, 0.96f, 1f);
    // The dark band inside a chosen grid cell's ring (DrawChosenOutline).
    internal static readonly Vector4 ChosenHalo = new(0.04f, 0.04f, 0.05f, 0.9f);

    internal const ImGuiWindowFlags PanelFlags =
        ImGuiWindowFlags.NoDecoration |
        ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoResize |
        ImGuiWindowFlags.NoSavedSettings |
        ImGuiWindowFlags.NoFocusOnAppearing;

    internal static void PushTheme(float scale)
    {
        var rounding = ThemeRounding * scale;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, rounding);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, rounding);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, rounding);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, rounding);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, rounding);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, rounding);
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, rounding);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(StudioSpacing.Inset) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10f, 7f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, ScrollbarWidth * scale);

        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.91f, 0.90f, 0.88f, 1f));
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, Muted);
        ImGui.PushStyleColor(ImGuiCol.Border, Border);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, PopupBackground);
        ImGui.PushStyleColor(ImGuiCol.Separator, Border);
        ImGui.PushStyleColor(ImGuiCol.SeparatorHovered, AccentGold);
        ImGui.PushStyleColor(ImGuiCol.SeparatorActive, AccentGoldBright);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Surface);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(0.12f, 0.15f, 0.19f, 1f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, new Vector4(0.17f, 0.20f, 0.25f, 1f));
        ImGui.PushStyleColor(ImGuiCol.Button, Surface);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.15f, 0.18f, 0.22f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.21f, 0.25f, 0.30f, 1f));
        ImGui.PushStyleColor(ImGuiCol.Header, SelectionBackground);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, SelectionHovered);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, SelectionActive);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, AccentGoldBright);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(0.27f, 0.32f, 0.38f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, AccentGold);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, AccentGold);
    }

    internal static void PopTheme()
    {
        ImGui.PopStyleColor(ThemeColorCount);
        ImGui.PopStyleVar(ThemeStyleCount);
    }

    internal static void PreparePanel(Vector2 position, Vector2 size)
    {
        ImGui.SetNextWindowPos(position, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
    }

    // Every studio panel's padding, the same on all sides.
    internal static Vector2 PanelPadding => new(StudioSpacing.Panel * ImGuiHelpers.GlobalScale);

    // One studio panel (name ends in "##Sorcha"): placed and sized every frame, with PanelPadding and the panel
    // background. Draw its content only when this returns true, and call EndPanel either way. padding: a smaller step for
    // a bar of controls (SorchaWindow.CameraBar.cs).
    internal static bool BeginPanel(string name, Vector2 position, Vector2 size, float padding = StudioSpacing.Panel)
    {
        PreparePanel(position, size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padding * ImGuiHelpers.GlobalScale));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, PanelBackground);
        return ImGui.Begin(name, PanelFlags);
    }

    internal static void EndPanel()
    {
        ImGui.End();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar();
    }

    // One pixel at every scale, like ImGui's own separators.
    private const float DividerLine = 1f;

    // The divider's height, from the bottom of the item above to the top of the item below, for PanelDivider's space.
    internal static float PanelDividerHeight(float space = StudioSpacing.Panel) => 2f * space * ImGuiHelpers.GlobalScale + DividerLine;

    // The line between a panel's bands (header, list, footer, the navigation's groups): exactly as wide as the content,
    // with the panel's padding above and below it, so every band keeps the same space on all four sides. ImGui's
    // Separator would reach half the padding past the content and keep only ItemSpacing around it. Called on a new line,
    // which ImGui starts ItemSpacing below the item above. space: the room above and below the line, a smaller step where
    // a band needs the height (the inspector's list).
    internal static void PanelDivider(float space = StudioSpacing.Panel)
    {
        var gap = space * ImGuiHelpers.GlobalScale;
        var spacing = ImGui.GetStyle().ItemSpacing;
        var cursor = ImGui.GetCursorScreenPos();
        var top = MathF.Floor(cursor.Y - spacing.Y + gap);
        ImGui.GetWindowDrawList().AddRectFilled(new Vector2(cursor.X, top),
            new Vector2(cursor.X + ImGui.GetContentRegionAvail().X, top + DividerLine), ImGui.GetColorU32(ImGuiCol.Separator));
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() - spacing.Y);
        // No ItemSpacing after the space, so the next item starts one padding below the line.
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, spacing with { Y = 0f });
        ImGui.Dummy(new Vector2(1f, PanelDividerHeight(space)));
        ImGui.PopStyleVar();
    }

    // The room RowDivider takes between two items of a row.
    internal static float RowDividerWidth => 2f * ImGui.GetStyle().ItemSpacing.X + DividerLine;

    // The upright line between two groups of controls in one row; the next item continues the row after it.
    internal static void RowDivider()
    {
        var top = ImGui.GetItemRectMin().Y;
        var end = ImGui.GetItemRectMax();
        var inset = StudioSpacing.Tight * ImGuiHelpers.GlobalScale;
        var x = MathF.Floor(end.X + ImGui.GetStyle().ItemSpacing.X);
        ImGui.GetWindowDrawList().AddRectFilled(new Vector2(x, top + inset), new Vector2(x + DividerLine, end.Y - inset), ImGui.GetColorU32(ImGuiCol.Separator));
        ImGui.SameLine(0f, RowDividerWidth);
    }

    // The grid of a row that starts with an icon (the navigation's sections, Current look's part labels), from
    // the row's left edge: an inset, a column for the icon, another inset, then the name. Every such row uses it, so
    // icons and names line up from one panel row to the next.
    internal readonly record struct IconColumns(float Inset, float Icon, float Name)
    {
        public static IconColumns Current()
        {
            var inset = StudioSpacing.Inset * ImGuiHelpers.GlobalScale;
            var icon = ImGui.GetFontSize() * 1.4f;
            return new IconColumns(inset, icon, inset + icon + inset);
        }

        // The middle of the icon column, where DrawIconCentered puts the icon's shape.
        public float IconCenter => Inset + Icon / 2f;
    }

    // The outline of the chosen cell in a grid of swatches or icons (dyes, items, glasses, a picker's choices). A bright
    // ring on the cell's edge with a dark band inside it: the ring then always has dark on both sides (the panel outside,
    // the band inside), so it reads on any swatch or icon, light ones included.
    internal static void DrawChosenOutline(Vector2 start, Vector2 size)
    {
        var draw = ImGui.GetWindowDrawList();
        var line = 2f * ImGuiHelpers.GlobalScale;
        var rounding = ImGui.GetStyle().FrameRounding;
        var ring = new Vector2(line / 2f);
        var band = new Vector2(line * 1.5f);
        draw.AddRect(start + band, start + size - band, ImGui.GetColorU32(ChosenHalo), Math.Max(rounding - line, 0f), ImDrawFlags.None, line);
        draw.AddRect(start + ring, start + size - ring, ImGui.GetColorU32(AccentGoldBright), rounding, ImDrawFlags.None, line);
    }

    // The diagonal that marks a square cell as "none" (no dye, no glasses, Nothing), so it does not read as a dark color.
    internal static void DrawNoneMark(Vector2 start, float size)
    {
        var inset = size * 0.3f;
        ImGui.GetWindowDrawList().AddLine(start + new Vector2(size - inset, inset), start + new Vector2(inset, size - inset),
            ImGui.GetColorU32(Muted), 1.5f * ImGuiHelpers.GlobalScale);
    }

    // Wrapped text in one color: a warning, a muted note, a heading.
    internal static void WrappedText(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    // Whether Escape was pressed for the frame being drawn. Dalamud hands ImGui ordinary keys only while a text field
    // has the keyboard, so ImGui.IsKeyPressed never sees Escape anywhere else: StudioKeys reads it from the game's key
    // buffer and DrawFrame sets this for one frame.
    internal static bool EscapePressed { get; set; }

    // Inside an open combo or popup: Escape closes it. ImGui only does that itself with keyboard navigation on, which
    // Dalamud leaves off by default; the studio's own Escape stays out while a popup is open (SorchaWindow.DrawFrame).
    internal static void CloseOnEscape()
    {
        if (EscapePressed && !ImGui.GetIO().WantTextInput)
            ImGui.CloseCurrentPopup();
    }
}
