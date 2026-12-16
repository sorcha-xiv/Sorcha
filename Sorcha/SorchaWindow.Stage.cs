using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The stage is the game view behind the panels. FFXIV's own GPose camera orbits on either mouse button, so an
// invisible window covering the viewport sits behind every panel and takes the mouse there instead: Dalamud keeps
// input from the game while ImGui has the mouse, and Sorcha turns it into a camera orbit (left drag), an actor
// turn (right drag), a move of the character on screen (middle drag) or a zoom (wheel). StageInput holds the
// mapping; BrioPreview applies it.
internal sealed partial class SorchaWindow
{
    // NoBringToFrontOnFocus keeps a click on the stage from raising it. It does not keep the stage at the back: ImGui
    // (1.88 in Dalamud) puts such a window at the back only when it is created, and its window order outlives plugin
    // reloads, so a stage first created above the panels kept every click on them. DrawStage therefore moves it
    // behind the panels, Chat 2 and every other plugin window each frame.
    private const ImGuiWindowFlags StageFlags =
        PanelFlags |
        ImGuiWindowFlags.NoBackground |
        ImGuiWindowFlags.NoBringToFrontOnFocus |
        ImGuiWindowFlags.NoScrollWithMouse |
        ImGuiWindowFlags.NoNav;

    private const string StageWindowName = "Sorcha Stage##Sorcha";

    // Where the framed character should stand on screen, from the studio's last drawn frame; null while it is not drawn.
    private Vector2? stageCenter;

    // Across, the middle of the stage's free space: between the left column (navigation over Chat 2) and the panels on
    // the right, which include a card's details panel while it shows, or the middle of the screen while the panels are
    // hidden. A hover preview takes the same column only briefly, so it does not move the character. Down, the middle
    // of the screen, since the panels run its full height.
    private Vector2 StageCenter(StudioLayout layout, ImGuiViewportPtr viewport)
        => new(panelsHidden ? viewport.WorkPos.X + viewport.WorkSize.X / 2f
                : (layout.Navigation.End.X + (ShownDetails() is not null ? layout.Details.Position.X : layout.Inspector.Position.X)) / 2f,
            viewport.WorkPos.Y + viewport.WorkSize.Y / 2f);

    // Called from Update: the camera's pan aims at the stage's middle (BrioPreview.FollowStage). Closing leaves the pan
    // where it is, since RestoreCamera gives the player's own back.
    private void FollowStageCenter()
    {
        if (stageCenter is { } wanted && !closeRequested)
            brio.FollowStage(wanted);
    }

    private void DrawStage(ImGuiViewportPtr viewport)
    {
        PreparePanel(viewport.WorkPos, viewport.WorkSize);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        if (ImGui.Begin(StageWindowName, StageFlags))
        {
            ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
            ImGui.InvisibleButton("##Stage", viewport.WorkSize,
                ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
            var io = ImGui.GetIO();
            if (!brio.IsActive || closeRequested)
            {
                // The stage still takes the mouse, so the game's camera stays put while the studio closes.
            }
            else if (ImGui.IsItemActive())
            {
                if (io.MouseDelta != Vector2.Zero)
                    ApplyStageDrag(io.MouseDelta, viewport.WorkSize);
            }
            else if (ImGui.IsItemHovered() && io.MouseWheel != 0f)
            {
                brio.ZoomCamera(io.MouseWheel);
            }
        }
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    private void ApplyStageDrag(Vector2 pixels, Vector2 viewportSize)
    {
        if (ImGui.IsMouseDown(ImGuiMouseButton.Middle))
            brio.MoveAim(pixels, viewportSize);
        else if (!ImGui.IsMouseDown(ImGuiMouseButton.Right))
            brio.OrbitCamera(pixels, viewportSize.X);
        else if (!brio.Rotate(StageInput.ActorTurn(pixels.X, viewportSize.X)))
            SetAction(brio.Status, false);
    }
}
