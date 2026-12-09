using System.Diagnostics;

namespace Sorcha;

// A card picture still on its way after SlowPictureWait of being on screen is logged once per session with the stage it
// waits in: fetch (OnlineLibrary.FetchStage), size check (DrawablePictures) and texture load, so a spinner that never
// ends shows in the log where it stopped. A card off screen fetches nothing, so its wait starts again when it
// returns. The line names stages only, never a mod or a path.
internal sealed partial class SorchaWindow
{
    private static readonly TimeSpan SlowPictureWait = TimeSpan.FromSeconds(20);
    // Mod key -> when its card began waiting and the last frame it was drawn waiting. Cleared at each Open.
    private readonly Dictionary<string, (long Since, ulong Frame)> pictureWaits = new(StringComparer.Ordinal);
    private bool slowPictureLogged;

    private void ResetSlowPictures()
    {
        pictureWaits.Clear();
        slowPictureLogged = false;
    }

    private void NoteSlowPicture(OnlineEntry entry, string? picture)
    {
        if (slowPictureLogged)
            return;
        var key = entry.Mod.Key;
        if (!online.PictureComing(entry) && !PictureLoading(picture))
        {
            pictureWaits.Remove(key);
            return;
        }
        var frame = pluginInterface.UiBuilder.FrameCount;
        var now = Stopwatch.GetTimestamp();
        if (!pictureWaits.TryGetValue(key, out var wait) || wait.Frame + 1 < frame)
            wait = (now, frame);
        pictureWaits[key] = wait with { Frame = frame };
        if (Stopwatch.GetElapsedTime(wait.Since, now) < SlowPictureWait)
            return;

        slowPictureLogged = true;
        var texture = GetTexture(picture);
        Exception? failure = null;
        texture?.TryGetWrap(out _, out failure);
        log.Warning("[Pictures] A card's picture has waited {Seconds:F0} s on screen: fetch {Fetch}, size check {Check}, texture {Texture}; {Waiting} cards waiting.",
            SlowPictureWait.TotalSeconds,
            online.FetchStage(entry),
            picture is null ? "not started" : drawablePictures.State(picture).ToString(),
            texture is null ? "not asked for" : failure is null ? "loading" : failure.GetType().Name,
            pictureWaits.Count);
    }
}
