using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Sorcha;

// A busy text button's state (StudioTheme.Buttons.cs). Tooltip names the wait, shown on hover while the button is
// disabled; Text shows beside the working mark, empty for the mark alone.
internal sealed record Working(string Tooltip, string Text = "");

// The working mark, drawn wherever Sorcha is busy for the player: a gold spark circling a faint ring and trailing a
// fading thread, around a small four-point star that twinkles. The spark's turn is eased (WorkingTurn): it lingers at
// the top and sweeps through the bottom, so the mark reads as alive rather than mechanical, from a card's action slot to
// the studio's loading screen. Colors go through ImGui.GetColorU32, so a disabled block dims the mark with its text.
//
// The working standard: anything the player waits on shows this mark, and no text ever ends in "..." to say so (the
// validation script fails on one). Text beside the mark only says what the player cannot already know, so a wait they
// just clicked shows the mark alone. The busy state takes the place and size of what it stands in for, so nothing around
// it moves. A wait shorter than WorkingDelaySeconds shows nothing new, so a few frames of work never flash; then the mark
// fades in over WorkingFadeSeconds (WorkingAlpha).
// - A button busy with the action just clicked (Keep this look, Exit, a base's install) stays the same button, same
//   size and id, disabled, and passes a Working (StudioTheme.Buttons.cs): its own label stays through the delay, then
//   fades out as the mark fades in at full strength, alone for an empty working text. Text beside it is only news the
//   click does not give, such as a download's "42%". The Working's tooltip names the wait ("Restoring your session"),
//   since the mark stands in for the label.
// - A wait the player did not just start, or one filling an empty place (a fit, a list loading, a shared download): a
//   line of text (WorkingText, or DrawMarkBefore and WorkingLineWait for a line drawn by hand) naming what runs in the
//   present participle ("Fitting", "Getting mods 2/5"), the mark one text line square before it so the text never moves.
// - A picture or a square slot (a card's action, the XIV Mod Archive account): the mark alone, centered, its tooltip
//   naming the wait (SorchaWindow.PictureLoading.cs).
// - The black opening and exit screen: a larger mark above its status, which waits its own longer delay, since most
//   openings finish under it, then fades in over WorkingFadeSeconds and fades out with the black
//   (SorchaWindow.Transition.cs).
internal static partial class StudioTheme
{
    private const double WorkingTurnsPerSecond = 0.9;
    // How far the spark's speed swings around its mean over a turn. Below 1/Tau it never stops or turns back.
    private const double WorkingEase = 0.1;
    // The trail behind the spark, as a share of a turn, and the segments drawing its fade.
    private const float WorkingTrail = 0.38f;
    private const int WorkingTrailSegments = 16;
    private const double WorkingTwinklesPerSecond = 0.7;
    // The mark's radius beside a line of text, as a share of the line's height.
    private const float WorkingTextRadius = 0.4f;
    // Seconds a wait may last before its mark shows, then the seconds the mark takes to fade in. Most pictures on disk
    // and most saves finish within a few frames, and a mark flashing for those frames would read as flicker.
    internal const float WorkingDelaySeconds = 0.15f;
    internal const float WorkingFadeSeconds = 0.2f;

    // The mark's opacity after waited seconds of a wait.
    internal static float WorkingAlpha(float waited) => Math.Clamp((waited - WorkingDelaySeconds) / WorkingFadeSeconds, 0f, 1f);

    // The spark's position at time seconds, in turns clockwise from the top.
    internal static double WorkingTurn(double time)
    {
        var turns = time * WorkingTurnsPerSecond;
        return turns - WorkingEase * Math.Sin(turns * Math.Tau);
    }

    // The width the mark and its gap take before a label.
    internal static float WorkingMarkWidth => ImGui.GetTextLineHeight() + ImGui.GetStyle().ItemInnerSpacing.X;

