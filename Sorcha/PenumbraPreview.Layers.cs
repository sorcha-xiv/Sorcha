using Dalamud.Game.ClientState.Objects.Types;
using Penumbra.Api.Enums;

namespace Sorcha;

// The studio's temporary settings on one actor and collection. Cancel ends the preview, including after a
// partially applied replacement. PenumbraPreview.Wear.cs owns the worn settings it gives back.
internal sealed partial class PenumbraPreview
{
    private const int PreviewKey = -0x534F5243;
    // The top layer's priority; each layer below has one less. The one above is left to what must stand over the whole look
    // (CoveredPriority).
    private const int TopLayerPriority = int.MaxValue - 1;
    // The most layers a stack holds.
    private const int MaxLayers = 64;
    // How Penumbra's UI names the studio's temporary settings.
    private const string PreviewSource = "Sorcha (studio preview)";

    private Guid? activeCollectionId;
    private int? activeObjectIndex;
    private IReadOnlyList<RecipeLayer> activeLayers = [];
    // The worn layers the whole stack was last set over. Another worn look changes what the stack turns off.
    private IReadOnlyList<RecipeLayer>? activeOverWorn;

    public bool IsActive => activeCollectionId.HasValue;

    // The studio's stack, top first: the worn look's layers until the studio changes them (PenumbraPreview.Wear.cs), so
    // its rows, Undo, Undo every change and Keep this look all work on the look being edited. Cancel brings the worn layers back.
    public IReadOnlyList<RecipeLayer> ActiveLayers => activeCollectionId.HasValue ? activeLayers : wornLayers;

