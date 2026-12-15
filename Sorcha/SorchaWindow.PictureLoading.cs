using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The loading spinner of a picture frame: a card, the details panel or a placeholder card whose picture is on its way
// shows the working mark (StudioTheme.Working.cs), while a card without any picture shows its part's icon, so a picture
// still downloading does not look like a mod with none. The spinner waits and fades in like every working mark
// (StudioTheme.WorkingAlpha), and the picture that ends a shown spinner cross-fades with it (DrawPictureArrival).
internal sealed partial class SorchaWindow
{
    // Unscaled.
    private const float SpinnerRadius = 10f;
    // The card's action icon slot (DrawCard), about the icon's size.
    private const float ActionSpinnerRadius = 6f;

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
        DrawWorkingMark(draw, start + size / 2f, radius * scale, WorkingAlpha((float)time - since));
    }

    // For a frame that draws its picture, in place of ClearPictureWait: the picture's tint (white at its opacity) as it
    // takes the spinner's place. A picture that came before its spinner showed draws at once; one that ends a shown
    // spinner fades in over WorkingFadeSeconds on the spinner's frame while the spinner fades out, as a busy button's
    // label and mark do, so the spinner's end eases like its start. Draws that frame and spinner under the picture.
    private static uint DrawPictureArrival(ImDrawListPtr draw, Vector2 start, Vector2 size, float scale, float rounding)
    {
        var storage = ImGui.GetStateStorage();
        var waitKey = ImGui.GetID("##PictureWait");
        var arrivedKey = ImGui.GetID("##PictureArrived");
        var markKey = ImGui.GetID("##PictureArrivedMark");
        var now = (float)ImGui.GetTime();
        var since = storage.GetFloat(waitKey, -1f);
        if (since >= 0f)
        {
            storage.SetFloat(waitKey, -1f);
            var mark = WorkingAlpha(now - since);
            if (mark > 0f)
            {
                storage.SetFloat(arrivedKey, now);
                storage.SetFloat(markKey, mark);
            }
        }
        var arrived = storage.GetFloat(arrivedKey, -1f);
        var shown = arrived < 0f ? 1f : Math.Clamp((now - arrived) / WorkingFadeSeconds, 0f, 1f);
        if (shown >= 1f)
        {
            if (arrived >= 0f)
                storage.SetFloat(arrivedKey, -1f);
            return uint.MaxValue;
        }
        draw.AddRectFilled(start, start + size, ImGui.GetColorU32(Surface), rounding);
        DrawWorkingMark(draw, start + size / 2f, SpinnerRadius * scale, storage.GetFloat(markKey, 1f) * (1f - shown));
        // Packed by hand, as uint.MaxValue is: ImGui.GetColorU32 would also dim the picture in a disabled block.
        return (uint)MathF.Round(shown * 255f) << 24 | 0x00FFFFFFu;
    }

    private static void ClearPictureWait(string waitId = "##PictureWait")
    {
        var storage = ImGui.GetStateStorage();
        var key = ImGui.GetID(waitId);
        if (storage.GetFloat(key, -1f) >= 0f)
            storage.SetFloat(key, -1f);
    }

}
