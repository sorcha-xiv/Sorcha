namespace Sorcha;

// Built tattoos whose skin changed are flagged, not rebuilt. A tattoo built from a loose texture (TattooBuilder) is the
// skin of the click with the tattoo laid over it, so after a race or body change it shows the old skin, or nothing.
// Once a change has settled (AdvanceVisibleFiles), each previewed layer that Sorcha built is checked against the body
// skin textures on the actor (TattooBuilder.SkinChanged), and Current appearance marks a changed one with a warning
// icon whose tooltip says to take it off and click its card again. An automatic rebuild would delete the old mod from
// Penumbra (leaving saved looks that use it incomplete) and hold the one tryout slot about 10 s.
internal sealed partial class SorchaWindow
{
    private const string StaleTattooNote = "Made for the skin you had when you clicked it. Take it off and click its card again to lay it over this one.";

    private HashSet<string> staleTattoos = new(StringComparer.OrdinalIgnoreCase);

    // On the framework thread, right after the settled measurement of visible files: a few folder checks per layer, and
    // one resource-tree read (about 10 ms) only while a built tattoo is previewed.
    private void MeasureStaleTattoos()
    {
        var built = preview.ActiveLayers
            .Where(layer => tryoutLedger.Contains(layer.ModDirectory)
                && preview.FolderOf(layer.ModDirectory) is { } folder && Directory.Exists(Path.Combine(folder, "base")))
            .Select(layer => (layer.ModDirectory, Folder: preview.FolderOf(layer.ModDirectory)!))
            .ToArray();
        if (built.Length == 0)
        {
            staleTattoos.Clear();
            return;
        }
        var skin = SlowStep.Measure(log, "studio.tattoo-skin", () => preview.BodySkinTextures(brio.Actor)).Select(texture => texture.ActualPath).ToArray();
        // No skin on the actor (a failed read, or gear covering it all) says nothing about a change.
        staleTattoos = skin.Length == 0
            ? []
            : built.Where(pack => TattooBuilder.SkinChanged(pack.Folder, skin)).Select(pack => pack.ModDirectory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (staleTattoos.Count > 0)
            Trace("studio.tattoo-skin", true, $"{staleTattoos.Count} built tattoo(s) laid over another skin than the one shown.");
    }
}
