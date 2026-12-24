using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;

namespace Sorcha;

// How tall a button is; nothing else sets a button's height. Row is one frame (the font plus the theme's FramePadding
// above and below), the height of the combos, sliders, text fields and row icons a button sits beside. Action adds
// ActionPadding above and below, for a panel's main decision (the footer's Keep this look and Exit, an onboarding
// step's action) and the navigation sections.
internal enum ButtonHeight
{
    Row,
    Action,
}

// Sorcha's button standard. Every button in the studio is drawn here; BannedSymbols.txt makes ImGui.Button,
// SmallButton and ArrowButton a build error anywhere else, so these rules cannot be bypassed:
// - Text keeps the theme's FramePadding on every side. SmallButton drops the vertical padding, which cramps its label,
//   and no button takes a height of its own: ButtonHeight only.
// - A width is FillWidth (the rest of the row), ShareWidth (a fraction of a row of buttons; its last button fills the
//   rest), or FitWidth (the widest of the labels it can show plus the padding, so a changing label does not jump).
// - Buttons in a row or a stack are separated by the theme's ItemSpacing; stacked rows in a list use RowGap. A list's
//   clickable headers are rows too: one Row high, with the same full-height highlight as the rows under them.
// - PrimaryButton (gold) is the one main action of its panel or notice; every other text button is SecondaryButton.
// - A row's own actions (move, close, delete, back to defaults) are IconButtons in a column at the row's right: square,
//   one row high, frameless, with a tooltip naming the action. Prefer that to a text button under the row.
// - NavigationButton is for the sections and part tabs; SurfaceButton is a label-less frame whose content the caller
//   draws inside FramePadding (cards, picker rows).
// - A text button busy with its action stays, same label, size and id, disabled, and passes a Working: after the
//   working delay its label fades out as the working mark fades in, alone for an empty working text, else before that
//   text, and its tooltip names the wait (the working standard, StudioTheme.Working.cs). The caller's own tooltip stays
//   off meanwhile.
// - IconHandle is an icon the player holds and drags (the camera bar's); it looks like an IconButton and is gold while held.
// - PictureIconButton is an IconButton over a picture (the details panel's arrows): round, on a dark backing, so it
//   reads on any picture.
internal static partial class StudioTheme
{
    // ImGui's convention: a negative width fills the rest of the row.
    internal const float FillWidth = -1f;
    // Unscaled. The extra padding above and below an Action button's text, over a Row button's.
    private const float ActionPadding = StudioSpacing.Tight;
    // Unscaled. The vertical gap between stacked rows of a list (layers, saved looks, game controls).
    private const float RowGapSize = StudioSpacing.Tight;

    private static readonly Vector4 PrimaryText = new(0.08f, 0.09f, 0.10f, 1f);
    private static readonly Vector4 PrimaryPressed = new(0.69f, 0.57f, 0.35f, 1f);
    // Behind controls and marks drawn over a picture.
    internal static readonly Vector4 PictureBacking = new(0f, 0f, 0f, 0.55f);

    internal static float RowGap => RowGapSize * ImGuiHelpers.GlobalScale;

    internal static float HeightOf(ButtonHeight height)
        => ImGui.GetFrameHeight() + (height == ButtonHeight.Action ? 2f * ActionPadding * ImGuiHelpers.GlobalScale : 0f);

    // The width that fits the widest label with the frame padding on both sides.
    internal static float FitWidth(params string[] labels)
        => labels.Max(label => ImGui.CalcTextSize(VisibleLabel(label)).X) + 2f * ImGui.GetStyle().FramePadding.X;

    // A fraction of the row's room after one ItemSpacing gap, for the first button of a row of two.
    internal static float ShareWidth(float fraction)
        => (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) * fraction;

