using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Removing a tried mod the player no longer wants: "Remove from Penumbra" under the mod's detail, then a second click
// to confirm, deletes it and its files through Penumbra's DeleteMod. Sorcha deletes only a mod it installed itself,
// so the button exists only for mods in the TryoutLedger, and the delete also requires that the mod is
// still in the "Sorcha tryouts" folder (a mod the player moved out is one they chose to keep) and not part of the
// worn recipe. Both are checked on the first click and again right before deleting. Saved recipes that use the mod
// are named in the confirmation; they then show it as missing (degraded), as for any mod deleted in Penumbra.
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

    // An installed mod's card picture: the site picture of a tryout, else the package's own.
    private string? InstalledPicture(ModChoice mod)
        => tryoutLedger.Picture(mod.Directory) ?? mod.ThumbnailPath;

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

        var uses = RecipesUsing(mod).Count;
        WrappedText(Warning, uses == 0
            ? "Delete this mod and its files from Penumbra?"
            : $"Delete this mod and its files from Penumbra? {uses} saved look{(uses == 1 ? " uses" : "s use")} it and will show it as missing.");
        // Short labels: the two share one row of the details panel, where "Delete from Penumbra" was cut off.
        if (SecondaryButton("Delete##RemoveTryout", ButtonHeight.Row, ShareWidth(0.5f)))
        {
            var directory = mod.Directory;
            requestedAction = () => RemoveTryout(directory);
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
        // The worn look on the character keeps the mod until the studio's changes are saved to it, even once the mod is
        // taken off here.
        if (wear.WornRecipeId is { } worn && RecipesUsing(mod).FirstOrDefault(recipe => recipe.Id == worn) is { } look)
            return ("used by the worn recipe", IsPreviewed(mod)
                ? $"{look.Name}, the look you're wearing, uses {mod.Name}. Take it off here and press Save to {look.Name}, then you can delete it."
                : $"You took {mod.Name} off here, but {look.Name} is still saved with it. Press Save to {look.Name} first, then you can delete it.");
        return null;
    }

    private IReadOnlyList<AppearanceRecipe> RecipesUsing(ModChoice mod)
        => recipeStore.Recipes.Where(recipe => recipe.Layers.Any(layer => IsSelectedMod(layer.ModDirectory, mod.Directory))).ToArray();
}
