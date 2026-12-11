using System.Numerics;

namespace Sorcha;

internal readonly record struct StudioPanel(Vector2 Position, Vector2 Size)
{
    public Vector2 End => Position + Size;
}

// The studio's panels. The middle of the screen stays free for the character: the mouse moves the camera there
// (SorchaWindow.Stage.cs), so there is no camera panel. Navigation is the room above Chat 2 in the left column; the
// navigation panel (sections, then Current appearance) is drawn only as tall as its content within it. Details is the
// column just left of the inspector where a card's hover preview and its details panel open, only while they show,
// over the stage's right side, so the list keeps the inspector's whole height.
internal sealed record StudioLayout(StudioPanel Navigation, StudioPanel Chat, StudioPanel Inspector, StudioPanel Actions, StudioPanel Details)
{
    // Unscaled. The room between panels, and between a panel and a hover preview opened beside it.
    public const float Gap = StudioSpacing.Gap;
    // Unscaled. The footer's height: one Action row inside the panel padding (StudioSpacing.Panel above and below). An
    // Action row is the font plus 22 (FramePadding and ActionPadding), so 42 fits Dalamud's font sizes up to 20 px.
    private const float ActionHeight = 2f * StudioSpacing.Panel + 42f;

    public static StudioLayout Calculate(Vector2 origin, Vector2 size, float scale)
    {
        var margin = MathF.Min(StudioSpacing.Panel * scale, size.X * 0.0125f);
        var gap = Gap * scale;
        var navigationWidth = MathF.Min(Math.Clamp(size.X * 0.17f, 220f * scale, 320f * scale), size.X * 0.22f);
        var inspectorWidth = MathF.Min(Math.Clamp(size.X * 0.29f, 360f * scale, 520f * scale), size.X * 0.38f);
        var actionHeight = MathF.Min(ActionHeight * scale, size.Y * 0.24f);
        var chatHeight = MathF.Min(280f * scale, size.Y * 0.28f);
        var navigationHeight = size.Y - 2f * margin - chatHeight - gap;
        var right = origin.X + size.X - margin - inspectorWidth;
        var bottom = origin.Y + size.Y - margin;
        var inspectorHeight = size.Y - 2f * margin - actionHeight - gap;
        var detailsWidth = MathF.Min(Math.Clamp(size.X * 0.24f, 320f * scale, 480f * scale), right - (origin.X + margin + navigationWidth) - 2f * gap);

        return new StudioLayout(
            new(new(origin.X + margin, origin.Y + margin), new(navigationWidth, navigationHeight)),
            new(new(origin.X + margin, bottom - chatHeight), new(navigationWidth, chatHeight)),
            new(new(right, origin.Y + margin), new(inspectorWidth, inspectorHeight)),
            new(new(right, bottom - actionHeight), new(inspectorWidth, actionHeight)),
            new(new(right - gap - detailsWidth, origin.Y + margin), new(detailsWidth, size.Y - 2f * margin)));
    }

#if DEBUG
    public static void SelfCheck()
    {
        foreach (var size in new Vector2[] { new(1280, 720), new(1920, 1080), new(2560, 1440), new(3440, 1440) })
        {
            foreach (var scale in new[] { 1f, 1.5f, 2f })
            {
                var origin = new Vector2(37, 53);
                var layout = Calculate(origin, size, scale);
                StudioPanel[] panels = [layout.Navigation, layout.Chat, layout.Inspector, layout.Actions, layout.Details];
                foreach (var panel in panels)
                {
                    if (panel.Position.X < origin.X || panel.Position.Y < origin.Y
                        || panel.End.X > origin.X + size.X || panel.End.Y > origin.Y + size.Y
                        || panel.Size.X <= 0 || panel.Size.Y <= 0)
                        throw new InvalidOperationException("A studio panel extends outside the viewport.");
                }

                for (var first = 0; first < panels.Length; first++)
                {
                    for (var second = first + 1; second < panels.Length; second++)
                    {
                        if (panels[first].Position.X < panels[second].End.X && panels[first].End.X > panels[second].Position.X
                            && panels[first].Position.Y < panels[second].End.Y && panels[first].End.Y > panels[second].Position.Y)
                            throw new InvalidOperationException("Studio panels overlap.");
                    }
                }
            }
        }
    }
#endif
}
