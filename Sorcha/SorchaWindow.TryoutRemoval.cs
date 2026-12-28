using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Removing a tried mod the player no longer wants: "Remove from Penumbra" under the mod's detail, then a second click
// to confirm, deletes it and its files through Penumbra's DeleteMod. Sorcha deletes only a mod it installed itself,
// so the button exists only for mods in the TryoutLedger, and the delete also requires that the mod is
// still in the "Sorcha tryouts" folder (a mod the player moved out is one they chose to keep), checked on the first
// click and again right before deleting. The confirmation swaps the button for Delete and Keep it in place, so nothing
// below moves; Delete's tooltip counts the saved looks that use the mod. The delete takes it
// out of them (the worn look included), so none is left degraded. A mod deleted in Penumbra itself leaves the looks
// as saved and shows as missing there, since a reinstall would bring it back.
internal sealed partial class SorchaWindow
{
    private readonly TryoutLedger tryoutLedger;
    // The mod directory whose Remove button was clicked once; the next click on its confirmation deletes it.
    private string removeArmedDirectory = string.Empty;
    // Why the last Remove click was refused, shown under the button: the inspector's status line sits in the other
    // panel, where the refusal would go unseen.
    private (string Directory, string Message)? removeRefused;
    // Site pictures for tryouts recorded without one (before the ledger kept pictures), found while their site cards
    // were drawn (NoteTryoutPicture); AdvanceTryoutLedger writes them, since the draw loop does no file work.
    private readonly Dictionary<string, string> pendingTryoutPictures = new(StringComparer.OrdinalIgnoreCase);

    // Runs every frame, studio open or not, so the ledger follows deletions and renames made in Penumbra.
    private void AdvanceTryoutLedger()
    {
        while (preview.TakeMovedDirectory(out var from, out var to))
        {
            settings.MoveMod(from, to);
            // Another mod can arrive under a deleted fit's directory, as the same fit made again does.
            fitStamps.Remove(from);
            fitsShowingSkin.Remove(from);
            if (!(to is null ? tryoutLedger.Forget(from) : tryoutLedger.Rename(from, to)))
                log.Warning("Sorcha could not update its record of installed tryouts: {Problem}", tryoutLedger.Problem);
        }
        foreach (var (directory, picture) in pendingTryoutPictures)
        {
            if (!tryoutLedger.SetPicture(directory, picture))
                log.Warning("Sorcha could not update its record of installed tryouts: {Problem}", tryoutLedger.Problem);
        }
        pendingTryoutPictures.Clear();
    }

    // Called when a tryout's mod arrives, before anything else touches it, with the picture its site card showed.
    private void RecordTryout(ModChoice mod, string? picture)
    {
        if (!tryoutLedger.Add(mod.Directory, picture))
            log.Warning("Sorcha could not record an installed tryout, so it cannot remove it later: {Problem}", tryoutLedger.Problem);
    }

    // From a site card's draw: the card's picture for its installed tryout when the ledger has none yet.
    private void NoteTryoutPicture(ModChoice installed, string? picture)
    {
        if (picture is not null && tryoutLedger.Contains(installed.Directory) && tryoutLedger.Picture(installed.Directory) is null)
            pendingTryoutPictures[installed.Directory] = picture;
    }

    // An installed mod's card picture: the site picture of a tryout, else the package's own, else the thumbnail of the
    // XIV Mod Archive mod it came from when Sorcha read that mod's page (XmaSearch.InstalledFrom), fetched like an XMA
    // card's when first shown. A mod being updated leaves the ledger until its update arrives, so its card keeps the
    // picture it had.
    private string? InstalledPicture(ModChoice mod)
        => tryoutLedger.Picture(mod.Directory) ?? (IsUpdating(mod) ? tryout!.Entry.ThumbnailPath : null) ?? mod.ThumbnailPath
            ?? (xmaSearch.InstalledFrom(mod.XmaId, mod.Name) is { } source ? online.Picture(source) : null);

    // True while that XMA thumbnail is on its way, so the card shows the loading spinner rather than its part's icon.
    private bool InstalledPictureComing(ModChoice mod)
        => tryoutLedger.Picture(mod.Directory) is null && mod.ThumbnailPath is null
            && xmaSearch.InstalledFrom(mod.XmaId, mod.Name) is { } source && online.PictureComing(source);

