using Dalamud.Bindings.ImGui;

namespace Sorcha;

// A scrolling area whose content's height depends on its width: wrapped text, 16:9 pictures, card grids. Its content is
// always as wide as it is with the scrollbar: without one, the child is narrower by the scrollbar's width instead. If
// ImGui's scrollbar narrowed the content, pictures, buttons and cards would move sideways whenever it came or went; and
// narrower pictures are shorter, so content that overflowed by less than the narrowing would fit once narrowed, ImGui
// would hide the scrollbar, and it would flip every frame. StableScroll also decides the scrollbar itself, against the
// room the area can take (End).
internal sealed class StableScroll
{
    // Within this many frames of the last change, another change counts as a flip (RapidFlips).
    private const int FlipFrames = 10;
    private int lastChangeFrame = int.MinValue / 2;

    // Whether the scrollbar shows this frame.
    public bool Shown { get; private set; }

    // Changes that followed the previous one within FlipFrames frames; the browse test requires none.
    public int RapidFlips { get; private set; }

    // Another list replaces the content (a new part): its scrollbar is decided afresh from its first frame, which starts
    // without one. Keeping the last list's decision would draw a scrollbar on an empty list for that frame; a long list
    // has one frame without it instead, its cards laid out the same (Begin).
    public void Forget() => Shown = false;

    // ImGui.BeginChild filling the remaining room, less below at its bottom (for a row drawn under it), with the
    // scrollbar decided here; call End either way.
    public bool Begin(string id, float below = 0f)
    {
        var width = ImGui.GetContentRegionAvail().X - (Shown ? 0f : ImGui.GetStyle().ScrollbarSize);
        // ImGui's convention: a negative height fills the rest of the window less that much; 0 fills it all.
        return ImGui.BeginChild(id, new System.Numerics.Vector2(MathF.Max(1f, width), below > 0f ? -below : 0f), false,
            Shown ? ImGuiWindowFlags.AlwaysVerticalScrollbar : ImGuiWindowFlags.NoScrollbar);
    }

    // Ends the child and returns its content's height, measured where the last item ended. Room is the height the child
    // can take: a child sized to its last measured content (the details body) passes its limit, since content that grew
    // since that measurement still fits there; omitted, it is the child's own height.
    public float End(float? room = null)
    {
        var content = ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y;
        var next = NextShown(content, room ?? ImGui.GetWindowHeight());
        ImGui.EndChild();
        if (next != Shown)
        {
            var frame = ImGui.GetFrameCount();
            if (frame - lastChangeFrame <= FlipFrames)
                RapidFlips++;
            lastChangeFrame = frame;
            Shown = next;
        }
        return content;
    }

    // Whether the scrollbar shows next frame, for content measured at a height in a child that can take room. The content's
    // width, so its height, does not depend on the scrollbar (Begin), so no margin is needed against flipping. The pixel
    // of slack is ImGui's flooring of window sizes: a panel sized to its content's measured height may come out up to a
    // pixel shorter.
    private static bool NextShown(float content, float room)
        => content > room + 1f;

#if DEBUG
    public static void SelfCheck()
    {
        const float height = 600f;
        if (Changes(false, height + 1f) != 0 || Changes(false, height - 30f) != 0)
            throw new InvalidOperationException("Content that fits must never show the scrollbar.");
        if (Changes(false, height + 2f) != 1)
            throw new InvalidOperationException("Content that overflows must show the scrollbar once and keep it.");
        // Shown, then the content shrank below the height (another mod, a closed group): one change, then none.
        if (Changes(true, height - 6f) != 1)
            throw new InvalidOperationException("Content that fits must drop the scrollbar once.");

        // The details panel is as tall as its content measured on the previous frame, and the whole column with the
        // scrollbar (SorchaWindow.DrawDetailsPanel). When a mod's page loads, its details can grow past that height yet
        // stay well within the column; judged against the panel's own height, the growth would show the scrollbar.
        if (PanelChanges(useRoom: false) == 0)
            throw new InvalidOperationException("The check no longer reproduces the details panel's needless scrollbar.");
        if (PanelChanges(useRoom: true) != 0)
            throw new InvalidOperationException("Content that grows within the column must not show the scrollbar.");

        static int PanelChanges(bool useRoom)
        {
            const float loading = 200f, loaded = 400f;
            var shown = false;
            var measured = loading;
            var changes = 0;
            for (var frame = 0; frame < 8; frame++)
            {
                var panel = shown ? height : measured;
                var content = frame == 0 ? loading : loaded;
                var next = NextShown(content, useRoom ? height : panel);
                changes += next != shown ? 1 : 0;
                shown = next;
                measured = content;
            }
            return changes;
        }

        static int Changes(bool shown, float content)
        {
            var changes = 0;
            for (var frame = 0; frame < 6; frame++)
            {
                var next = NextShown(content, height);
                changes += next != shown ? 1 : 0;
                shown = next;
            }
            return changes;
        }
    }
#endif
}