    // Gold by default; color draws the whole mark in one color instead, so it reads on a gold button.
    internal static void DrawWorkingMark(ImDrawListPtr draw, Vector2 center, float radius, float alpha = 1f, Vector4? color = null)
    {
        if (alpha <= 0f || radius <= 0f)
            return;
        var time = ImGui.GetTime();
        var line = MathF.Max(1f, radius * 0.2f);
        var ring = color ?? Muted;
        var thread = color ?? AccentGold;
        var spark = color ?? AccentGoldBright;
        draw.AddCircle(center, radius, ImGui.GetColorU32(ring with { W = ring.W * 0.18f * alpha }), 32, line * 0.75f);

        var head = WorkingTurn(time);
        var previous = OnRing(center, radius, head);
        for (var segment = 1; segment <= WorkingTrailSegments; segment++)
        {
            var share = segment / (float)WorkingTrailSegments;
            var point = OnRing(center, radius, head - WorkingTrail * share);
            var fade = 1f - share;
            draw.AddLine(previous, point, ImGui.GetColorU32(thread with { W = thread.W * alpha * fade }), line * (0.4f + 0.6f * fade));
            previous = point;
        }
        draw.AddCircleFilled(OnRing(center, radius, head), line * 1.1f, ImGui.GetColorU32(spark with { W = spark.W * alpha }), 12);

        // Two crossed diamonds make the star; where they overlap the center glows a little brighter.
        var twinkle = 0.5f + 0.5f * MathF.Sin((float)(time * WorkingTwinklesPerSecond % 1.0 * Math.Tau));
        var arm = radius * (0.3f + 0.14f * twinkle);
        var waist = MathF.Max(0.6f, radius * 0.1f);
        var star = ImGui.GetColorU32(thread with { W = thread.W * alpha * (0.5f + 0.5f * twinkle) });
        draw.AddQuadFilled(center with { Y = center.Y - arm }, center with { X = center.X + waist }, center with { Y = center.Y + arm },
            center with { X = center.X - waist }, star);
        draw.AddQuadFilled(center with { X = center.X - arm }, center with { Y = center.Y - waist }, center with { X = center.X + arm },
            center with { Y = center.Y + waist }, star);
    }

