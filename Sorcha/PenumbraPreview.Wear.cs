using Penumbra.Api.Enums;

namespace Sorcha;

// The worn recipe's mods: temporary settings on the player's own collection under WornKey, just below the studio's
// preview priorities, so a studio preview always shows on top. Temporary settings change nothing in Penumbra's saved
// configuration and vanish when the game closes; RecipeWear wears the recipe again at the next login.
// Penumbra enforces locks only for positive keys, so a studio preview of a worn mod simply replaces that mod's worn
// setting under PreviewKey. The studio edits the worn look: its stack starts as the worn layers (ActiveLayers), and a
// worn mod it takes off is turned off under PreviewKey (ApplyLayers); Cancel gives every worn setting back
// (RestoreWornLayers). Penumbra clears a mod's temporary settings whenever the mod is reloaded or its options change,
// so worn settings that vanish that way are set again (KeepWornSettings).
internal sealed partial class PenumbraPreview
{
    private const int WornKey = PreviewKey - 1;
    private const string WornSource = "Sorcha (worn recipe)";
    // Below every layer the studio can set.
    private const int WornTopPriority = TopLayerPriority - MaxLayers;
    private const int PlayerObjectIndex = 0;
    private static readonly TimeSpan WornSettingsCheckInterval = TimeSpan.FromSeconds(2);

    private Guid? wornCollectionId;
    // A wear the studio's actor already showed (Keep this look) skipped the player's redraw: in GPose Penumbra redraws the
    // GPose actor in the player's place, which would blink a look that does not change. Cancel redraws the player once
    // the studio's preview is redrawn anyway (at the latest Exit, behind its black screen); without a preview the worn
    // settings were the actor's already, so the player shows them too.
    private bool playerRedrawOwed;
    private DateTime nextWornSettingsCheck;
    private IReadOnlyList<RecipeLayer> wornLayers = [];
    // The requirements the worn layers were last ordered by (KeepWornRecolorsOverBases).
    private IReadOnlyDictionary<string, string[]>? wornOrderedBy;

    public IReadOnlyList<RecipeLayer> WornLayers => wornLayers;

    // True when every worn layer still holds its worn setting in Penumbra (the wear test checks the studio gave
    // back the settings its previews replaced).
    public bool WornSettingsIntact() => wornCollectionId is { } collectionId && IsAlreadyWorn(collectionId, wornLayers);

