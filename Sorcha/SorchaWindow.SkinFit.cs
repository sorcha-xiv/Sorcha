using Dalamud.Game.ClientState.Objects.Types;

namespace Sorcha;

// Fit to my body for a tattoo or skin made for another body's skin (SkinFit is the pure part). Once the actor has settled
// on Tattoos (AdvanceTattooFit), the body skin materials it draws are read: one no Tattoos layer of the stack serves is
// the character's own skin (its body mod's, worn look or not), remembered for the session by its game path, and each
// Tattoos layer of the stack with no fit above it is planned against it. The plan is the clothing fit's (PlanBodyFit gets it here), so the card shows the same "Fit to"
// switch and starts on its own after the same pause; the fit is made off the framework thread into a fit mod that
// Penumbra installs and the studio shows right over the original, as a clothing fit (SorchaWindow.BodyFit.cs). Only a fit
// across layouts needs Sorcha Refit.
internal sealed partial class SorchaWindow
{
    // The character's own skin material's textures (sampler -> texture game path) by the material's game path.
    private readonly Dictionary<string, IReadOnlyDictionary<uint, string>> ownSkin = new(StringComparer.OrdinalIgnoreCase);
    // What a fit would change for each Tattoos layer that needs one, by mod directory, as last read with no fit above it.
    private readonly Dictionary<string, SkinFit.Plan> skinFitNeeds = new(StringComparer.OrdinalIgnoreCase);
    // Changes whenever skinFitNeeds does, so the card plans again (BodyFitPlanFor).
    private int skinFitNeedsVersion;

    private void ResetSkinFit()
    {
        ownSkin.Clear();
        skinFitNeeds.Clear();
        skinFitNeedsVersion++;
    }

    // From AdvanceTattooFit, once per settled change: the materials, and Penumbra's answer for each texture they name.
    private void ReadSkinFit(IGameObject actor)
    {
        var materials = SlowStep.Measure(log, "studio.skin-materials", () => preview.BodySkinMaterials(actor));
        if (materials.Count == 0)
            return;
        var layers = preview.ActiveLayers.Where(layer => layer.Enabled).ToArray();
        var folders = layers.Where(layer => FindInstalled(layer.ModDirectory) is { } mod && (mod.Categories & ModCategory.Tattoos) != 0)
            .Select(layer => preview.FolderOf(layer.ModDirectory)).OfType<string>().ToArray();
        foreach (var (gamePath, file) in materials)
        {
            if (!folders.Any(folder => SkinFit.IsIn(file, folder)) && preview.ReadMaterial(file) is { } bytes && DawntrailHair.Parse(bytes) is { Shader: SkinFit.SkinShader } own)
                ownSkin[gamePath] = SkinFit.Samplers(own);
        }
        var changed = false;
        for (var index = 0; index < layers.Length; index++)
        {
            if (FindInstalled(layers[index].ModDirectory) is not { } mod || (mod.Categories & ModCategory.Tattoos) == 0
                || layers.Take(index).Any(above => BodyFit.FittedTo(above.ModName, mod.Name) is not null) || preview.FolderOf(mod.Directory) is not { } folder)
                continue;
            var need = PlanSkinFitAgainst(materials, folder);
            if (need is null ? skinFitNeeds.Remove(mod.Directory) : !skinFitNeeds.TryGetValue(mod.Directory, out var known) || !SameNeed(known, need))
                changed = true;
            if (need is not null)
                skinFitNeeds[mod.Directory] = need;
        }
        if (changed)
            skinFitNeedsVersion++;
    }

    private static bool SameNeed(SkinFit.Plan a, SkinFit.Plan b)
        => a.MaterialFile == b.MaterialFile && a.MaterialGamePath == b.MaterialGamePath && a.From == b.From && a.To == b.To && a.Textures.SequenceEqual(b.Textures);

