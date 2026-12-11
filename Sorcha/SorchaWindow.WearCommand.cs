using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// /sorcha wear <look name>: wears a saved look without opening the studio, so a game macro can switch looks. It wears
// the way Saved looks' Wear does (WearSavedLook), minus the studio. While the studio is open the command is refused:
// wearing would drop the studio's unsaved changes without the question the studio asks first (ConfirmDiscard).
//
// Saved looks gives each look a copy icon beside its rename icon; its tooltip shows the command, which keeps the row to
// one line. /sorcha takeoff is left out of the list to keep it clean. The command holds the look's full name rather than
// its shortest unique start, so a macro keeps working after a look starting the same way is saved. A name another look
// shares wears neither (LookByName), so that icon is in the warning color and its tooltip says to rename one.
//
// /sorcha test command checks it synchronously: a name that fits no look must change nothing, and the worn look's own
// name in capitals must wear it again with its mods still set. It needs a look worn, so the harness's all leaves it out.
internal sealed partial class SorchaWindow
{
    // How long a copy icon shows its check after a click.
    private static readonly TimeSpan CopiedShown = TimeSpan.FromSeconds(1.5);

    private sealed record WearCommandRow(string Command, bool Ambiguous)
    {
        public string Tooltip { get; } = Ambiguous
            ? $"{Command}\n\nAnother look has this name, so the command wears neither. Rename one of them."
            : $"{Command}\n\nCopy it for chat or a game macro: it wears this look while Sorcha is closed.";
    }

    // Made again only when the looks list is replaced (RecipeStore.Recipes, or the order shown during a drag or rename),
    // since the page draws every frame and finding an ambiguous name compares every look.
    private IReadOnlyList<AppearanceRecipe>? wearCommandLooks;
    private WearCommandRow[] wearCommandRows = [];
    private string copiedCommand = string.Empty;
    private long copiedAt;

    // One row per look, in the order shown.
    private WearCommandRow[] WearCommandRowsFor(IReadOnlyList<AppearanceRecipe> looks)
    {
        if (!ReferenceEquals(wearCommandLooks, looks))
        {
            wearCommandLooks = looks;
            wearCommandRows = [.. looks.Select(look => new WearCommandRow($"/sorcha wear {look.Name}", LookByName.Find(looks, look.Name).Look?.Id != look.Id))];
        }
        return wearCommandRows;
    }

    // The copy icon at the cursor, which shows a check for a moment once copied. Its tooltips are made once per command
    // (WearCommandRow), since the page draws every frame.
    private void DrawLookCommand(WearCommandRow row)
    {
        var copied = copiedCommand == row.Command && Stopwatch.GetElapsedTime(copiedAt) < CopiedShown;
        var tooltip = copied ? "Copied" : row.Tooltip;
        if (IconButton(copied ? FontAwesomeIcon.Check : FontAwesomeIcon.Copy, tooltip, copied ? Success : row.Ambiguous ? Warning : null))
        {
            ImGui.SetClipboardText(row.Command);
            copiedCommand = row.Command;
            copiedAt = Stopwatch.GetTimestamp();
        }
    }

    public void WearLookByCommand(string typed)
    {
        var (worn, message) = WearByName(typed);
        chatGui.Print($"[Sorcha] {message}");
        // The look's name stays out of the trace: players often name looks after characters.
        Trace("wear.command", worn, worn ? "Saved look worn by command." : "Wear by command did not wear a look.");
    }

    private (bool Worn, string Message) WearByName(string typed)
    {
        if (isOpen)
            return (false, "Sorcha is open: wear the look from Saved looks, or close Sorcha and try again.");
        var name = LookByName.Clean(typed);
        if (name.Length == 0)
            return (false, "Use /sorcha wear <look name>.");
        var looks = recipeStore.Recipes;
        var (look, candidates) = LookByName.Find(looks, name);
        if (look is null)
        {
            return (false, candidates.Count switch
            {
                0 when looks.Count == 0 => "You have no saved looks yet.",
                0 => $"No saved look is named \"{name}\". Your looks: {string.Join(", ", looks.Select(saved => saved.Name))}.",
                _ when candidates.All(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))
                    => $"{candidates.Count} looks are named \"{name}\". Rename one in Saved looks so the command can tell them apart.",
                _ => $"Several looks start with \"{name}\": {string.Join(", ", candidates.Select(candidate => candidate.Name))}. Type more of the name.",
            });
        }

        var succeeded = ChangeWorn(() => wear.Wear(look));
        // A look refused because the character shares its collection can be fixed with one button, which is in the studio.
        var message = !succeeded && wear.CollectionOffer is { } own
            ? $"{wear.Status} Open Sorcha and wear the look from Saved looks to use {own.Name} for your character."
            : wear.Status;
        return (succeeded, message);
    }

    public void StartWearCommandTest()
    {
        if (!CanStartTest("[Sorcha command]", "command"))
            return;
        if (recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == wear.WornRecipeId) is not { } worn)
        {
            FinishWearCommandTest(false, "Wear a saved look first; the test wears it again by name.");
            return;
        }

        Trace("test.command.start", true, "Wearing the worn look again by name, after a name that fits no look.");
        var changes = wear.NativeChanges;
        var (unknownWorn, unknownMessage) = WearByName($"no such look {Guid.NewGuid():N}");
        if (unknownWorn || wear.WornRecipeId != worn.Id || wear.NativeChanges != changes || !unknownMessage.StartsWith("No saved look", StringComparison.Ordinal))
        {
            FinishWearCommandTest(false, "A name that fits no look changed the worn look or did not say no look has that name.");
            return;
        }
        if (LookByName.Find(recipeStore.Recipes, worn.Name).Look?.Id != worn.Id)
        {
            FinishWearCommandTest(false, "Another saved look has the worn look's name, so the command cannot find it; rename one and run the test again.");
            return;
        }
        var (rewore, _) = WearByName($"  {worn.Name.ToUpperInvariant()} ");
        if (!rewore || wear.WornRecipeId != worn.Id || wear.NativeChanges == changes || !preview.WornSettingsIntact())
        {
            FinishWearCommandTest(false, "The worn look's name in capitals did not wear that look again with its mods set.");
            return;
        }
        FinishWearCommandTest(true, "A name that fits no look changed nothing, and the worn look's name in capitals wore it again with its mods set.");
    }

    private void FinishWearCommandTest(bool passed, string detail)
    {
        Trace("test.command.finish", passed, detail);
        chatGui.Print($"[Sorcha command] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
    }
}
