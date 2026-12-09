using System.Diagnostics;
using Glamourer.Api.Enums;

namespace Sorcha;

// /sorcha test outfit: on a part that hides the outfit (Tattoos), an item put on a hidden slot shows, and putting the
// look's own gear back hides that slot again (GlamourerPreview.Rebare) rather than showing that one piece while the
// rest stays hidden. Taking off or deleting a previewed mod whose gear went on a hidden slot does that put-back
// (SorchaWindow.PreviewSwitches.cs). The test reads the actor's gear from Glamourer, not from Sorcha's record. Exit
// puts everything back.
internal sealed partial class SorchaWindow
{
    private enum OutfitTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForBareBody,
        Holding,
        WaitingForExit,
    }

    private static readonly TimeSpan OutfitTestHold = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan OutfitTestLimit = TimeSpan.FromSeconds(90);

    private OutfitTestStep outfitTestStep;
    private long outfitTestStarted;
    private long outfitTestShown;
    private SlotGear? outfitTestLookChest;

    public void StartOutfitTest()
    {
        if (!CanStartTest("[Sorcha outfit]", "outfit"))
            return;
        Trace("test.outfit.start", true, "Opening the studio to put a chest item on and back while the outfit is hidden.");
        chatGui.Print("[Sorcha outfit] Trying a chest item on Tattoos in GPose for a few seconds.");
        Open();
        outfitTestStep = OutfitTestStep.WaitingForStudio;
        outfitTestStarted = Stopwatch.GetTimestamp();
    }

    private void AdvanceOutfitTest()
    {
        if (outfitTestStep == OutfitTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(outfitTestStarted) > OutfitTestLimit)
        {
            FailOutfitTest($"Timed out ({outfitTestStep}). {actionStatus}");
            return;
        }

        switch (outfitTestStep)
        {
            case OutfitTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || pluginInterface.UiBuilder.FrameCount < studioSettledFrame + 30 || !glamourer.CanBare)
                    return;
                (selectedSection, selectedCategory) = AppearanceNavigation.Locate(ModCategory.Tattoos);
                SelectCategory();
                if (!WantsBareBody)
                {
                    FailOutfitTest("Tattoos shows the outfit (the shirt icon in its header); hide it there first.");
                    return;
                }
                outfitTestStep = OutfitTestStep.WaitingForBareBody;
                break;

            case OutfitTestStep.WaitingForBareBody:
                if (!glamourer.IsBare)
                    return;
                if (glamourer.ActorShowsInvisible(ApiEquipSlot.Body) != true || glamourer.GearIn(ApiEquipSlot.Body) is not { } look)
                {
                    FailOutfitTest("With the outfit hidden, the actor did not wear the invisible chest piece.");
                    return;
                }
                if (glamourer.ItemsFor(ModCategory.Chest, string.Empty)
                        .FirstOrDefault(item => item.Slot == ApiEquipSlot.Body && item.Id != look.Id && !glamourer.IsInvisibleGear(item.Id)) is not { } chest
                    || !glamourer.Preview(chest) || glamourer.ActorShowsInvisible(ApiEquipSlot.Body) != false)
                {
                    FailOutfitTest($"A chest item did not show over the hidden outfit: {glamourer.Status}");
                    return;
                }
                outfitTestLookChest = look;
                Trace("test.outfit.on", true, "A chest item showed in the hidden chest slot.");
                outfitTestShown = Stopwatch.GetTimestamp();
                outfitTestStep = OutfitTestStep.Holding;
                break;

            case OutfitTestStep.Holding:
                if (Stopwatch.GetElapsedTime(outfitTestShown) < OutfitTestHold)
                    return;
                if (!glamourer.PutBack(outfitTestLookChest!))
                {
                    FailOutfitTest($"Putting the look's chest piece back failed: {glamourer.Status}");
                    return;
                }
                if (glamourer.ActorShowsInvisible(ApiEquipSlot.Body) != true || !glamourer.IsBare
                    || glamourer.GearIn(ApiEquipSlot.Body)?.Id != outfitTestLookChest!.Id)
                {
                    FailOutfitTest("Putting the look's chest piece back showed it, though the rest of the outfit stays hidden.");
                    return;
                }
                Trace("test.outfit.back", true, "Putting the look's chest piece back hid the slot again, and the look kept its chest piece.");
                Close();
                outfitTestStep = OutfitTestStep.WaitingForExit;
                break;

            case OutfitTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                FinishOutfitTest(true, "On Tattoos with the outfit hidden, a chest item showed in the chest slot, putting the look's piece back hid the slot again, and the studio closed with everything restored.");
                break;
        }
    }

    private void FailOutfitTest(string detail)
    {
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishOutfitTest(false, cleaned ? detail : $"{detail} Cleanup also failed; use Exit.");
    }

    private void FinishOutfitTest(bool passed, string detail)
    {
        Trace("test.outfit.finish", passed, detail);
        chatGui.Print($"[Sorcha outfit] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        outfitTestStep = OutfitTestStep.Idle;
    }
}
