using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Sorcha;

// Hide panels, for screenshots and videos: the studio draws only its stage, so the mouse still orbits the camera, turns
// the actor and zooms, and Chat 2 is hidden with its own command and shown again with the panels (ChatTwoBridge). The
// game's HUD is already hidden in the studio. Ctrl+H hides and shows the panels, and Escape shows them too
// (DrawFrame); a hint says so for its first seconds and fades out, so a capture taken after it shows the scene alone.
internal sealed partial class SorchaWindow
{
    private static readonly TimeSpan HiddenPanelsHintFade = TimeSpan.FromSeconds(0.2);
    private static readonly TimeSpan HiddenPanelsHint = TimeSpan.FromSeconds(2) + HiddenPanelsHintFade;
    private const string HiddenPanelsHintText = "Press Ctrl+H or Escape to show the panels.";

    private bool panelsHidden;
    private DateTime panelsHiddenAt;

    // Only over the drawn studio, like the camera icon: the loading and Chat 2 cards have no panels to hide.
    private void HandleHidePanelsShortcut()
    {
        if (!ShortcutPressed(ImGuiKey.H, keys.HidePanelsPressed) || drawnView != StudioView.Studio || closeRequested)
            return;
        if (panelsHidden)
            ShowPanels();
        else
            HidePanels();
    }

    private void HidePanels()
    {
        panelsHidden = true;
        panelsHiddenAt = DateTime.UtcNow;
        if (UsesChatTwo)
            chatTwo.SetShownForCaptures(false);
    }

    private void ShowPanels()
    {
        panelsHidden = false;
        if (UsesChatTwo)
            chatTwo.SetShownForCaptures(true);
    }

    private void DrawHiddenPanelsHint(ImGuiViewportPtr viewport, float scale)
    {
        var left = HiddenPanelsHint - (DateTime.UtcNow - panelsHiddenAt);
        if (left <= TimeSpan.Zero)
            return;
        var alpha = (float)Math.Min(1.0, left / HiddenPanelsHintFade);
        var size = ImGui.CalcTextSize(HiddenPanelsHintText);
        var padding = new Vector2(StudioSpacing.Gap, StudioSpacing.Inset) * scale;
        var position = viewport.WorkPos + new Vector2((viewport.WorkSize.X - size.X) / 2f, StudioSpacing.Panel * scale + padding.Y);
        var drawList = ImGui.GetForegroundDrawList(viewport);
        drawList.AddRectFilled(position - padding, position + size + padding, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.7f * alpha)), ImGui.GetStyle().FrameRounding);
        drawList.AddText(position, ImGui.GetColorU32(new Vector4(0.91f, 0.90f, 0.88f, alpha)), HiddenPanelsHintText);
    }
}
