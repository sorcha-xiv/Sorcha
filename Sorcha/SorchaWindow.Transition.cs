using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Sorcha;

// The black screen that covers opening and Exit, and when Exit may reveal the restored scene.
internal sealed partial class SorchaWindow
{
    // At 60 fps the scene comes into view in 200 ms and Exit covers it in 133 ms. Only the overlay
    // uses these durations. The actor, camera, redraw and HUD waits have their own deadlines.
    private const ulong RevealFrames = 12;
    private const ulong CloseFadeFrames = 8;
    private static readonly TimeSpan StartupFeedbackDelay = TimeSpan.FromSeconds(2);
    // Black frames between preparing the actor and starting the fade-in. Recordings (tools\Record-Sorcha.ps1)
    // show the reset actor blending from the reset pose into idle for about 50 frames. The hold hides the blend, and
    // BrioPreview.HurryIntoIdle runs it fast enough to finish within it.
    private const ulong ActorSettleFrames = 20;
    // Exit's black hold for an actor redrawn by cleanup (see IsActorReadyForReveal).
    private const ulong RedrawRevealFrames = 15;
    private const ulong RevealWaitLimitFrames = 60;

    // Start of the current black transition (opening or closing); its status shows only if it runs past
    // StartupFeedbackDelay.
    private DateTime transitionStartedAt;
    // The status fades in and out at the working mark's pace (StepStatusOpacity) and never shows brighter than the
    // black under it. It keeps the text it last showed while it fades out, since Exit's reveal runs after closeRequested
    // is cleared and the opening's actor hold draws no status.
    private float statusOpacity;
    private (string Status, string Hint, bool Mark) transitionStatus = (string.Empty, string.Empty, false);
    private ulong studioSettledFrame;
    // The last drawn opacity lets Exit reverse an opening fade without flashing the studio.
    private float blackOpacity;
    // Zero until the restored scene starts coming into view.
    private ulong exitFadeEndFrame;
    // Cleanup waits for this frame, when the closing fade to black is complete.
    private ulong closeFadeEndFrame;
    // Exit's reveal wait for a redrawn actor (RedrawRevealFrames): when it started, whether the model was seen
    // hidden, and when it was shown again; zero or false until known.
    private ulong revealWaitStart;
    private bool revealSawRedraw;
    private ulong revealModelShown;

    internal static float StepStatusOpacity(float opacity, bool shown, float seconds)
        => Math.Clamp(opacity + (shown ? seconds : -seconds) / StudioTheme.WorkingFadeSeconds, 0f, 1f);

    private static float FadeLeft(ulong frame, ulong end, ulong duration)
        => frame >= end ? 0f : Math.Min(1f, (end - frame) / (float)duration);

    // Round down the remaining frames so the first closing frame is at least as dark as the last opening one.
    private static ulong FramesToBlack(float opacity) => (ulong)((1f - opacity) * CloseFadeFrames);

    private float? ExitFadeOpacity => exitFadeEndFrame == 0
        ? null : FadeLeft(pluginInterface.UiBuilder.FrameCount, exitFadeEndFrame, RevealFrames);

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

    private void DrawBlackTransition(ImGuiViewportPtr viewport, float opacity, bool showStatus = false)
    {
        blackOpacity = opacity;
        statusOpacity = opacity <= 0f ? 0f : StepStatusOpacity(statusOpacity, showStatus, ImGui.GetIO().DeltaTime);
        if (opacity <= 0f)
            return;

        var drawList = ImGui.GetForegroundDrawList(viewport);
        drawList.AddRectFilled(
            viewport.WorkPos,
            viewport.WorkPos + viewport.WorkSize,
            ImGui.GetColorU32(new Vector4(0f, 0f, 0f, opacity)));

        if (showStatus)
        {
            // A refused GPose (crafting, a duty, a cutscene) would otherwise sit under "Preparing studio" for good.
            var refused = !closeRequested && gposeRefusal.Length > 0;
            transitionStatus = (
                closeRequested ? "Restoring your session" : refused ? gposeRefusal : "Preparing studio",
                !closeRequested ? "Esc to exit" : brio.KeepsGpose ? "Returning to GPose" : "Leaving GPose",
                !refused);
        }
        var alpha = Math.Min(statusOpacity, opacity);
        if (alpha <= 0f)
            return;

        var (status, hint, mark) = transitionStatus;
        var center = viewport.WorkPos + viewport.WorkSize / 2f;
        var statusSize = ImGui.CalcTextSize(status);
        var hintSize = ImGui.CalcTextSize(hint);
        if (mark)
        {
            var radius = statusSize.Y * 0.7f;
            StudioTheme.DrawWorkingMark(drawList, new Vector2(center.X, center.Y - statusSize.Y * 1.6f - radius), radius, alpha);
        }
        drawList.AddText(
            new Vector2(center.X - statusSize.X / 2f, center.Y - statusSize.Y),
            ImGui.GetColorU32(new Vector4(0.91f, 0.90f, 0.88f, alpha)),
            status);
        drawList.AddText(
            new Vector2(center.X - hintSize.X / 2f, center.Y + hintSize.Y),
            ImGui.GetColorU32(new Vector4(0.50f, 0.47f, 0.54f, alpha)),
            hint);
    }

#if DEBUG
    internal static void TransitionSelfCheck()
    {
        const ulong start = 100;
        var reveal = start + ActorSettleFrames;
        var end = reveal + RevealFrames;
        for (var frame = start; frame <= end + 1; frame++)
        {
            var black = FadeLeft(frame, end, RevealFrames);
            if (frame <= reveal && black != 1f
                || frame > reveal && frame < end && black is <= 0f or >= 1f
                || frame >= end && black != 0f)
                throw new InvalidOperationException("The opening must hold black until the actor settles and then reveal the studio.");

            var coverEnd = frame + FramesToBlack(black);
            if (black == 1f && coverEnd != frame || black == 0f && coverEnd != frame + CloseFadeFrames)
                throw new InvalidOperationException("Only a fully visible studio needs the whole closing fade.");
            for (var close = frame; close <= coverEnd; close++)
            {
                var opacity = 1f - FadeLeft(close, coverEnd, CloseFadeFrames);
                if (opacity < black || close == coverEnd && opacity != 1f)
                    throw new InvalidOperationException("Exit must darken the current frame without a flash.");
                black = opacity;
            }
        }

        // The status fades in and out over the working mark's fade at 60 fps, and a long hitch cannot overshoot.
        var status = 0f;
        for (var step = 0; step < 6; step++)
            status = StepStatusOpacity(status, true, 1f / 60f);
        if (status is < 0.49f or > 0.51f || StepStatusOpacity(status, true, 1f) != 1f || StepStatusOpacity(1f, false, 1f) != 0f)
            throw new InvalidOperationException("The black screen's status must fade in and out over WorkingFadeSeconds.");
    }
#endif
}
