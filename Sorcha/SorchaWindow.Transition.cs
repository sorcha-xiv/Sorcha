using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Sorcha;

// The black screen that covers opening, Keep this look and Exit, and when Exit may reveal the restored scene.
internal sealed partial class SorchaWindow
{
    // Keep this look fades the stage to black at the click: the keep shows the outfit, hides it (AdvanceKeepLook) and
    // wears the look, and each change redraws the actor. The look's picture is taken before ImGui draws, so the cover
    // never reaches it. Zero while no keep covers the stage; a keep that fails clears it.
    private ulong keepCoverFrame;
    // When the cover began to lift after a save (AdvanceKeepCover); zero while it is still coming on or holding.
    private ulong keepCoverLiftFrame;

    private float KeepCoverOpacity
    {
        get
        {
            if (keepCoverFrame == 0)
                return 0f;
            var frame = pluginInterface.UiBuilder.FrameCount;
            return keepCoverLiftFrame != 0
                ? 1f - Math.Min(1f, (frame - keepCoverLiftFrame) / (float)StudioTransitionFrames)
                : Math.Min(1f, (frame - keepCoverFrame) / (float)CloseFadeFrames);
        }
    }

    // Each studio frame: once a save is done (nothing busy) and the studio stays, the cover lifts as soon as the actor
    // has settled in the worn look, or at KeepLookLimitFrames, so the wear's redraws stay out of sight.
    private void AdvanceKeepCover()
    {
        if (keepCoverFrame == 0 || RecipeBusy || closeRequested)
            return;
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (keepCoverLiftFrame == 0)
        {
            if (ActorSettled || frame >= actorChangedFrame + KeepLookLimitFrames)
                keepCoverLiftFrame = frame;
            return;
        }
        if (frame < keepCoverLiftFrame + StudioTransitionFrames)
            return;
        keepCoverFrame = 0;
        keepCoverLiftFrame = 0;
    }

    // Cleanup redraws a previewed GPose actor: the new model stays hidden about 5 frames, then the game fades it in.
    // Revealing right away shows it as a see-through ghost over the restored scene for about a third of a second,
    // so the screen stays black until the model is shown and RedrawRevealFrames later, at most RevealWaitLimitFrames.
    // Without a redraw (no previews, or Sorcha left GPose) the reveal starts at once.
    private bool IsActorReadyForReveal()
    {
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (revealWaitStart == 0)
        {
            revealWaitStart = frame;
            revealSawRedraw = false;
            revealModelShown = 0;
        }
        var shown = brio.IsLocalActorModelShown();
        if (shown == false)
        {
            revealSawRedraw = true;
            revealModelShown = 0;
        }
        else if (revealSawRedraw && revealModelShown == 0)
        {
            revealModelShown = frame;
        }

        var ready = frame >= revealWaitStart + RevealWaitLimitFrames
            || (shown != false && (!revealSawRedraw || frame >= revealModelShown + RedrawRevealFrames));
        if (!ready)
            return false;
        if (revealSawRedraw)
            log.Information("[Redraw] Exit reveal held {Frames} frame(s) for the redrawn actor.", frame - revealWaitStart);
        revealWaitStart = 0;
        return true;
    }

    private float? ExitFadeOpacity
    {
        get
        {
            if (exitFadeEndFrame == 0)
                return null;
            var frame = pluginInterface.UiBuilder.FrameCount;
            return frame < exitFadeEndFrame ? (exitFadeEndFrame - frame) / (float)StudioTransitionFrames : 0f;
        }
    }

    private void DrawBlackTransition(ImGuiViewportPtr viewport, float opacity, bool showStatus = false)
    {
        if (opacity <= 0f)
            return;

        var drawList = ImGui.GetForegroundDrawList(viewport);
        drawList.AddRectFilled(
            viewport.WorkPos,
            viewport.WorkPos + viewport.WorkSize,
            ImGui.GetColorU32(new Vector4(0f, 0f, 0f, Math.Clamp(opacity, 0f, 1f))));

        if (!showStatus)
            return;

        // A refused GPose (crafting, a duty, a cutscene) would otherwise sit under "Preparing studio..." for good.
        var status = closeRequested ? "Restoring your session..." : gposeRefusal.Length > 0 ? gposeRefusal : "Preparing studio...";
        var hint = !closeRequested ? "Esc to exit" : brio.KeepsGpose ? "Returning to GPose" : "Leaving GPose";
        var center = viewport.WorkPos + viewport.WorkSize / 2f;
        var statusSize = ImGui.CalcTextSize(status);
        var hintSize = ImGui.CalcTextSize(hint);
        drawList.AddText(
            new Vector2(center.X - statusSize.X / 2f, center.Y - statusSize.Y),
            ImGui.GetColorU32(new Vector4(0.91f, 0.90f, 0.88f, 1f)),
            status);
        drawList.AddText(
            new Vector2(center.X - hintSize.X / 2f, center.Y + hintSize.Y),
            ImGui.GetColorU32(new Vector4(0.50f, 0.47f, 0.54f, 1f)),
            hint);
    }
}
