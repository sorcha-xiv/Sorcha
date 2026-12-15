namespace Sorcha;

// A target copied for the partner stays a separate recipe even if another copy has the same name.
internal sealed partial class RecipeStore
{
    public AppearanceRecipe SavePartnerLook(string name, string glamourerState, LookFiles partner, SavedShare? share)
        => WriteRecipe(new AppearanceRecipe(SchemaVersion, Guid.NewGuid().ToString("N"), CleanName(name), glamourerState, [], ButtSize.Default, partner, PartnerOnly: true, share));

    // Downloads fill in files the visible copy lacked. Keep its appearance, picture, order, share and any rename since
    // the initial save. Reading by id also prevents a late download from recreating a deleted look.
    public AppearanceRecipe RefreshPartnerLook(string id, IReadOnlyDictionary<string, string> files)
    {
        var recipe = Read<AppearanceRecipe>(RecipePath(id));
        Validate(recipe);
        if (recipe.Id != id || !recipe.PartnerOnly || recipe.Partner is not { } partner)
            throw new InvalidDataException("The saved partner look no longer matches the copy.");
        return WriteRecipe(recipe with { Partner = partner with { Files = new(files, StringComparer.OrdinalIgnoreCase) } });
    }

    // A newer copy of the same character over a saved partner look: its appearance, files and share, keeping the look's
    // name, picture and place in the list. A copy whose share could not be read keeps the look's saved share, which then
    // fills in around the new copy's files.
    public AppearanceRecipe ReplacePartnerLook(string id, string glamourerState, LookFiles partner, SavedShare? share)
    {
        var recipe = Read<AppearanceRecipe>(RecipePath(id));
        Validate(recipe);
        if (recipe.Id != id || !recipe.PartnerOnly)
            throw new InvalidDataException("The saved partner look no longer matches the copy.");
        var kept = share ?? (recipe.Share is { } saved ? saved with { CopyPaths = [.. partner.Files.Keys] } : null);
        return WriteRecipe(recipe with { GlamourerState = glamourerState, Partner = partner, Share = kept });
    }

#if DEBUG
    private void CheckPartnerLooks(string root, string ownId, LookFiles files)
    {
        var share = new SavedShare(new SharedLook(SharedLook.CurrentVersion,
            [new SharedMod("Shared", "https://www.xivmodarchive.com/modid/1", new() { ["Color"] = ["Red"] }, 7)]), [.. files.Files.Keys]);
        var copy = SavePartnerLook("Friend", "{}", files, share);
        if (new RecipeStore(root).Recipes.SingleOrDefault(look => look.Id == copy.Id) is not { PartnerOnly: true, Layers.Length: 0, Partner: not null, Share: { } kept }
            || kept.CopyPaths.Single() != files.Files.Keys.Single()
            || kept.Look.Mods is not [{ Name: "Shared", Website: "https://www.xivmodarchive.com/modid/1", Priority: 7 } mod] || mod.Options["Color"] is not ["Red"])
            throw new InvalidOperationException("A partner look and its share did not round-trip.");
        var nameless = share with { Look = new SharedLook(SharedLook.CurrentVersion, [new SharedMod(string.Empty, string.Empty, [])]) };
        foreach (var invalid in new[] { copy with { PartnerOnly = false, Partner = null, Layers = [] }, copy with { Share = nameless }, copy with { Share = share with { CopyPaths = [string.Empty] } } })
        {
            try
            {
                Validate(invalid);
                throw new InvalidOperationException("A share on a player's look, a nameless shared mod or an empty copy path was accepted.");
            }
            catch (InvalidDataException)
            {
            }
        }
        try
        {
            Validate(copy with { Partner = null });
            throw new InvalidOperationException("A partner look without files was accepted.");
        }
        catch (InvalidDataException)
        {
        }

        var other = SavePartnerLook("Friend", "{}", files, null);
        Rename(copy.Id, "Renamed");
        File.WriteAllBytes(PicturePath(copy.Id), [1]);
        var order = Recipes.Select(look => look.Id).ToArray();
        var updated = new Dictionary<string, string>(files.Files) { ["chara/body.mdl"] = "chara/shared.mdl" };
        RefreshPartnerLook(copy.Id, updated);
        var saved = new RecipeStore(root).Recipes;
        if (!order.SequenceEqual(saved.Select(look => look.Id)) || !File.Exists(PicturePath(copy.Id))
            || saved.Single(look => look.Id == copy.Id) is not { Name: "Renamed", PartnerOnly: true, GlamourerState: "{}", Partner: { Meta: "meta", WithBody: true } refreshed, Share: not null }
            || refreshed.Files.Count != 2 || refreshed.Files["chara/body.mdl"] != "chara/shared.mdl"
            || saved.Single(look => look.Id == other.Id).Partner?.Files.Count != 1)
            throw new InvalidOperationException("Only the original partner copy's files should change after downloads.");
        try
        {
            RefreshPartnerLook(ownId, updated);
            throw new InvalidOperationException("A shared download changed a player's own look.");
        }
        catch (InvalidDataException)
        {
        }
        try
        {
            CompleteLookFiles(copy.Id, files);
            throw new InvalidOperationException("Completing a worn look's files changed a partner look.");
        }
        catch (InvalidDataException)
        {
        }
        var newer = new LookFiles(new Dictionary<string, string> { ["chara/new.mdl"] = "chara/newer.mdl" }, "newer meta");
        ReplacePartnerLook(copy.Id, "{\"newer\":1}", newer, null);
        var replaced = new RecipeStore(root).Recipes;
        var update = replaced.Single(look => look.Id == copy.Id);
        if (!order.SequenceEqual(replaced.Select(look => look.Id)) || !File.Exists(PicturePath(copy.Id))
            || update is not { Name: "Renamed", PartnerOnly: true, GlamourerState: "{\"newer\":1}" }
            || update.Partner is not { Meta: "newer meta", Files.Count: 1 }
            || update.Share is not { CopyPaths: ["chara/new.mdl"] } keptShare || keptShare.Look.Mods.Single().Name != "Shared")
            throw new InvalidOperationException("Updating a partner look replaces its appearance and files under its id, name, picture and place, and keeps its share for a copy without one.");
        try
        {
            ReplacePartnerLook(ownId, "{}", newer, null);
            throw new InvalidOperationException("A partner look update replaced a player's own look.");
        }
        catch (InvalidDataException)
        {
        }
        Delete(copy.Id);
        Delete(other.Id);
        try
        {
            RefreshPartnerLook(copy.Id, updated);
            throw new InvalidOperationException("A shared download recreated a deleted partner look.");
        }
        catch (FileNotFoundException)
        {
        }
    }
#endif
}
