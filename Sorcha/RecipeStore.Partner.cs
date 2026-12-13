namespace Sorcha;

// A target copied for the partner stays a separate recipe even if another copy has the same name.
internal sealed partial class RecipeStore
{
    public AppearanceRecipe SavePartnerLook(string name, string glamourerState, LookFiles partner)
        => WriteRecipe(new AppearanceRecipe(SchemaVersion, Guid.NewGuid().ToString("N"), CleanName(name), glamourerState, [], ButtSize.Default, partner, PartnerOnly: true));

    // Downloads fill in files the visible copy lacked. Keep its appearance, picture, order and any rename since
    // the initial save. Reading by id also prevents a late download from recreating a deleted look.
    public AppearanceRecipe RefreshPartnerLook(string id, IReadOnlyDictionary<string, string> files)
    {
        var recipe = Read<AppearanceRecipe>(RecipePath(id));
        Validate(recipe);
        if (recipe.Id != id || !recipe.PartnerOnly || recipe.Partner is not { } partner)
            throw new InvalidDataException("The saved partner look no longer matches the copy.");
        return WriteRecipe(recipe with { Partner = partner with { Files = new(files, StringComparer.OrdinalIgnoreCase) } });
    }

#if DEBUG
    private void CheckPartnerLooks(string root, string ownId, LookFiles files)
    {
        var copy = SavePartnerLook("Friend", "{}", files);
        if (new RecipeStore(root).Recipes.SingleOrDefault(look => look.Id == copy.Id) is not { PartnerOnly: true, Layers.Length: 0, Partner: not null })
            throw new InvalidOperationException("A partner look did not round-trip.");
        try
        {
            Validate(copy with { Partner = null });
            throw new InvalidOperationException("A partner look without files was accepted.");
        }
        catch (InvalidDataException)
        {
        }

        var other = SavePartnerLook("Friend", "{}", files);
        Rename(copy.Id, "Renamed");
        File.WriteAllBytes(PicturePath(copy.Id), [1]);
        var order = Recipes.Select(look => look.Id).ToArray();
        var updated = new Dictionary<string, string>(files.Files) { ["chara/body.mdl"] = "chara/shared.mdl" };
        RefreshPartnerLook(copy.Id, updated);
        var saved = new RecipeStore(root).Recipes;
        if (!order.SequenceEqual(saved.Select(look => look.Id)) || !File.Exists(PicturePath(copy.Id))
            || saved.Single(look => look.Id == copy.Id) is not { Name: "Renamed", PartnerOnly: true, GlamourerState: "{}", Partner: { Meta: "meta", WithBody: true } refreshed }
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
