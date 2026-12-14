using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// /sorcha wear <look name>: wears a saved look without opening the studio, so a game macro can switch looks. It wears
// the way Saved looks' Wear does (WearSavedLook), minus the studio. While the studio is open the command is refused:
// wearing would drop the studio's unsaved changes without the question the studio asks first (ConfirmDiscard).
//
// Each look's menu on Saved looks has Copy macro command (named for what it copies, so it does not read as copying the
// look); its tooltip shows the command. /sorcha takeoff is left out of the list to keep it clean. The command holds the
// look's full name rather than its shortest unique start, so a macro keeps working after a look starting the same way is
// saved. A name another look shares wears neither (LookByName), so that item is in the warning color and its tooltip
// says two looks share it. Partner looks have none: they are never worn on the player.
//
// /sorcha test command: a name that fits no look must change nothing; /sorcha takeoff must then leave nothing worn,
// and the look's own name in capitals must wear it again with its mods set and its gear on the character. It needs a
// look worn, and sync pairs see it go and come back, so the harness's all leaves it out.
internal sealed partial class SorchaWindow
{
    // How long Copy macro command reads Copied after a click.
    private static readonly TimeSpan CopiedShown = TimeSpan.FromSeconds(1.5);

    private sealed record WearCommandRow(string Command, bool Ambiguous)
    {
        public string Tooltip { get; } = Ambiguous ? $"{Command}\nTwo looks share this name" : Command;
    }

    // Made again only when the looks list is replaced (RecipeStore.Recipes, or the order shown during a drag or rename),
    // since the page draws every frame and finding an ambiguous name compares every look, partner looks included (the
    // command searches them all).
    private IReadOnlyList<AppearanceRecipe>? wearCommandLooks;
    private Dictionary<string, WearCommandRow> wearCommandRows = new(StringComparer.Ordinal);
    private string copiedCommand = string.Empty;
    private long copiedAt;

    // Each look's command by look id.
    private Dictionary<string, WearCommandRow> WearCommandRowsFor(IReadOnlyList<AppearanceRecipe> looks)
    {
        if (!ReferenceEquals(wearCommandLooks, looks))
        {
            wearCommandLooks = looks;
            wearCommandRows = looks.ToDictionary(look => look.Id,
                look => new WearCommandRow($"/sorcha wear {look.Name}", LookByName.Find(looks, look.Name).Look?.Id != look.Id), StringComparer.Ordinal);
        }
        return wearCommandRows;
    }

    // Copy macro command in a look's menu. It keeps the menu open and reads Copied for a moment, the only sign the
    // clipboard took it. Its tooltips are made once per command (WearCommandRow), since the page draws every frame.
    private void DrawLookCommandItem(WearCommandRow row)
    {
        var copied = copiedCommand == row.Command && Stopwatch.GetElapsedTime(copiedAt) < CopiedShown;
        var tinted = copied || row.Ambiguous;
        if (tinted)
            ImGui.PushStyleColor(ImGuiCol.Text, copied ? Success : Warning);
        // ### keeps one id while the label changes.
        var clicked = ImGui.Selectable(copied ? "Copied###Command" : "Copy macro command###Command", false, ImGuiSelectableFlags.DontClosePopups);
        if (tinted)
            ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(row.Tooltip);
        if (!clicked)
            return;
        ImGui.SetClipboardText(row.Command);
        copiedCommand = row.Command;
        copiedAt = Stopwatch.GetTimestamp();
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
        var message = !succeeded && wear.SharedCollectionRefusal is { Offer: { } own }
            ? $"{wear.Status} Open Sorcha and wear the look from Saved looks to use {own.Name} for your character."
            : wear.Status;
        return (succeeded, message);
    }

    private enum CommandTestStep
    {
        Idle,
        TakingOff,
        WaitingForTakenOff,
        WaitingForWorn,
    }

    private CommandTestStep commandTestStep;
    private ulong commandTestNextFrame;
    private AppearanceRecipe? commandTestLook;
    private int commandTestChanges;

    public void StartWearCommandTest()
    {
        if (!CanStartTest("[Sorcha command]", "command"))
            return;
        if (recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == wear.WornRecipeId) is not { } worn)
        {
            FinishWearCommandTest(false, "Wear a saved look first; the test wears it again by name.");
            return;
        }

        Trace("test.command.start", true, "Taking the worn look off and wearing it again by name, after a name that fits no look.");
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
        commandTestLook = worn;
        commandTestStep = CommandTestStep.TakingOff;
        commandTestNextFrame = 0;
    }

    private void AdvanceCommandTest()
    {
        if (commandTestStep == CommandTestStep.Idle)
            return;
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame < commandTestNextFrame)
            return;

        var look = commandTestLook!;
        switch (commandTestStep)
        {
            case CommandTestStep.TakingOff:
                TakeOffWornRecipe();
                commandTestStep = CommandTestStep.WaitingForTakenOff;
                commandTestNextFrame = frame + WearTestSettleFrames;
                break;

            case CommandTestStep.WaitingForTakenOff:
                if (wear.WornRecipeId is not null || recipeStore.ReadWorn() is not null || preview.WornLayers.Count > 0)
                {
                    FinishWearCommandTest(false, "/sorcha takeoff left the look worn.");
                    return;
                }
                Trace("test.command.takeoff", true, "/sorcha takeoff left nothing worn.");
                commandTestChanges = wear.NativeChanges;
                if (!WearByName($"  {look.Name.ToUpperInvariant()} ").Worn)
                {
                    FinishWearCommandTest(false, "The look's name in capitals did not wear it.");
                    return;
                }
                commandTestStep = CommandTestStep.WaitingForWorn;
                commandTestNextFrame = frame + WearTestSettleFrames;
                break;

            case CommandTestStep.WaitingForWorn:
                // The status text is left out of the trace: it names the look.
                var missing = wear.WornRecipeId != look.Id || wear.NativeChanges == commandTestChanges ? "the look is not worn"
                    : !preview.WornSettingsIntact() ? "its mods are not set"
                    : !glamourer.PlayerWearsGearOf(look.GlamourerState) ? "its gear is not on the character"
                    : null;
                if (missing is not null)
                {
                    FinishWearCommandTest(false, $"After the look's name in capitals, {missing}.");
                    return;
                }
                FinishWearCommandTest(true, "A name that fits no look changed nothing, /sorcha takeoff left nothing worn, and the look's name in capitals wore it again with its mods set and its gear on.");
                break;
        }
    }

    private void FinishWearCommandTest(bool passed, string detail)
    {
        // A failure after the take-off must not leave the player without the look.
        var restored = commandTestLook is not { } look || wear.WornRecipeId == look.Id || wear.Wear(look);
        commandTestLook = null;
        commandTestStep = CommandTestStep.Idle;
        if (!restored)
            detail += " The look could not be worn again; wear it from Saved looks.";
        Trace("test.command.finish", passed, detail);
        chatGui.Print($"[Sorcha command] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
    }
}
