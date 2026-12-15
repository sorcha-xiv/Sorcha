namespace Sorcha;

// The presentation test runs the hair picker with a mod kept, undoes that choice, then replaces the mod
// and takes the replacement off. The actor must end up with the hairstyle from before either mod.
internal sealed partial class SorchaWindow
{
    private int presentationExpectedHairstyle;
    private int presentationPickedHairstyle;
    private bool presentationHairKept;
    // The actor's hairstyle before the hair mods, which taking the last one off must bring back.
    private int? presentationOwnHairstyle;

    private void StartHairProbe(ulong frame)
    {
        if (!preview.Refresh())
        {
            FailPresentationTest("Penumbra catalog refresh failed before the hair probe.");
            return;
        }

        var hairMod = FindTestMod("Jae Cut for Male Au Ra");
        if (hairMod is null || RequiredHairstyle(hairMod) is not { } requiredHairstyle)
        {
            FailPresentationTest("The installed hair fixture did not expose one required hairstyle.");
            return;
        }

        presentationOwnHairstyle = glamourer.Hairstyle;
        if (!PreviewMod(hairMod))
        {
            FailPresentationTest("Penumbra or Glamourer rejected the required-hairstyle mod preview.");
            return;
        }

        presentationExpectedHairstyle = requiredHairstyle;
        Trace("test.presentation.hair", true, "Hair fixture and its required native hairstyle applied together.");
        presentationTestStep = PresentationTestStep.WaitingAfterHairPreview;
        presentationTestNextFrame = frame + 180;
    }

    private void PickHairWithMod(ulong frame)
    {
        var picker = glamourer.ControlsFor(ModCategory.Hair).FirstOrDefault(control => control.Field == "Hairstyle");
        var layers = preview.ActiveLayers;
        if (glamourer.ActorValue("Hairstyle") != presentationExpectedHairstyle
            || FindTestMod("Jae Cut for Male Au Ra") is not { } hair
            || picker?.Choices.FirstOrDefault(choice => choice.Value != presentationExpectedHairstyle) is not { } choice
            || !PreviewNative(picker, choice.Value, hair))
        {
            FailPresentationTest("The hair fixture or the native picker with that mod kept failed.");
            return;
        }

        // Reapplying even identical settings replaces the layer array and queues a Penumbra redraw.
        presentationPickedHairstyle = choice.Value;
        presentationHairKept = ReferenceEquals(layers, preview.ActiveLayers);
        Trace("test.presentation.hair-picker", presentationHairKept, presentationHairKept
            ? "The native picker left the active layers untouched."
            : "The native picker reapplied unchanged mod layers.");
        presentationTestStep = PresentationTestStep.WaitingAfterHairPick;
        presentationTestNextFrame = frame + TestPreviewFrames;
    }

    private void ReplaceTestHair(ulong frame)
    {
        if (glamourer.ActorValue("Hairstyle") != presentationPickedHairstyle || !UndoLastStep()
            || glamourer.Hairstyle != presentationExpectedHairstyle)
        {
            FailPresentationTest("Changing the native hairstyle or undoing it failed.");
            return;
        }

        var replacementHair = FindTestMod("Amaha New Bones - Au Ra Male [184]");
        if (replacementHair is null || RequiredHairstyle(replacementHair) != 184 || !ToggleMod(replacementHair))
        {
            FailPresentationTest("Amaha's hair target was ambiguous or its preview failed.");
            return;
        }
        presentationExpectedHairstyle = 184;
        presentationTestStep = PresentationTestStep.WaitingAfterHairReplacement;
        presentationTestNextFrame = frame + 180;
    }

    private bool FinishHairProbe()
    {
        var activeHair = FindTestMod("Amaha New Bones - Au Ra Male [184]");
        if (activeHair is null || glamourer.ActorValue("Hairstyle") != presentationExpectedHairstyle
            || TestPreviewedLayers() is not [var shownHair] || !IsSelectedMod(shownHair.ModDirectory, activeHair.Directory)
            || !ToggleMod(activeHair) || TestPreviewedLayers().Length != 0)
        {
            FailPresentationTest("Hair replacement, the required native hairstyle, or card toggle-off failed.");
            return false;
        }
        Trace("test.presentation.hair-replacement", true, "Amaha replaced the prior hair layer, selected its native hairstyle, and toggled off through the card action.");
        // Taking a mod off puts back the hairstyle it switched (SorchaWindow.PreviewSwitches.cs), past the Jae
        // Cut layer Amaha replaced.
        if (glamourer.ActorValue("Hairstyle") is not { } afterTakeOff || afterTakeOff != presentationOwnHairstyle)
        {
            FailPresentationTest("Taking the replacement off did not restore the original hairstyle.");
            return false;
        }
        Trace("test.presentation.hair-takeoff", true, "Taking the replacement off restored the original hairstyle.");

        if (!preview.Cancel() || !glamourer.Cancel())
        {
            FailPresentationTest("Hair preview rollback failed.");
            return false;
        }

        Trace("test.presentation.hair-rollback", true, "Hair fixture and native hairstyle restored.");
        return true;
    }
}
