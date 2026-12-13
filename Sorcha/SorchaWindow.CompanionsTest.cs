using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace Sorcha;

// /sorcha test companions uses the same picker, card preview and layer removal as the player.
// No search or download. With a suitable local replacement, require file evidence on the child.
internal sealed partial class SorchaWindow
{
    private enum CompanionTestStep { Idle, Open, Mount, Dismount, Minion, Mod, Removed, Restored, Closed }

    private CompanionTestStep companionTest;
    private ulong companionTestDeadline;
    private ulong companionTestAfter;
    private ModChoice? companionTestMod;
    private BrioPreview.ChildSlot? companionTestOriginal;

    public void StartCompanionsTest()
    {
        if (!CanStartTest("[Sorcha companions]", "companions"))
            return;
        companionTest = CompanionTestStep.Open;
        companionTestDeadline = pluginInterface.UiBuilder.FrameCount + LongTestTimeoutFrames;
        companionTestAfter = 0;
        companionTestMod = null;
        Trace("test.companions.start", true, "Opening the studio.");
        Open();
    }

    private void AdvanceCompanionsTest()
    {
        if (companionTest == CompanionTestStep.Idle)
            return;
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame > companionTestDeadline)
        {
            FinishCompanionsTest(false, $"Timed out waiting for {companionTest}.");
            return;
        }
        if (frame < companionTestAfter)
            return;
        switch (companionTest)
        {
            case CompanionTestStep.Open:
                if (!CanEdit || studioSettledFrame == 0 || frame < studioSettledFrame)
                    return;
                companionTestOriginal = brio.CurrentChild;
                ShowPartTab(PartTab.Installed);
                TryGameCompanion(ModCategory.Mounts, 6, CompanionTestStep.Mount);
                break;
            case CompanionTestStep.Mount:
                if (!brio.IsModelDrawn || brio.CompanionIndex is null || brio.ReadLocalActorStance() is not { Mode: CharacterModes.Mounted })
                    return;
                Trace("test.companions.mount", true, "The mount is drawn and the rider is mounted.");
                (selectedSection, selectedCategory) = AppearanceNavigation.Locate(ModCategory.Minions);
                SelectCategory();
                companionTest = CompanionTestStep.Dismount;
                break;
            case CompanionTestStep.Dismount:
                if (!CompanionTestRestored())
                    return;
                Trace("test.companions.dismount", true, "Dismount restored the original companion.");
                TryGameCompanion(ModCategory.Minions, 1, CompanionTestStep.Minion);
                break;
            case CompanionTestStep.Minion:
                if (brio.CompanionIndex is null || !brio.IsActorStanding)
                    return;
                Trace("test.companions.minion", true, "The minion is drawn and the actor returned to idle.");
                companionTestMod = preview.Mods.FirstOrDefault(mod => mod.Companions.Length == 1 && !IsPreviewed(mod));
                if (companionTestMod is not { } mod)
                {
                    Trace("test.companions.fixture", true, "No installed single-target replacement. Checking vanilla redraw only.");
                    preview.Redraw(brio.Actor!);
                    companionTest = CompanionTestStep.Removed;
                }
                else
                {
                    (selectedSection, selectedCategory) = AppearanceNavigation.Locate(mod.Categories);
                    SelectCategory();
                    if (!CurrentPartCards().Mods.Any(card => card.Installed == mod) || !ToggleMod(mod)
                        || brio.ShownCompanion != mod.Companions[0])
                    {
                        FinishCompanionsTest(false, "The installed mod did not select its model.");
                        return;
                    }
                    companionTest = CompanionTestStep.Mod;
                }
                companionTestAfter = frame + VisibleFilesSettleFrames;
                break;
            case CompanionTestStep.Mod:
                if (brio.CompanionIndex is null || preview.NeedsVisibleFiles)
                    return;
                var replacement = companionTestMod!;
                if (preview.CompanionFiles?.GetValueOrDefault(replacement.Directory) is not > 0 || !ToggleMod(replacement))
                {
                    FinishCompanionsTest(false, "The replacement did not supply a visible file or could not be removed.");
                    return;
                }
                Trace("test.companions.mod", true, "An installed replacement supplied visible files and was taken off.");
                companionTest = CompanionTestStep.Removed;
                companionTestAfter = frame + VisibleFilesSettleFrames;
                break;
            case CompanionTestStep.Removed:
                if (brio.CompanionIndex is null || !brio.IsModelDrawn)
                    return;
                (selectedSection, selectedCategory) = AppearanceNavigation.Locate(ModCategory.Hair);
                SelectCategory();
                companionTest = CompanionTestStep.Restored;
                companionTestAfter = frame + StudioTransitionFrames;
                break;
            case CompanionTestStep.Restored:
                if (!CompanionTestRestored())
                    return;
                Trace("test.companions.restore", true, "Leaving Companions restored idle and the original companion.");
                TryGameCompanion(ModCategory.Mounts, 6, CompanionTestStep.Closed);
                if (companionTest == CompanionTestStep.Closed)
                    Close();
                break;
            case CompanionTestStep.Closed:
                if (isOpen || ExitFadeOpacity > 0f)
                    return;
                if (!brio.GposeRestored || brio.ShownCompanion is not null || preview.IsActive)
                    FinishCompanionsTest(false, "Exit left GPose, a preview companion or temporary mod settings active.");
                else
                    FinishCompanionsTest(true, companionTestMod is null
                        ? "Game models and exit only. No mod fixture available." : "Game models, replacement and exit checked.");
                break;
        }
    }

    private bool CompanionTestRestored()
    {
        if (brio.CompanionDrawPending || !brio.IsActorStanding)
            return false;
        if (brio.ShownCompanion is null && brio.CurrentChild == companionTestOriginal)
            return true;
        FinishCompanionsTest(false, $"{companionTest} did not restore the original companion.");
        return false;
    }

    private void TryGameCompanion(ModCategory part, short id, CompanionTestStep step)
    {
        if (CompanionPart != part)
        {
            (selectedSection, selectedCategory) = AppearanceNavigation.Locate(part);
            SelectCategory();
        }
        var choice = preview.Companions.For(part).FirstOrDefault(row => row.Id == id);
        if (choice is null)
        {
            FinishCompanionsTest(false, $"{part} row {id} is missing from the catalog.");
            return;
        }
        PickCompanion(choice);
        if (brio.ShownCompanion != choice || companionFilter != choice)
        {
            FinishCompanionsTest(false, $"{part} row {id}: {FailedActionStatus ?? "The picker did not keep the selection."}");
            return;
        }
        companionTest = step;
        companionTestAfter = pluginInterface.UiBuilder.FrameCount + StudioTransitionFrames;
    }

    private void FinishCompanionsTest(bool passed, string detail)
    {
        if (!passed && isOpen)
        {
            if (RestoreAndStop())
                isOpen = false;
            else
                detail += " Automatic cleanup also failed.";
        }
        companionTest = CompanionTestStep.Idle;
        companionTestMod = null;
        companionTestOriginal = null;
        Trace("test.companions.finish", passed, detail);
        chatGui.Print($"[Sorcha companions] {(passed ? "PASS" : "FAIL")} - {detail}");
    }
}