    // A busy line: the working mark, then text in Muted, cut to fit. It starts at the cursor, so it can follow a control
    // on the same line (ImGui.SameLine); the mark is centered on the text's own line, which ImGui lowers beside a framed
    // control. Mark and text wait and fade in together (WorkingAlpha), but the line takes its room from its first frame,
    // so nothing moves when it shows.
    internal static void WorkingText(string text)
    {
        var alpha = WorkingAlpha(WorkingLineWait());
        var mark = WorkingMarkWidth;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + mark);
        ImGui.TextColored(Muted with { W = Muted.W * alpha }, FitText(text, ImGui.GetContentRegionAvail().X));
        DrawMarkBefore(ImGui.GetItemRectMin(), alpha: alpha);
    }

    // Seconds a busy line has shown. A line is drawn only while busy, so its wait starts on the first frame it is drawn
    // after a frame without it: the frame it was last drawn is kept beside the start, in ImGui's per-window storage under
    // the caller's ID stack, so the wait ends without the caller clearing it. The text may change meanwhile ("Getting
    // <body>", then "Fitting") without starting over. A line drawn by hand (DrawMarkBefore) fades with it too.
    internal static float WorkingLineWait()
    {
        var storage = ImGui.GetStateStorage();
        var sinceKey = ImGui.GetID("##WorkingLineSince");
        var frameKey = ImGui.GetID("##WorkingLineFrame");
        var frame = ImGui.GetFrameCount();
        var now = (float)ImGui.GetTime();
        var since = storage.GetFloat(sinceKey, -1f);
        if (since < 0f || storage.GetInt(frameKey, -1) < frame - 1)
        {
            since = now;
            storage.SetFloat(sinceKey, since);
        }
        storage.SetInt(frameKey, frame);
        return now - since;
    }

    // A working button's content over the button just drawn, in the label's color at alpha: the mark alone at its center
    // for an empty text, or the mark then the text, centered together as ImGui centers a label, the text cut to the room
    // inside the padding. At full strength although the button is disabled: the mark shows it at work, not unavailable.
    private static void DrawWorkingLabel(string text, float alpha)
    {
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var color = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        var draw = ImGui.GetWindowDrawList();
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 1f);
        if (text.Length == 0)
            DrawWorkingMark(draw, (min + max) / 2f, ImGui.GetTextLineHeight() * WorkingTextRadius, alpha, color);
        else
        {
            var mark = WorkingMarkWidth;
            var shown = FitText(text, MathF.Max(0f, max.X - min.X - 2f * ImGui.GetStyle().FramePadding.X - mark));
            var content = new Vector2(mark + ImGui.CalcTextSize(shown).X, ImGui.GetTextLineHeight());
            var textStart = (min + max - content) / 2f + new Vector2(mark, 0f);
            draw.AddText(textStart, ImGui.GetColorU32(color with { W = color.W * alpha }), shown);
            DrawMarkBefore(textStart, color, alpha);
        }
        ImGui.PopStyleVar();
    }

    // The mark centered in the text line square before textStart, the top-left of a label (WorkingMarkWidth before it).
    internal static void DrawMarkBefore(Vector2 textStart, Vector4? color = null, float alpha = 1f)
    {
        var size = ImGui.GetTextLineHeight();
        var center = new Vector2(textStart.X - ImGui.GetStyle().ItemInnerSpacing.X - size / 2f, textStart.Y + size / 2f);
        DrawWorkingMark(ImGui.GetWindowDrawList(), center, size * WorkingTextRadius, alpha, color);
    }

    // Seconds the text button labelled label has been busy, or -1 while it is idle. When the wait began is kept in ImGui's
    // per-window storage under the label's id (a "###" id keeps one key while the label changes), like a picture's wait.
    private static float WorkingWait(string label, bool busy)
    {
        ImGui.PushID(label);
        var key = ImGui.GetID("##WorkingSince");
        ImGui.PopID();
        var storage = ImGui.GetStateStorage();
        var since = storage.GetFloat(key, -1f);
        if (!busy)
        {
            if (since >= 0f)
                storage.SetFloat(key, -1f);
            return -1f;
        }
        var now = (float)ImGui.GetTime();
        if (since < 0f)
        {
            since = now;
            storage.SetFloat(key, since);
        }
        return now - since;
    }

    private static Vector2 OnRing(Vector2 center, float radius, double turn)
    {
        var angle = (float)(turn % 1.0 * Math.Tau - Math.PI / 2.0);
        return center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
    }

#if DEBUG
    internal static void WorkingSelfCheck()
    {
        var period = 1.0 / WorkingTurnsPerSecond;
        var last = WorkingTurn(0.0);
        for (var step = 1; step <= 200; step++)
        {
            var turn = WorkingTurn(step * period / 100.0);
            if (turn <= last)
                throw new InvalidOperationException("The working mark's spark must only move forward.");
            last = turn;
        }
        if (Math.Abs(WorkingTurn(period) - 1.0) > 1e-9 || Math.Abs(WorkingTurn(period * 3.25) - WorkingTurn(period * 0.25) - 3.0) > 1e-9)
            throw new InvalidOperationException("The working mark's spark must make one whole turn per period.");
        if (WorkingAlpha(0f) != 0f || WorkingAlpha(WorkingDelaySeconds) != 0f || WorkingAlpha(WorkingDelaySeconds + WorkingFadeSeconds / 2f) is < 0.49f or > 0.51f
            || WorkingAlpha(WorkingDelaySeconds + WorkingFadeSeconds) != 1f || WorkingAlpha(60f) != 1f || WorkingAlpha(-1f) != 0f)
            throw new InvalidOperationException("The working mark must wait WorkingDelaySeconds, then fade in over WorkingFadeSeconds.");
    }
#endif
}
