using System.Text.Json;

namespace Sorcha;

// The studio's unsaved look (SorchaWindow.Draft.cs), one file beside the saved looks so a look in progress outlives a
// game crash or a plugin reload. EditedLookId is the worn look the studio was editing, or null for a new look.
internal sealed record LookDraft(string GlamourerState, RecipeLayer[] Layers, int ButtPercent, string? EditedLookId);

internal sealed partial class RecipeStore
{
    public void SaveDraft(LookDraft draft)
    {
        ValidateDraft(draft);
        WriteAtomic(draftPath, draft);
    }

    // Null when there is none. An unreadable draft is deleted, since nothing else could use it.
    public LookDraft? ReadDraft()
    {
        if (!File.Exists(draftPath))
            return null;
        try
        {
            var draft = Read<LookDraft>(draftPath);
            ValidateDraft(draft);
            return draft;
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException)
        {
            DeleteIfExists(draftPath);
            return null;
        }
    }

    public void DeleteDraft() => DeleteIfExists(draftPath);

    // A draft holds what a look holds, so it is checked as one.
    private static void ValidateDraft(LookDraft draft)
    {
        if (draft.Layers is null)
            throw new InvalidDataException("The unsaved look has no layer list.");
        Validate(new AppearanceRecipe(SchemaVersion, draft.EditedLookId ?? Guid.Empty.ToString("N"), "Unsaved look",
            draft.GlamourerState, draft.Layers, draft.ButtPercent));
    }

#if DEBUG
    private static void CheckDraft(string root)
    {
        var store = new RecipeStore(root);
        if (store.ReadDraft() is not null)
            throw new InvalidOperationException("A store without a draft read one.");
        var editedId = Guid.NewGuid().ToString("N");
        var layer = new RecipeLayer("fixture", "Fixture", true, new Dictionary<string, string[]> { ["Color"] = ["Red"] });
        store.SaveDraft(new LookDraft("{\"Customize\":{}}", [layer], 120, editedId));
        if (new RecipeStore(root).ReadDraft() is not { ButtPercent: 120, GlamourerState: "{\"Customize\":{}}" } draft || draft.EditedLookId != editedId
            || draft.Layers.Single().Options["Color"].Single() != "Red" || store.Recipes.Count != new RecipeStore(root).Recipes.Count)
            throw new InvalidOperationException("The unsaved look did not round-trip, or it was read as a saved look.");
        store.SaveDraft(new LookDraft("{}", [], ButtSize.Default, null));
        if (store.ReadDraft() is not { EditedLookId: null, Layers.Length: 0 })
            throw new InvalidOperationException("A new look's draft did not replace the edited look's.");

        try
        {
            store.SaveDraft(new LookDraft("{}", [], ButtSize.Default, "not-a-look"));
            throw new InvalidOperationException("A draft naming an invalid look was saved.");
        }
        catch (InvalidDataException)
        {
        }
        foreach (var unreadable in new[] { "{\"glamourerState\":\"{}\",\"buttPercent\":100}", "not json" })
        {
            File.WriteAllText(store.draftPath, unreadable);
            if (store.ReadDraft() is not null || File.Exists(store.draftPath))
                throw new InvalidOperationException("An unreadable draft was read or kept.");
        }

        store.SaveDraft(new LookDraft("{}", [], ButtSize.Default, null));
        store.DeleteDraft();
        store.DeleteDraft();
        if (store.ReadDraft() is not null)
            throw new InvalidOperationException("The unsaved look was not deleted.");
    }
#endif
}