    public bool Preview(
        ModChoice mod,
        IReadOnlyDictionary<string, IReadOnlyList<string>> options,
        IGameObject? target)
    {
        var layer = new RecipeLayer(
            mod.Directory,
            mod.Name,
            true,
            options.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal));
        return ApplyLayers(AppearancePlan.WithLayer(ActiveLayers, layer, Mods, Requirements), target, $"Previewing {mod.Name}.");
    }

    // redraw: false leaves the model as drawn, for a change Penumbra needs no redraw for: a size mod's RSP edits, which
    // the game reads again when Glamourer next changes the actor in place (SorchaWindow.ApplySize). Penumbra updates its
    // collection cache at once on the game thread, so that Glamourer change already sees the new edits.
    public bool ApplyLayers(IReadOnlyList<RecipeLayer> layers, IGameObject? target, string? successStatus = null, bool redraw = true)
    {
        if (layers.Count > MaxLayers)
        {
            Status = $"An appearance supports up to {MaxLayers} mod layers.";
            return false;
        }
        if (target is null)
        {
            Status = "Connect the Brio GPose actor before changing a mod.";
            return false;
        }
        if (CrashingMod(layers) is { } crashing)
        {
            Status = crashing;
            return false;
        }

        // The one place the stack's order is applied, so every preview, undo and look keeps recolors over their bases.
        var enabled = StudioOrder(layers.Where(layer => layer.Enabled && !IsGoneFromStack(layer)).ToArray());
        // Worn mods the stack took off; with some, even an empty stack is applied, or Cancel would give them back.
        var takenOff = AppearancePlan.TakenOff(enabled, wornLayers);
        if (enabled.Length == 0 && takenOff.Length == 0)
        {
            if (!ClearPreview(redraw))
                return false;
            Status = successStatus ?? "Saved appearance has no active mod layers.";
            return true;
        }

        var objectIndex = (int)target.ObjectIndex;
        try
        {
            if (!HasSupportedApi())
            {
                Status = ApiUnsupported;
                return false;
            }
            var (valid, _, collection) = getCollectionForObject.Invoke(objectIndex);
            if (!valid || collection.Id == Guid.Empty)
            {
                Status = "Penumbra could not identify the Brio actor's effective collection.";
                return false;
            }

            // Every worn layer on this collection is about to be set or turned off. Restoring them in
            // between would rebuild Penumbra's cache for each and queue an extra redraw of the same actor.
            var replacing = activeCollectionId == collection.Id && activeObjectIndex == objectIndex;
            if (replacing && ReferenceEquals(activeOverWorn, wornLayers) && AppearancePlan.OnlyOptionsDiffer(activeLayers, enabled))
                return ChangeOptionsInPlace(collection.Id, objectIndex, enabled, takenOff, successStatus, redraw);
            if (!ClearPreview(redraw, replacing))
                return false;
            activeCollectionId = collection.Id;
            activeObjectIndex = objectIndex;
            for (var index = 0; index < enabled.Length; index++)
                if (!SetPreviewLayer(objectIndex, enabled[index], TopLayerPriority - index))
                    return RejectPreview();
            if (wornCollectionId == collection.Id)
                foreach (var layer in takenOff)
                    if (!TurnOffWornLayer(objectIndex, layer))
                        return RejectPreview();

            activeOverWorn = wornLayers;
            ShowStack(objectIndex, enabled, successStatus, redraw);
            return true;
        }
        catch (Exception exception)
        {
            var restored = Cancel();
            Status = restored
                ? "Penumbra could not activate the saved layers; temporary settings were restored."
                : "Penumbra could not activate the saved layers; restoration is not confirmed. Retry Cancel.";
            log.Warning("Sorcha could not apply Penumbra recipe layers ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // A mod already in the studio's stack or the worn look that Penumbra no longer has (deleted or renamed there). It shows
    // nothing, and asking Penumbra for it would refuse every other change. A missing mod from anywhere else, such as a saved
    // look, is not dropped: Penumbra refuses it and the change is rolled back.
    private bool IsGoneFromStack(RecipeLayer layer)
        => IsReady && (ActiveLayers.Any(active => SameMod(active, layer)) || wornLayers.Any(worn => SameMod(worn, layer)))
            && !Mods.Any(mod => mod.Directory.Equals(layer.ModDirectory, StringComparison.OrdinalIgnoreCase));

    // Why the layers must not be put on, naming the first mod whose chosen options play an animation file that crashes the
    // game (PropSlots), else null.
    public string? CrashingMod(IEnumerable<RecipeLayer> layers)
        => layers.FirstOrDefault(layer => layer.Enabled && FilesOf(layer.ModDirectory) is { CrashingFiles: { Count: > 0 } crashing } files
            && FolderOf(layer.ModDirectory) is { } folder && files.Layout.Files(layer.Options, files.Defaults, folder).Values.Any(crashing.Contains)) is { } mod
            ? $"{mod.ModName} would crash the game: its animation puts a prop in a slot the game does not have."
            : null;

    // The same mods in the same order with other options. Penumbra rebuilds its cache for every setting it is given, so only
    // the changed layers are set again, with any whose setting Penumbra dropped (a reloaded mod) or holds at another
    // priority (ChangeLayerInPlace).
    private bool ChangeOptionsInPlace(Guid collectionId, int objectIndex, RecipeLayer[] enabled, RecipeLayer[] takenOff, string? successStatus, bool redraw)
    {
        for (var index = 0; index < enabled.Length; index++)
        {
            var priority = TopLayerPriority - index;
            if (AppearancePlan.SameLayer(activeLayers[index], enabled[index]) && HoldsPreviewSetting(collectionId, enabled[index], true, priority))
                continue;
            if (!SetPreviewLayer(objectIndex, enabled[index], priority))
                return RejectPreview();
        }
        if (wornCollectionId == collectionId)
            foreach (var layer in takenOff)
                if (!HoldsPreviewSetting(collectionId, layer, false, 0) && !TurnOffWornLayer(objectIndex, layer))
                    return RejectPreview();

        visibleFiles = null;
        CompanionFiles = null;
        if (redraw && playerRedrawOwed)
            RedrawPlayer();
        ShowStack(objectIndex, enabled, successStatus, redraw);
        return true;
    }

    private bool HoldsPreviewSetting(Guid collectionId, RecipeLayer layer, bool enabled, int priority)
        => queryCollectionModSettings.Invoke(collectionId, layer.ModDirectory, out var settings, out var source, PreviewKey) == PenumbraApiEc.Success
            && source == PreviewSource && settings is { ForceInherit: false } held && held.Enabled == enabled && held.Priority == priority;

    private void ShowStack(int objectIndex, RecipeLayer[] enabled, string? successStatus, bool redraw)
    {
        activeLayers = enabled;
        appearanceVersion++;
        if (redraw)
            TryRedraw(objectIndex);
        Status = successStatus ?? $"{enabled.Length} saved mod layer(s) active.";
    }

    private bool SetPreviewLayer(int objectIndex, RecipeLayer layer, int priority)
    {
        // The empty name disables Penumbra's fallback to another mod with the same display name.
        var result = setTemporaryModSettings.Invoke(objectIndex, layer.ModDirectory, inherit: false, enabled: true, priority,
            layer.Options.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal),
            PreviewSource, PreviewKey, string.Empty);
        if (result is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged)
            return true;
        Status = $"Penumbra rejected {layer.ModName}: {result}.";
        return false;
    }

    private bool RejectPreview()
    {
        var status = Status;
        Status = Cancel() ? status : $"{status} Restoration is not confirmed; retry Cancel.";
        return false;
    }

    public bool Cancel() => ClearPreview(redraw: true);

    private bool ClearPreview(bool redraw, bool replacing = false)
    {
        if (activeCollectionId is not { } collectionId)
            return true;

        try
        {
            var result = removeTemporaryModSettings.Invoke(collectionId, PreviewKey);
            if (result is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged or PenumbraApiEc.CollectionMissing))
            {
                Status = $"Penumbra could not restore the preview: {result}. Retry Cancel before closing.";
                return false;
            }

            var objectIndex = activeObjectIndex;
            activeCollectionId = null;
            activeObjectIndex = null;
            activeLayers = [];
            visibleFiles = null;
            CompanionFiles = null;
            appearanceVersion++;
            if (!replacing)
            {
                RestoreWornLayers(collectionId);
                if (redraw && objectIndex.HasValue)
                    TryRedraw(objectIndex.Value);
            }
            if (redraw && playerRedrawOwed)
                RedrawPlayer();
            Status = "Preview restored. No permanent Penumbra settings were changed.";
            return true;
        }
        catch (Exception exception)
        {
            Status = "Penumbra could not confirm restoration. Retry Cancel before closing.";
            log.Warning("Sorcha could not restore a Penumbra preview ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Emote-test support: rebuilds the actor's model the way every mod preview does.
    public void Redraw(IGameObject target) => TryRedraw((int)target.ObjectIndex);

    private void TryRedraw(int objectIndex)
    {
        try
        {
            redrawObject.Invoke(objectIndex, RedrawType.Redraw);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha changed preview state but Penumbra redraw failed ({ErrorType}).", exception.GetType().Name);
        }
    }
}