    // The collection that dresses only the player's character, or null (Status says why). The shared Base collection,
    // or a collection assigned by race or gender, also dresses other players and NPCs, so wearing is refused there,
    // with a way out (PenumbraPreview.Collections.cs).
    public Guid? PlayerCollection()
    {
        SharedCollectionRefusal = null;
        try
        {
            if (!HasSupportedApi())
            {
                Status = ApiUnsupported;
                return null;
            }
            var (valid, individual, collection) = getCollectionForObject.Invoke(PlayerObjectIndex);
            if (!valid || collection.Id == Guid.Empty)
            {
                Status = "Penumbra could not identify your character's collection. Log in, then try again.";
                return null;
            }
            var yourself = getCollection.Invoke(ApiCollectionType.Yourself)?.Id;
            var shared = getCollection.Invoke(ApiCollectionType.Default)?.Id;
            if (collection.Id == shared || (!individual && collection.Id != yourself))
            {
                RefuseSharedCollection();
                return null;
            }
            return collection.Id;
        }
        catch (Exception exception)
        {
            Status = "Penumbra is unavailable. Confirm that it is installed and enabled.";
            log.Warning("Sorcha could not read the player's Penumbra collection ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    // Wears the layers on the collection and redraws the player, or owes that redraw when the studio's actor already shows
    // them (shownOnActor, playerRedrawOwed). When Penumbra already holds exactly these worn settings (Sorcha was reloaded,
    // the game was not), nothing is touched, so a reload never flickers the character.
    // No base ranks above a recolor of it, whatever order the look was saved in (AppearancePlan.RecolorsOverBases).
    public bool Wear(Guid collectionId, IReadOnlyList<RecipeLayer> layers, bool shownOnActor = false)
    {
        wornOrderedBy = Requirements;
        var enabled = AppearancePlan.RecolorsOverBases(layers.Where(layer => layer.Enabled).ToArray(), wornOrderedBy);
        if (enabled.Length > 64)
        {
            Status = "A worn look supports up to 64 mods.";
            return false;
        }
        if (wornCollectionId is null && IsAlreadyWorn(collectionId, enabled))
        {
            wornCollectionId = collectionId;
            wornLayers = enabled;
            return true;
        }

        try
        {
            if (!TakeOffWornLayers())
                return false;
            // A worn setting from an earlier session that Sorcha no longer tracks (it was reloaded) goes too.
            removeTemporaryModSettings.Invoke(collectionId, WornKey);
            wornCollectionId = collectionId;
            wornLayers = enabled;
            for (var index = 0; index < enabled.Length; index++)
            {
                if (activeCollectionId == collectionId && activeLayers.Any(layer => SameMod(layer, enabled[index])))
                    continue;
                if (!SetWornLayer(index))
                {
                    var status = Status;
                    TakeOffWornLayers();
                    Status = status;
                    return false;
                }
            }
            if (shownOnActor)
                playerRedrawOwed = true;
            else
                RedrawPlayer();
            return true;
        }
        catch (Exception exception)
        {
            TakeOffWornLayers();
            Status = "Penumbra could not wear the look's mods.";
            log.Warning("Sorcha could not wear recipe layers ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Called every frame. Recolors are found by the refresh's background pass, which finishes after a login's re-wear,
    // so once they are published the worn layers are worn again in their order when it differs.
    public void KeepWornRecolorsOverBases()
    {
        var found = Requirements;
        if (ReferenceEquals(found, wornOrderedBy) || wornCollectionId is not { } collectionId)
            return;
        wornOrderedBy = found;
        if (wornLayers.Count < 2 || AppearancePlan.RecolorsOverBases(wornLayers, found).SequenceEqual(wornLayers))
            return;
        if (!Wear(collectionId, wornLayers))
            log.Warning("Sorcha could not wear the worn look's mods again with its recolors over their bases.");
    }

    // Called every frame. Another tool adding a size to a worn mod, or an edit or reload in Penumbra's window, clears that
    // mod's temporary settings, and Penumbra announces only the reload, so every few seconds a worn layer with no setting
    // left is worn again. While the studio edits this collection it owns the worn settings and gives them back itself.
    public void KeepWornSettings()
    {
        if (wornCollectionId is not { } collectionId || wornLayers.Count == 0 || activeCollectionId == collectionId
            || DateTime.UtcNow < nextWornSettingsCheck)
            return;
        nextWornSettingsCheck = DateTime.UtcNow + WornSettingsCheckInterval;
        var status = Status;
        try
        {
            var restored = 0;
            for (var index = 0; index < wornLayers.Count; index++)
            {
                var result = queryCollectionModSettings.Invoke(collectionId, wornLayers[index].ModDirectory, out var settings, out _, WornKey);
                // ModMissing (deleted) or a setting held by someone else is not Sorcha's to replace.
                if (result != PenumbraApiEc.Success || settings is not null)
                    continue;
                if (SetWornLayer(index))
                    restored++;
                else
                    log.Debug("Sorcha could not wear a worn mod again after Penumbra cleared its settings.");
            }
            if (restored > 0)
            {
                log.Information("Wore {Count} mod(s) of the worn look again after Penumbra cleared their settings.", restored);
                TryRedraw(PlayerObjectIndex);
            }
        }
        catch (Exception exception)
        {
            log.Debug("Sorcha could not check the worn mods' settings ({ErrorType}).", exception.GetType().Name);
        }
        // A failed retry every few seconds must not replace a status the player is reading.
        Status = status;
    }

    public bool TakeOff()
    {
        var hadLayers = wornLayers.Count > 0;
        if (!TakeOffWornLayers())
            return false;
        if (hadLayers)
            RedrawPlayer();
        return true;
    }

    // Takes the worn layers off a collection that does not dress the character logged in now. That character shows none
    // of them, so nothing is redrawn; a failure keeps them tracked.
    public void LeaveOtherCollection()
    {
        if (wornCollectionId is not { } worn)
            return;
        try
        {
            if (HasSupportedApi() && getCollectionForObject.Invoke(PlayerObjectIndex) is (true, _, var collection)
                && collection.Id != Guid.Empty && collection.Id != worn)
                TakeOffWornLayers();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the player's Penumbra collection ({ErrorType}).", exception.GetType().Name);
        }
    }

    private void RedrawPlayer()
    {
        playerRedrawOwed = false;
        TryRedraw(PlayerObjectIndex);
    }

    // A worn mod Sorcha deleted from Penumbra (SorchaWindow.RemoveTryout): its settings went with it, so the worn stack
    // drops it too. Otherwise giving worn settings back, or wearing them again in a new order, would fail on it, and the
    // studio would count its absence as a change to the worn look.
    public void ForgetWornMod(string directory)
        => wornLayers = wornLayers.Where(layer => !layer.ModDirectory.Equals(directory, StringComparison.OrdinalIgnoreCase)).ToArray();

    // A worn mod made again under its folder (an outdated fit, SorchaWindow.BodyFitRenew.cs): the worn look still holds
    // it, so nothing changes to save, but the player keeps drawing the old files until redrawn, which Cancel then does.
    public void OweRedrawForReplacedMod(string directory)
    {
        if (wornLayers.Any(layer => layer.ModDirectory.Equals(directory, StringComparison.OrdinalIgnoreCase)))
            playerRedrawOwed = true;
    }

    // Loaded files on the player's character from each worn layer, or null if Penumbra cannot say.
    public int[]? WornFilesOnPlayer() => CountLayerFiles(PlayerObjectIndex, wornLayers);

    // Loaded files on the player's character from the given layers, worn or not (the wear test's take-off check).
    public int[]? FilesOnPlayer(IReadOnlyList<RecipeLayer> layers) => CountLayerFiles(PlayerObjectIndex, layers);

    private bool TakeOffWornLayers()
    {
        if (wornCollectionId is not { } collectionId)
            return true;
        try
        {
            // Only worn settings go; a studio preview that replaced a worn mod keeps it until the studio cancels.
            var result = removeTemporaryModSettings.Invoke(collectionId, WornKey);
            if (result is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged or PenumbraApiEc.CollectionMissing))
            {
                Status = $"Penumbra could not take off the worn mods: {result}.";
                return false;
            }
            wornCollectionId = null;
            wornLayers = [];
            return true;
        }
        catch (Exception exception)
        {
            Status = "Penumbra could not confirm that the worn mods were taken off.";
            log.Warning("Sorcha could not take off worn layers ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // After the studio removed its settings from a collection, gives back the worn settings it replaced or turned off.
    private void RestoreWornLayers(Guid collectionId)
    {
        if (wornCollectionId != collectionId)
            return;
        for (var index = 0; index < wornLayers.Count; index++)
            if (!SetWornLayer(index))
                log.Warning("Sorcha could not give a worn mod back after a studio preview.");
    }

    // A worn mod the studio's stack took off: turned off under PreviewKey, so Cancel's removal of that key gives it back.
    // One deleted from Penumbra is off already.
    private bool TurnOffWornLayer(int objectIndex, RecipeLayer layer)
    {
        var result = setTemporaryModSettings.Invoke(objectIndex, layer.ModDirectory, inherit: false, enabled: false, priority: 0,
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal), PreviewSource, PreviewKey, string.Empty);
        if (result is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged or PenumbraApiEc.ModMissing)
            return true;
        Status = $"Penumbra could not take off {layer.ModName}: {result}.";
        return false;
    }

    private bool SetWornLayer(int index)
    {
        var layer = wornLayers[index];
        var result = setCollectionModSettings.Invoke(
            wornCollectionId!.Value,
            layer.ModDirectory,
            inherit: false,
            enabled: true,
            priority: WornTopPriority - index,
            layer.Options.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal),
            WornSource,
            WornKey,
            string.Empty);
        if (result is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged)
            return true;
        Status = $"Penumbra rejected worn {layer.ModName}: {result}.";
        return false;
    }

    private bool IsAlreadyWorn(Guid collectionId, IReadOnlyList<RecipeLayer> layers)
    {
        if (layers.Count == 0)
            return false;
        try
        {
            for (var index = 0; index < layers.Count; index++)
            {
                var result = queryCollectionModSettings.Invoke(collectionId, layers[index].ModDirectory, out var settings, out var source, WornKey);
                if (result != PenumbraApiEc.Success || source != WornSource
                    || settings is not { Enabled: true, ForceInherit: false } current || current.Priority != WornTopPriority - index)
                    return false;
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SameMod(RecipeLayer first, RecipeLayer second)
        => first.ModDirectory.Equals(second.ModDirectory, StringComparison.OrdinalIgnoreCase);
}
