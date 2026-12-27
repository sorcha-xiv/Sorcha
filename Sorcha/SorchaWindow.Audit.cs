using System.Diagnostics;

namespace Sorcha;

// The studio's side of the frame audit (FrameAudit.cs): the draw entry point, the "studio" window for a session and the
// "closed" one between sessions, and the waits a player sits through while the studio opens and closes. Update and
// DrawFrame name their parts with audit.Lap; /sorcha audit reports the window so far.
internal sealed partial class SorchaWindow
{
    private readonly FrameAudit audit;
    private bool auditInSession;
    // When each stage of the opening was first seen, zero until then: the session's first frame, GPose, the actor.
    private long openStarted;
    private long openGpose;
    private long openActor;
    // When Exit was asked, zero while no exit runs.
    private long closeStarted;

    public void Draw()
    {
        try
        {
            FollowSession();
            audit.BeginDraw();
            DrawTimedForBrowse();
            audit.EndDraw();
        }
        catch (Exception exception) when (NoteUncaught("drawing", exception))
        {
            throw;
        }
    }

    // /sorcha audit: reports the window so far and starts it again, so a tool measures the stretch it chooses.
    public void ReportAudit()
    {
        audit.Switch(auditInSession ? "studio" : "closed");
        Trace("audit.report", true, "Frame audit reported and restarted.");
    }

    // Opening is timed to the end of the fade-in, in three stages: GPose entered, the actor connected, the studio fully
    // shown. Closing runs from Exit to the restored session. The scene fades in while the HUD check finishes.
    private void FollowSession()
    {
        var now = Stopwatch.GetTimestamp();
        var inSession = isOpen || closeRequested;
        if (inSession != auditInSession)
        {
            auditInSession = inSession;
            if (!inSession && closeStarted != 0)
                audit.SpeedSince("close", closeStarted);
            audit.Switch(inSession ? "studio" : "closed");
            openStarted = inSession ? now : 0;
            openGpose = openActor = 0;
        }
        closeStarted = !closeRequested ? 0 : closeStarted != 0 ? closeStarted : now;
        if (!inSession || closeRequested || openStarted == 0)
            return;
        if (openGpose == 0 && brio.IsGPosing)
        {
            openGpose = now;
            audit.SpeedSince("open.gpose", openStarted);
        }
        if (openGpose != 0 && openActor == 0 && brio.IsActive)
        {
            openActor = now;
            audit.SpeedSince("open.actor", openGpose);
        }
        if (openActor != 0 && studioSettledFrame != 0 && pluginInterface.UiBuilder.FrameCount >= studioSettledFrame)
        {
            audit.SpeedSince("open.reveal", openActor);
            audit.SpeedSince("open", openStarted);
            openStarted = 0;
        }
    }
}