    // The fit the mod in folder needs: on a body skin material the actor draws from the mod, its textures nothing serves;
    // else its material for another layout that the actor does not draw (some body parts keep another layout's material,
    // so a mod drawn on one is never moved for another).
    private SkinFit.Plan? PlanSkinFitAgainst(IReadOnlyList<(string GamePath, string File)> materials, string folder)
    {
        var drawn = false;
        foreach (var (gamePath, file) in materials)
        {
            if (!SkinFit.IsIn(file, folder))
                continue;
            drawn = true;
            if (SkinFit.Layout(gamePath) is { } layout && ownSkin.TryGetValue(gamePath, out var own) && preview.ReadMaterial(file) is { } bytes
                && SkinFit.PlanFor(file, bytes, folder, gamePath, layout, layout, own, preview.ServedToPreviewActor, preview.GameHas) is { } same)
                return same;
        }
        if (drawn)
            return null;
        foreach (var (gamePath, _) in materials)
        {
            if (SkinFit.Layout(gamePath) is not { } layout || !ownSkin.TryGetValue(gamePath, out var own))
                continue;
            foreach (var sibling in SkinFit.Siblings(gamePath))
            {
                if (materials.Any(material => string.Equals(material.GamePath, sibling, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (preview.ServedToPreviewActor(sibling) is { } served && SkinFit.IsIn(served, folder) && preview.ReadMaterial(served) is { } bytes
                    && SkinFit.PlanFor(served, bytes, folder, gamePath, SkinFit.Layout(sibling)!, layout, own, preview.ServedToPreviewActor, preview.GameHas) is { } across)
                    return across;
            }
        }
        return null;
    }

    // The card's plan for a Tattoos layer (PlanBodyFit), else null when it needs no fit and shows none. A fit across
    // layouts waits for Sorcha Refit like a clothing fit.
    private BodyFitPlan? PlanSkinFit(ModChoice mod, IReadOnlyList<RecipeLayer> layers, int at, ProteusRefit.Status proteus, bool convertsSkin)
    {
        var fit = layers.Take(at).FirstOrDefault(candidate => candidate.Enabled && BodyFit.FittedTo(candidate.ModName, mod.Name) is { } onto && SkinFit.IsOnto(onto));
        if (!skinFitNeeds.TryGetValue(mod.Directory, out var need))
            return fit is null ? null : new(BodyFit.FittedTo(fit.ModName, mod.Name)!, "another skin", "another skin", null, fit);
        var body = $"{SkinFit.Label(need.To)} skin";
        var source = $"{SkinFit.Label(need.From)} skin";
        if (need.Converts && proteus != ProteusRefit.Status.Ready)
            return new(body, source, source, null, fit, ProteusStep(proteus).Blocker, Proteus: proteus);
        if (need.Converts && !convertsSkin)
            return new(body, source, source, null, fit, $"{ProteusRefit.Name} is too old to move skin textures", Proteus: ProteusRefit.Status.Old);
        return new(body, source, source, null, fit, Skin: need);
    }

    // Deferred to Update like StartBodyFit, whose job it fills: AdvanceBodyFit then installs and shows it.
    private void StartSkinFit(ModChoice mod, SkinFit.Plan skin)
    {
        var name = SkinFit.ModName(mod.Name, skin);
        var installed = preview.Mods.Any(candidate => string.Equals(candidate.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
        var folder = Path.Combine(pluginInterface.GetPluginConfigDirectory(), BodyFitFolder);
        var cancellation = new CancellationTokenSource();
        var work = Task.Run(() => MakeSkinFitAsync(mod.Name, name, skin, installed, folder, cancellation.Token), cancellation.Token);
        bodyFit = new BodyFitJob(mod, BodyFitPlanFor(mod)?.Made ?? string.Empty, work, cancellation);
        var carried = skin.Textures.Count(texture => texture.Source is not null);
        var pointed = skin.Textures.Length - carried;
        Trace("fit.start", true, skin.Converts
            ? $"Moving the material and {carried} texture(s) from the {skin.From} layout to {skin.To}, {pointed} texture(s) taken from the character's skin."
            : $"Pointing {pointed} texture(s) nothing serves at the character's own skin.");
    }

    // Off the framework thread: each texture to carry is read by Penumbra, moved by Sorcha Refit and written by Penumbra,
    // then the material naming them goes into the pack.
    private async Task<BodyFitOutcome> MakeSkinFitAsync(string modName, string name, SkinFit.Plan skin, bool installed, string folder, CancellationToken cancellation)
    {
        if (installed)
            return new(name, null, 0, [], [], []);
        var material = File.ReadAllBytes(skin.MaterialFile);
        var work = Path.Combine(folder, "work-" + Guid.NewGuid().ToString("N")[..8]);
        var paths = new Dictionary<int, string>();
        var textures = new List<(string GamePath, string File)>();
        var steps = new List<string>();
        try
        {
            Directory.CreateDirectory(work);
            foreach (var texture in skin.Textures)
            {
                cancellation.ThrowIfCancellationRequested();
                if (texture.Own is { } own)
                {
                    paths[texture.Index] = own;
                    steps.Add($"Texture {texture.Index}: the character's own.");
                    continue;
                }
                var image = await textureCodec.DecodeAsync(texture.Source!, Path.Combine(work, $"in{texture.Index}.tex"), "read the tattoo's texture", cancellation).ConfigureAwait(false);
                var (rgba, width, height, message) = proteusRefit.ConvertSkinTexture(SkinFit.Rgba(image), image.Width, image.Height, skin.From, skin.To);
                if (rgba is null)
                    throw new InvalidDataException($"{ProteusRefit.Name} could not move its textures: {message}");
                var output = Path.Combine(work, $"{texture.Index}.tex");
                await textureCodec.WriteAsync(rgba, width, output, "write the fitted texture", cancellation).ConfigureAwait(false);
                var gamePath = SkinFit.TexturePath(name, texture.Index);
                paths[texture.Index] = gamePath;
                textures.Add((gamePath, output));
                steps.Add($"Texture {texture.Index}: {image.Width} x {image.Height} moved to {width} x {height}.");
            }
            var fitted = SkinFit.WithTextures(material, paths) ?? throw new InvalidDataException($"Sorcha could not rewrite the material of {modName}.");
            DeleteOldFitPacks(folder);
            var pack = Path.Combine(folder, $"{Guid.NewGuid():N}.pmp");
            SkinFit.WritePack(pack, name, $"Made by Sorcha from {modName} ({SkinFit.Label(skin.From)} skin) for your {SkinFit.Label(skin.To)} skin, for your own use. "
                + "Its author's permissions apply; do not share it.", skin.MaterialGamePath, fitted, textures, steps);
            return new(name, pack, 1 + textures.Count, [.. steps], [], []);
        }
        finally
        {
            try
            {
                if (Directory.Exists(work))
                    Directory.Delete(work, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                log.Warning("Sorcha could not delete its skin fit work files ({ErrorType}).", exception.GetType().Name);
            }
        }
    }
}
