using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The loading spinner of a picture frame: a card, the details panel or a placeholder card whose picture is on its way
// shows a gold arc turning on a faint ring, while a card without any picture shows its part's icon, so a picture
// still downloading does not look like a mod with none.
// The spinner waits SpinnerDelay before it fades in: most pictures on disk load within a few frames, and a spinner
// flashing for those frames would read as flicker.
internal sealed partial class SorchaWindow
{
    // Unscaled.
    private const float SpinnerRadius = 10f;
    // The card's action icon slot (DrawCard), about the icon's size.
    private const float ActionSpinnerRadius = 6f;
    private const float SpinnerLine = 2f;
    // Seconds a picture may keep the player waiting before its spinner shows, then the seconds it takes to fade in.
    private const float SpinnerDelay = 0.15f;
    private const float SpinnerFadeIn = 0.2f;
    private const double SpinnerTurnsPerSecond = 1.2;

    private static float SpinnerAlpha(float waited) => Math.Clamp((waited - SpinnerDelay) / SpinnerFadeIn, 0f, 1f);

    // True while the picture at path is on its way to the screen: its size check (DrawablePictures) or its texture load
    // still runs. False once it is drawable, and for no path, a refused file or a failed load, which keep the icon.
    private bool PictureLoading(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        var check = drawablePictures.State(path);
        if (check != PictureCheck.Allowed)
            return check == PictureCheck.Pending;
        return GetTexture(path) is { } texture && !texture.TryGetWrap(out _, out var failure) && failure is null;
    }

    // Centered in the frame. When the wait began is kept in ImGui's per-window storage under the caller's ID stack (each
    // card pushes its own ID) and waitId, so the delay is per frame on screen; ClearPictureWait forgets it once the wait
    // is over. A card's action icon slot uses its own waitId and a smaller radius (DrawCard, CardLook.ActionChecking).
    private static void DrawPictureSpinner(ImDrawListPtr draw, Vector2 start, Vector2 size, float scale,
        string waitId = "##PictureWait", float radius = SpinnerRadius)
    {
        var storage = ImGui.GetStateStorage();
        var key = ImGui.GetID(waitId);
        var time = ImGui.GetTime();
        var since = storage.GetFloat(key, -1f);
        if (since < 0f)
        {
            since = (float)time;
            storage.SetFloat(key, since);
        }
        var alpha = SpinnerAlpha((float)time - since);
        if (alpha <= 0f)
            return;

        var center = start + size / 2f;
        radius *= scale;
        var line = SpinnerLine * scale;
        draw.AddCircle(center, radius, ImGui.GetColorU32(Muted with { W = 0.2f * alpha }), 32, line);
        var angle = (float)(time * SpinnerTurnsPerSecond % 1.0 * Math.Tau);
        draw.PathArcTo(center, radius, angle, angle + MathF.PI / 2f, 12);
        draw.PathStroke(ImGui.GetColorU32(AccentGold with { W = alpha }), ImDrawFlags.None, line);
    }

    private static void ClearPictureWait(string waitId = "##PictureWait")
    {
        var storage = ImGui.GetStateStorage();
        var key = ImGui.GetID(waitId);
        if (storage.GetFloat(key, -1f) >= 0f)
            storage.SetFloat(key, -1f);
    }

#if DEBUG
    internal static void PictureLoadingSelfCheck()
    {
        if (SpinnerAlpha(0f) != 0f || SpinnerAlpha(SpinnerDelay) != 0f || SpinnerAlpha(SpinnerDelay + SpinnerFadeIn / 2f) is < 0.49f or > 0.51f
            || SpinnerAlpha(SpinnerDelay + SpinnerFadeIn) != 1f || SpinnerAlpha(60f) != 1f || SpinnerAlpha(-1f) != 0f)
            throw new InvalidOperationException("A picture's spinner must wait SpinnerDelay, then fade in over SpinnerFadeIn.");
    }
#endif
}
