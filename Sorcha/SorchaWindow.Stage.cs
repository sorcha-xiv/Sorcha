using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The stage is the game view behind the panels. FFXIV's own GPose camera orbits on either mouse button, so an
// invisible window covering the viewport sits behind every panel and takes the mouse there instead: Dalamud keeps
// input from the game while ImGui has the mouse, and Sorcha turns it into a camera orbit (left drag), an actor
// turn (right drag), a move of the character on screen (middle drag) or a zoom (wheel). StageInput holds the
// mapping; BrioPreview applies it. The camera bar (SorchaWindow.CameraBar.cs) shows the camera's gestures as handles.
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

    // The stage's free room above the camera bar, from the studio's last drawn frame; null while it is not drawn.
    private StudioPanel? stageRoom;

    // Where the framed character should stand on screen.
    private Vector2? StageMiddle => stageRoom?.Middle;

    // Between the left column (navigation over Chat 2) and the panels on the right, which include a card's details panel
    // while it shows, over the panels' full height; or the whole screen while the panels are hidden. A hover preview
    // takes the details column only briefly, so it does not move the character.
    private StudioPanel StageRoom(StudioLayout layout, ImGuiViewportPtr viewport)
    {
        if (panelsHidden)
            return new StudioPanel(viewport.WorkPos, viewport.WorkSize);
        var left = layout.Navigation.End.X;
        var right = ShownDetails() is not null ? layout.Details.Position.X : layout.Inspector.Position.X;
        return new StudioPanel(new Vector2(left, layout.Inspector.Position.Y), new Vector2(right - left, layout.Inspector.Size.Y));
    }

    // A foot that points at the camera reaches below the framed soles, so the character stands above the bar. The bar hides
    // with the panels.
    private StudioPanel AboveCameraBar(StudioPanel room)
        => panelsHidden ? room : room with { Size = room.Size - new Vector2(0f, cameraBarHeight) };

    // Called from Update: the camera's pan aims at the stage's middle (BrioPreview.FollowStage). Closing leaves the pan
    // where it is, since RestoreCamera gives the player's own back.
    private void FollowStageMiddle()
    {
        if (stageRoom is { } room && !closeRequested)
            brio.FollowStage(room);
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