    // working: null while idle.
    internal static bool PrimaryButton(string label, ButtonHeight height, float width = FillWidth, Working? working = null)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, PrimaryText);
        ImGui.PushStyleColor(ImGuiCol.Button, AccentGold);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AccentGoldBright);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, PrimaryPressed);
        var pressed = DrawTextButton(label, new Vector2(width, HeightOf(height)), working);
        ImGui.PopStyleColor(4);
        return pressed;
    }

    internal static bool SecondaryButton(string label, ButtonHeight height, float width = FillWidth, Working? working = null)
        => DrawTextButton(label, new Vector2(width, HeightOf(height)), working);

    // Its background shows only on hover. The tooltip is part of the id, so two icons of one kind in a row stay apart.
    // The square is one text row high (measured before the icon font, which may differ in size), and the glyph is drawn
    // over it centered on its own shape (DrawIconCentered), which an ImGui label is not.
    internal static bool IconButton(FontAwesomeIcon icon, string tooltip, Vector4? color = null)
    {
        var clicked = DrawIconSquare(icon, tooltip);
        DrawIconInItem(icon, color ?? Muted);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(tooltip);
        return clicked;
    }

    // True while the player holds it, wherever the drag has taken the cursor; the caller applies the mouse's movement.
    internal static bool IconHandle(FontAwesomeIcon icon, string tooltip)
    {
        DrawIconSquare(icon, tooltip);
        var held = ImGui.IsItemActive();
        DrawIconInItem(icon, held ? AccentGoldBright : Muted);
        if (held || ImGui.IsItemHovered())
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        if (!held && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(tooltip);
        return held;
    }

    private static bool DrawIconSquare(FontAwesomeIcon icon, string tooltip)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        var clicked = DrawButton(IconId(icon, tooltip), new Vector2(HeightOf(ButtonHeight.Row)));
        ImGui.PopStyleColor();
        ImGui.PopStyleVar();
        return clicked;
    }

    // GetColorU32 applies the style's alpha, so a disabled icon dims like a disabled button.
    private static void DrawIconInItem(FontAwesomeIcon icon, Vector4 color)
        => DrawIconCentered(ImGui.GetWindowDrawList(), icon, (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2f, ImGui.GetColorU32(color));

    internal static bool PictureIconButton(FontAwesomeIcon icon, string tooltip)
    {
        var size = HeightOf(ButtonHeight.Row);
        ImGui.GetWindowDrawList().AddCircleFilled(ImGui.GetCursorScreenPos() + new Vector2(size / 2f), size / 2f, ImGui.GetColorU32(PictureBacking));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, size / 2f);
        var clicked = IconButton(icon, tooltip, Vector4.One);
        ImGui.PopStyleVar();
        return clicked;
    }

    // Frameless; the selected one keeps the selection background.
    internal static bool NavigationButton(string label, float width, ButtonHeight height, bool selected, Vector2 alignment)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.ButtonTextAlign, alignment);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.Button, selected ? SelectionBackground : Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, SelectionHovered);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, SelectionActive);
        var pressed = DrawButton(label, new Vector2(width, HeightOf(height)));
        ImGui.PopStyleColor(3);
        ImGui.PopStyleVar(2);
        return pressed;
    }

    // A frame with no text of its own (the id starts with "##"); the caller draws its content over it.
    internal static bool SurfaceButton(string id, Vector2 size)
    {
        if (!id.StartsWith("##", StringComparison.Ordinal))
            throw new ArgumentException("A surface button has no label; its id must start with ##.", nameof(id));
        return DrawButton(id, size);
    }

    private static string VisibleLabel(string label)
    {
        var end = label.IndexOf("##", StringComparison.Ordinal);
        return end < 0 ? label : label[..end];
    }

    // A busy text button keeps its label, fading out as the working mark fades in, so its id never changes.
    private static bool DrawTextButton(string label, Vector2 size, Working? working)
    {
        var waited = WorkingWait(label, working is not null);
        if (working is null)
            return DrawButton(label, size);
        var alpha = WorkingAlpha(waited);
        var text = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        ImGui.PushStyleColor(ImGuiCol.Text, text with { W = text.W * (1f - alpha) });
        var pressed = DrawButton(label, size);
        ImGui.PopStyleColor();
        DrawWorkingLabel(working.Text, alpha);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(working.Tooltip);
        return pressed;
    }

#pragma warning disable RS0030 // The standard's one call to ImGui.Button (BannedSymbols.txt).
    private static bool DrawButton(string label, Vector2 size) => ImGui.Button(label, size);
#pragma warning restore RS0030
}
