using System.Numerics;

namespace Sorcha;

// A saved look's picture (SorchaWindow.LookPictures.cs): a portrait of the game's frame around the character, shown on
// the look's row in Saved looks so looks are told apart at a glance.
internal static class LookPicture
{
    // The saved size: a 3:4 portrait, small enough that a list of looks costs little to load.
    internal const int Width = 192;
    internal const int Height = 256;

    // The crop of the frame, in texture coordinates: the frame's whole height and a 3:4 width centered on the
    // character's screen x, slid back inside the frame near its edges. centerX is in pixels from the frame's left.
    internal static (Vector2 Uv0, Vector2 Uv1) Crop(Vector2 frame, float centerX)
    {
        var width = MathF.Min(1f, frame.Y * Width / Height / frame.X);
        var left = Math.Clamp(centerX / frame.X - width / 2f, 0f, 1f - width);
        return (new Vector2(left, 0f), new Vector2(left + width, 1f));
    }

#if DEBUG
    public static void SelfCheck()
    {
        static bool Near((Vector2 Uv0, Vector2 Uv1) crop, float left, float right)
            => MathF.Abs(crop.Uv0.X - left) < 0.0001f && MathF.Abs(crop.Uv1.X - right) < 0.0001f && crop.Uv0.Y == 0f && crop.Uv1.Y == 1f;

        // 2560x1440: a 1080-pixel wide crop, about 0.42 of the width.
        if (!Near(Crop(new Vector2(2560f, 1440f), 1280f), 0.2890625f, 0.7109375f)
            || !Near(Crop(new Vector2(2560f, 1440f), 0f), 0f, 0.421875f)
            || !Near(Crop(new Vector2(2560f, 1440f), 2560f), 0.578125f, 1f)
            || !Near(Crop(new Vector2(800f, 1440f), 400f), 0f, 1f))
            throw new InvalidOperationException("A look picture must be a 3:4 crop around the character, inside the frame.");
    }
#endif
}
