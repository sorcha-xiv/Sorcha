using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The camera bar at the bottom of the stage's free room, on every page: what to frame, handles to drag for the stage's
// mouse gestures (SorchaWindow.Stage.cs), whose tooltips name the gesture, then reset view and hide panels. The handles
// also serve a mouse without a middle button. It hides with the panels.
internal sealed partial class SorchaWindow
{
    private const string CameraBarWindowName = "Sorcha Camera##Sorcha";
    private const float CameraBarPadding = StudioSpacing.Inset;
    private const int CameraToolIcons = 5;

    // The bar's height when last drawn, 0 without one; the character stands in the room above it (stageRoom).
    private float cameraBarHeight;
    // Where the move and zoom handles' middles were last drawn; /sorcha test stage drags them.
    private Vector2 moveHandleMiddle;
    private Vector2 zoomHandleMiddle;

    // One row, or the framings over the icons where the room between the panels is narrow. A room too narrow for the
    // framings keeps the icons, and one a card's details panel fills has no bar until the panel closes.
    private void DrawCameraBar(StudioPanel room, Vector2 viewportSize, float scale)
    {
        var spacing = ImGui.GetStyle().ItemSpacing;
        var row = HeightOf(ButtonHeight.Row);
        var padding = CameraBarPadding * scale;
        var framings = FitWidth("Face", "Faces") + FitWidth("Upper body") + FitWidth("Full body") + 2f * spacing.X;
        // The icons' one divider stands in place of a gap.
        var tools = CameraToolIcons * row + (CameraToolIcons - 2) * spacing.X + RowDividerWidth;
        var widest = room.Size.X - 2f * (StudioLayout.Gap * scale + padding);
        cameraBarHeight = 0f;
        if (tools > widest)
            return;
        var oneRow = framings + RowDividerWidth + tools <= widest;
        var showFramings = framings <= widest;
        var content = oneRow ? new Vector2(framings + RowDividerWidth + tools, row)
            : showFramings ? new Vector2(MathF.Max(framings, tools), 2f * row + spacing.Y)
            : new Vector2(tools, row);
        var size = content + new Vector2(2f * padding);
        cameraBarHeight = size.Y;
        if (BeginPanel(CameraBarWindowName, new Vector2(room.Middle.X - size.X / 2f, room.End.Y - size.Y), size, CameraBarPadding))
        {
            ImGui.BeginDisabled(!brio.IsActive || closeRequested);
            if (showFramings)
            {
                if (!oneRow)
                    ImGui.SetCursorPosX(padding + (content.X - framings) / 2f);
                DrawFramings();
                if (oneRow)
                    RowDivider();
                else
                    ImGui.SetCursorPosX(padding + (content.X - tools) / 2f);
            }
            DrawCameraHandles(viewportSize);
            RowDivider();
            if (IconButton(FontAwesomeIcon.Undo, "Reset the view"))
                ResetView();
            ImGui.SameLine();
            if (IconButton(FontAwesomeIcon.Camera, "Hide panels for screenshots (Ctrl+H)"))
                HidePanels();
            ImGui.EndDisabled();
        }
        EndPanel();
    }

    // The camera's current framing is highlighted; a click on it frames again, after a zoom or a move. With partners on
    // the stage the first one frames every face.
    private void DrawFramings()
    {
        DrawFraming(brio.PartnerCount > 0 ? "Faces" : "Face", FitWidth("Face", "Faces"), CameraFrame.Face);
        ImGui.SameLine();
        DrawFraming("Upper body", FitWidth("Upper body"), CameraFrame.UpperBody);
        ImGui.SameLine();
        DrawFraming("Full body", FitWidth("Full body"), CameraFrame.FullBody);
    }

    private void DrawFraming(string label, float width, CameraFrame frame)
    {
        if (NavigationButton(label, width, ButtonHeight.Row, brio.Framing == frame, new Vector2(0.5f)) && !brio.Frame(frame, refit: true))
            SetAction(brio.Status, false);
    }

    private void DrawCameraHandles(Vector2 viewportSize)
    {
        var drag = ImGui.GetIO().MouseDelta;
        var moved = drag != Vector2.Zero;
        if (IconHandle(FontAwesomeIcon.Globe, "Drag to orbit, or left-drag the scene") && moved)
            brio.OrbitCamera(drag, viewportSize.X);
        ImGui.SameLine();
        if (IconHandle(FontAwesomeIcon.ArrowsAlt, "Drag to move the view, or middle-drag the scene") && moved)
            brio.MoveAim(drag, viewportSize);
        moveHandleMiddle = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2f;
        ImGui.SameLine();
        if (IconHandle(FontAwesomeIcon.SearchPlus, "Drag up or down to zoom, or use the wheel") && drag.Y != 0f)
            brio.ZoomCamera(StageInput.ZoomNotches(drag.Y, viewportSize.Y), dragged: true);
        zoomHandleMiddle = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2f;
    }

    // The part's own framing and camera height (full body on the pages without parts), with the character turned to face
    // the camera again.
    private void ResetView()
    {
        if (!brio.FaceCamera())
        {
            SetAction(brio.Status, false);
            return;
        }
        brio.Frame(OnPart ? CurrentCategory.CameraFrame : CameraFrame.FullBody, level: true);
    }
}
