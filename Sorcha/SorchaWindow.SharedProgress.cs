using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using static Sorcha.StudioTheme;

namespace Sorcha;

// A shared download's progress, one line drawn the same in both places it shows: under the look's name on its Saved
// looks row (SorchaWindow.PartnerLookRows.cs), and under the look in Partner options, even when the previous studio's
// copy is still downloading. The working mark, then text counting the mods, with a bar under both; its tooltip names
// the stage and the mod.
internal sealed partial class SorchaWindow
{
    // The bar's empty part, under its AccentGold fill.
    private static readonly Vector4 SharedBarBack = new(AccentGold.X, AccentGold.Y, AccentGold.Z, 0.18f);

    // Fraction: the bar's fill, or null for no bar (a look waiting for another's download). Tooltip: null for none.
    private sealed record SharedLine(string Text, float? Fraction, string? Tooltip);

    // What the queue is doing now, the number of the mod it is on, and the share of the queue done.
    private (string Stage, int Index, float Fraction) SharedProgressOf(SharedDownload download)
    {
        var step = download.Finished ? null : download.Steps[download.Next];
        var current = tryout is { Finish: not null } active && download.Installing ? active : null;
        var stage = step is null ? "Finishing" : current is not null ? SharedModStage(current)
            : tryout is not null ? "Waiting for another install"
            : step.Route == SharedModRoute.XmaByName ? "Searching" : "Reading page";
        return (stage, download.Next + (step is null ? 0 : 1), download.Progress(current is null ? 0 : TryoutProgress(current.Entry) ?? 0));
    }

    private SharedLine SharedLineOf(SharedDownload download)
    {
        var (stage, index, fraction) = SharedProgressOf(download);
        var title = download.CurrentTitle;
        return new SharedLine($"Getting mods {index}/{download.Steps.Length}", fraction, title.Length > 0 ? $"{stage}: {title}" : stage);
    }

    // The line's height: its text, and its bar a Hairline under it.
    private static float SharedLineHeight(SharedLine line)
        => ImGui.GetFontSize() + (line.Fraction is null ? 0f : (StudioSpacing.Hairline + StudioSpacing.Inset) * ImGuiHelpers.GlobalScale);

    // Draws line from its top-left start, width wide; the text is cut to fit after the mark. The line, bar included,
    // waits and fades in like a WorkingText line, so a queue of mods already installed does not flash it. Each caller
    // draws it under an ID of its own (the Saved looks row, or Partner options' one line).
    private static void DrawSharedLine(ImDrawListPtr draw, SharedLine line, Vector2 start, float width)
    {
        var alpha = WorkingAlpha(WorkingLineWait());
        var mark = WorkingMarkWidth;
        var textStart = start with { X = start.X + mark };
        draw.AddText(textStart, ImGui.GetColorU32(Muted with { W = Muted.W * alpha }), FitText(line.Text, MathF.Max(0f, width - mark)));
        DrawMarkBefore(textStart, alpha: alpha);
        if (line.Fraction is not { } fraction)
            return;
        var scale = ImGuiHelpers.GlobalScale;
        var barTop = start.Y + ImGui.GetFontSize() + StudioSpacing.Hairline * scale;
        var barBottom = barTop + StudioSpacing.Inset * scale;
        draw.AddRectFilled(new Vector2(start.X, barTop), new Vector2(start.X + width, barBottom), ImGui.GetColorU32(SharedBarBack with { W = SharedBarBack.W * alpha }));
        draw.AddRectFilled(new Vector2(start.X, barTop), new Vector2(start.X + width * fraction, barBottom), ImGui.GetColorU32(AccentGold with { W = AccentGold.W * alpha }));
    }

    // Partner options' copy of the line, under the look's picker.
    private void DrawSharedProgress(SharedDownload download)
    {
        var line = SharedLineOf(download);
        var width = ImGui.GetContentRegionAvail().X;
        DrawSharedLine(ImGui.GetWindowDrawList(), line, ImGui.GetCursorScreenPos(), width);
        ImGui.Dummy(new Vector2(width, SharedLineHeight(line)));
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && line.Tooltip is { } tooltip)
            ImGui.SetTooltip(tooltip);
    }

    private string SharedModStage(Tryout current)
    {
        if (current.Stage != TryoutStage.Preparing || current.Entry.Downloaded)
            return TryoutStageText;
        return OnlineLibrary.DownloadPercent(Volatile.Read(ref current.PrepareProgress)) switch
        {
            0 => "Downloading",
            100 => "Checking",
            var percent => $"Downloading {percent}%",
        };
    }
}