    private void DrawTryoutRemoval(ModChoice mod)
    {
        if (!tryoutLedger.Contains(mod.Directory))
            return;
        ImGui.Spacing();
        ImGui.BeginDisabled(!CanEdit);
        if (!IsSelectedMod(removeArmedDirectory, mod.Directory))
        {
            if (SecondaryButton("Remove from Penumbra##RemoveTryout", ButtonHeight.Row))
                ArmTryoutRemoval(mod);
            ImGui.EndDisabled();
            if (removeRefused is { } refused && IsSelectedMod(refused.Directory, mod.Directory))
                WrappedText(Warning, refused.Message);
            return;
        }

        // Short labels: the two share one row of the details panel, where "Delete from Penumbra" was cut off.
        if (SecondaryButton("Delete##RemoveTryout", ButtonHeight.Row, ShareWidth(0.5f)))
        {
            var directory = mod.Directory;
            requestedAction = () => RemoveTryout(directory);
        }
        if (ImGui.IsItemHovered())
        {
            var uses = RecipesUsing(mod).Count;
            ImGui.SetTooltip(uses == 0 ? "Delete from Penumbra"
                : $"Delete from Penumbra and {(uses == 1 ? "1 saved look" : $"{uses} saved looks")}");
        }
        ImGui.SameLine();
        if (SecondaryButton("Keep it##RemoveTryout", ButtonHeight.Row))
            removeArmedDirectory = string.Empty;
        ImGui.EndDisabled();
    }

    // The first click: shows the confirmation, or says why the mod cannot be removed.
    private bool ArmTryoutRemoval(ModChoice mod)
    {
        removeArmedDirectory = string.Empty;
        removeRefused = null;
        if (TryoutRemovalBlocker(mod) is { } blocker)
        {
            removeRefused = (mod.Directory, blocker.Message);
            Trace("tryout.remove", false, $"Refused: {blocker.Reason}.");
            return false;
        }
        removeArmedDirectory = mod.Directory;
        return true;
    }

    // The confirmed click, run from Update: takes the mod out of the preview if it is there, then deletes it.
    private bool RemoveTryout(string directory)
    {
        removeArmedDirectory = string.Empty;
        if (FindInstalled(directory) is not { } mod)
        {
            SetAction("That mod is no longer installed.", false);
            return false;
        }
        if (TryoutRemovalBlocker(mod) is { } blocker)
        {
            SetAction(blocker.Message, false);
            Trace("tryout.remove", false, $"Refused: {blocker.Reason}.");
            return false;
        }
        // A temporary setting on a deleted mod could not be cleaned up at Exit, so the preview lets go of it first.
        if (IsPreviewed(mod) && !RemoveMod(mod.Directory))
            return false;
        if (!preview.RemoveFromLibrary(mod))
        {
            SetAction($"Penumbra did not delete {mod.Name}. Check that Penumbra is running.", false);
            Trace("tryout.remove", false, "Penumbra refused DeleteMod.");
            return false;
        }

        // Penumbra's ModDeleted event forgets it too; doing it here keeps the button from showing meanwhile.
        if (!tryoutLedger.Forget(mod.Directory))
            log.Warning("Sorcha could not update its record of installed tryouts: {Problem}", tryoutLedger.Problem);
        if (IsSelectedMod(selectedModDirectory, mod.Directory))
            ClearSelectedMod();
        preview.ForgetWornMod(mod.Directory);
        try
        {
            recipeStore.RemoveMod(mod.Directory);
        }
        catch (Exception exception)
        {
            SetAction($"{mod.Name} was deleted from Penumbra, but Sorcha could not take it out of your saved looks.", false);
            log.Warning("Sorcha could not take a deleted tryout out of the saved looks ({ErrorType}).", exception.GetType().Name);
            return false;
        }
        SetAction($"{mod.Name} was deleted from Penumbra.", true);
        Trace("tryout.remove", true, "A tryout was deleted from Penumbra.");
        return true;
    }

    // Why Sorcha may not delete the mod now, or null: Reason goes to the sanitized trace, Message to the player.
    private (string Reason, string Message)? TryoutRemovalBlocker(ModChoice mod)
    {
        if (!tryoutLedger.Contains(mod.Directory))
            return ("not installed by Sorcha", $"Sorcha did not install {mod.Name}, so only Penumbra can delete it.");
        if (preview.LibraryPath(mod) is not { } place || !place.StartsWith(TryoutFolder + "/", StringComparison.Ordinal))
            return ("outside the tryouts folder", $"{mod.Name} is no longer in Penumbra's \"{TryoutFolder}\" folder, so Sorcha keeps it. Delete it in Penumbra if you want it gone.");
        return null;
    }

    private IReadOnlyList<AppearanceRecipe> RecipesUsing(ModChoice mod)
        => recipeStore.Recipes.Where(recipe => recipe.Layers.Any(layer => IsSelectedMod(layer.ModDirectory, mod.Directory))).ToArray();
}
