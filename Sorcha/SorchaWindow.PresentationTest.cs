using Glamourer.Api.Enums;

namespace Sorcha;

// /sorcha test presentation: an unattended walk through native, equipment, hair, tattoo, rotation, and exit checks.
internal sealed partial class SorchaWindow
{
    private enum PresentationTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingAfterNativePreview,
        WaitingAfterColorRevert,
        WaitingAfterIdentityPreview,
        WaitingAfterEquipmentPreview,
        WaitingAfterHairPreview,
        WaitingAfterHairReplacement,
        WaitingAfterGearPreview,
        WaitingAfterRotation,
        WaitingAfterPreview,
        WaitingForExit,
    }

    // The rotation step's turn, 15 degrees.
    private const float RotationStep = MathF.PI / 12f;

    private PresentationTestStep presentationTestStep;
    private ulong presentationTestDeadline;
    private ulong presentationTestNextFrame;
    private int presentationExpectedHeight;
    private int presentationExpectedEyebrows;
    private int presentationExpectedRace;
    private int presentationExpectedGender;
    private int presentationExpectedHairstyle;
    // The actor's hairstyle before the hair mods, which taking the last one off must bring back.
    private int? presentationOwnHairstyle;
    // The clothing mod of the gear take-off check and the actor's pieces in its slots before its preview.
    private ModChoice? presentationGearMod;
    private SlotGear[] presentationGearBefore = [];
    private NativeItem? presentationTestItem;
    // Bust sizes within the creator's range (Glamourer) and past it (the bust size mod, SizeBoost), each held for a
    // transition so a recording (tools\Record-Sorcha.ps1 -Test presentation) shows it; checked only when the identity
    // probe made the actor female.
    private static readonly int[] PresentationBustSizes = [90, 200, SizeBoost.Bust.Maximum];
    private int presentationBustStep;

    public void StartPresentationTest()
    {
        if (!CanStartTest("[Sorcha test]", "presentation"))
            return;

        presentationTestStep = PresentationTestStep.WaitingForStudio;
        presentationTestDeadline = pluginInterface.UiBuilder.FrameCount + PresentationTestTimeoutFrames;
        presentationTestNextFrame = 0;
        presentationBustStep = 0;
        Trace("test.presentation.start", true, "Clean presentation smoke test started.");
        chatGui.Print("[Sorcha test] Starting GPose, actor, adaptive native previews, equipment, an emptied slot, hair mod, gear mod take-off, tattoo, rollback, and exit checks.");
        Open();
    }

    private void AdvancePresentationTest()
    {
        if (presentationTestStep == PresentationTestStep.Idle)
            return;

        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame > presentationTestDeadline)
        {
            FailPresentationTest("Timed out while waiting for an in-game state transition.");
            return;
        }

        switch (presentationTestStep)
        {
            case PresentationTestStep.WaitingForStudio:
                if (!brio.IsActive)
                    return;

                if (frame < studioSettledFrame)
                    return;

                if (presentationTestNextFrame == 0)
                    presentationTestNextFrame = studioSettledFrame + 90;
                if (frame < presentationTestNextFrame)
                    return;

                if (!brio.IsActorInView)
                {
                    FailPresentationTest(brio.ActorViewStatus);
                    return;
                }

                if (!brio.IsActorStanding)
                {
                    FailPresentationTest("The GPose actor did not enter its standing idle animation; a previous action may still be replaying.");
                    return;
                }

                Trace("test.presentation.stance", true, "GPose actor is standing with the idle timeline active.");

                var nativeControl = glamourer.ControlsFor(ModCategory.Body)
                    .FirstOrDefault(control => control.Field == "Height" && control.Kind == NativeControlKind.Slider);
                if (nativeControl is null)
                {
                    FailPresentationTest("Glamourer did not expose the native height control.");
                    return;
                }

                var nativeValue = glamourer.GetValue(nativeControl);
                var previewValue = nativeValue < nativeControl.Maximum ? nativeValue + 1 : nativeValue - 1;
                if (!glamourer.Preview(nativeControl, previewValue))
                {
                    FailPresentationTest("Glamourer rejected the native preview probe.");
                    return;
                }

                var eyebrows = glamourer.ControlsFor(ModCategory.Eyebrows)
                    .FirstOrDefault(control => control.Field == "Eyebrows");
                if (eyebrows is null)
                {
                    FailPresentationTest("Glamourer did not expose an eyebrow control for the active Race and Gender.");
                    return;
                }

                var eyebrowChoice = eyebrows.Choices.FirstOrDefault(choice => choice.Value != glamourer.GetValue(eyebrows));
                if (eyebrowChoice is null)
                {
                    FailPresentationTest("The eyebrow control exposed no alternate value for the active Race and Gender.");
                    return;
                }

                if (!glamourer.Preview(eyebrows, eyebrowChoice.Value))
                {
                    FailPresentationTest($"Glamourer rejected the native eyebrow preview probe: {glamourer.Status}");
                    return;
                }

                // Face camera is the player's reset; ResetView alone would turn the actor back to its pre-studio
                // facing, which no player sees, and recordings of the test would then mislead.
                if (!brio.FaceCamera())
                {
                    FailPresentationTest("Facing the camera failed.");
                    return;
                }

                presentationExpectedHeight = previewValue;
                presentationExpectedEyebrows = eyebrowChoice.Value;
                Trace("test.presentation.native", true, "Temporary native height and eyebrow previews applied through Glamourer.");
                presentationTestStep = PresentationTestStep.WaitingAfterNativePreview;
                presentationTestNextFrame = frame + StudioTransitionFrames;
                break;

            case PresentationTestStep.WaitingAfterNativePreview:
                if (frame < presentationTestNextFrame)
                    return;

                if (glamourer.ActorValue("Height") != presentationExpectedHeight ||
                    glamourer.ActorValue("Eyebrows") != presentationExpectedEyebrows)
                {
                    FailPresentationTest("The live actor did not retain the requested native appearance.");
                    return;
                }

                if (!glamourer.Cancel())
                {
                    FailPresentationTest("Glamourer native rollback failed.");
                    return;
                }

                Trace("test.presentation.native-rollback", true, "Native appearance restored.");

                // A skin color edit over the session's appearance (a worn look holds every advanced color) must show
                // the game's color for it, then NativeColors must match what the game draws for several colors.
                var skin = glamourer.ControlsFor(ModCategory.Skin).FirstOrDefault(control => control.Field == "SkinColor");
                if (skin is null || !glamourer.Preview(skin, glamourer.GetValue(skin) == 3 ? 4 : 3))
                {
                    FailPresentationTest($"Glamourer rejected the skin color preview: {glamourer.Status}");
                    return;
                }
                if (glamourer.ColorFollows("SkinDiffuse") is { Follows: false } skinColor)
                {
                    FailPresentationTest($"The skin color preview kept another skin: {skinColor.Detail}.");
                    return;
                }
                if (glamourer.RevertForColorProbe() is { } revertProblem)
                {
                    FailPresentationTest(revertProblem);
                    return;
                }
                presentationTestStep = PresentationTestStep.WaitingAfterColorRevert;
                break;

            case PresentationTestStep.WaitingAfterColorRevert:
                // Reverting a worn look of another race or gender redraws the actor under Glamourer's lock.
                if (!glamourer.ColorProbeReady)
                    return;

                var colorMismatches = glamourer.NaturalColorMismatches(out var colorsCompared);
                if (colorMismatches is not null)
                {
                    FailPresentationTest($"Sorcha's colors differ from the game's: {colorMismatches}");
                    return;
                }
                if (!glamourer.Cancel())
                {
                    FailPresentationTest("Glamourer rollback after the color checks failed.");
                    return;
                }
                Trace("test.presentation.colors", true, $"A skin color preview showed the game's skin, and {colorsCompared} colors matched the game's.");

                var identityFailures = IdentityPresetFailures(out var identityPairs);
                if (identityFailures.Count > 0)
                {
                    FailPresentationTest($"Race and gender presets failed: {string.Join(", ", identityFailures)}.");
                    return;
                }
                if (!glamourer.Cancel())
                {
                    FailPresentationTest("Glamourer rollback after the race and gender presets failed.");
                    return;
                }
                Trace("test.presentation.identity-all", true, $"All {identityPairs} race and gender pairs offered by the pickers applied, each with its height and hairstyle menus.");

                var gender = glamourer.ControlsFor(ModCategory.Body).FirstOrDefault(control => control.Field == "Gender");
                var genderChoice = gender is null
                    ? null
                    : gender.Choices.FirstOrDefault(choice => choice.Value != glamourer.GetValue(gender));
                if (gender is null || genderChoice is null || !glamourer.Preview(gender, genderChoice.Value))
                {
                    FailPresentationTest("Glamourer rejected the adaptive gender preset probe.");
                    return;
                }

                var race = glamourer.ControlsFor(ModCategory.Body).FirstOrDefault(control => control.Field == "Race");
                var raceChoice = race is null
                    ? null
                    : race.Choices.FirstOrDefault(choice => choice.Value != glamourer.GetValue(race));
                if (race is null || raceChoice is null || !glamourer.Preview(race, raceChoice.Value))
                {
                    FailPresentationTest("Glamourer rejected the adaptive race preset probe.");
                    return;
                }
                // After a race and gender change, the old race's skin must not stay.
                foreach (var name in new[] { "SkinDiffuse", "HairDiffuse" })
                {
                    if (glamourer.ColorFollows(name) is { Follows: false } identityColor)
                    {
                        FailPresentationTest($"After the race change, {name} kept the old color: {identityColor.Detail}.");
                        return;
                    }
                }

                presentationExpectedRace = raceChoice.Value;
                presentationExpectedGender = genderChoice.Value;
                Trace("test.presentation.identity", true, "Valid alternate Gender and Race presets applied through Glamourer.");
                presentationTestStep = PresentationTestStep.WaitingAfterIdentityPreview;
                presentationTestNextFrame = frame + StudioTransitionFrames;
                break;

            case PresentationTestStep.WaitingAfterIdentityPreview:
                if (frame < presentationTestNextFrame)
                    return;

                if (glamourer.ActorValue("Race") != presentationExpectedRace ||
                    glamourer.ActorValue("Gender") != presentationExpectedGender)
                {
                    FailPresentationTest("The live actor did not report the requested Race and Gender preset.");
                    return;
                }
                // A race change redraws the actor; the new model must show the studio facing.
                if (!brio.ShowsHeldTransform)
                {
                    FailPresentationTest("After the race preview's redraw the actor is not drawn with its studio facing.");
                    return;
                }

                var bust = glamourer.ControlsFor(ModCategory.Body).FirstOrDefault(IsBustSize);
                // This step runs again after each bust size, which must still be on the actor a transition later.
                if (presentationBustStep > 0 && !SizeHeld(SizeBoost.Bust, PresentationBustSizes[presentationBustStep - 1], out var heldProblem))
                {
                    FailPresentationTest(heldProblem);
                    return;
                }
                if (presentationBustStep < PresentationBustSizes.Length && bust is not null)
                {
                    // The bust size mod is handed to Penumbra as the studio opens and arrives within about a second.
                    if (SizeBoost.Block(PresentationBustSizes[presentationBustStep]) > 0 && BoostMod(SizeBoost.Bust) is null)
                        return;
                    // Through the player's path (RunPreview), so each size is an undo step for the undo check below.
                    if (!PreviewNative(bust, PresentationBustSizes[presentationBustStep]))
                    {
                        FailPresentationTest($"Sorcha could not apply bust size {PresentationBustSizes[presentationBustStep]}: {actionStatus}");
                        return;
                    }
                    presentationBustStep++;
                    presentationTestNextFrame = frame + StudioTransitionFrames;
                    return;
                }
                Trace("test.presentation.bust", true, presentationBustStep > 0
                    ? $"Bust sizes {string.Join(", ", PresentationBustSizes)} applied and held: up to 100 through Glamourer, past it through the bust size mod's option for the size's hundred with Glamourer's value placing the size."
                    : "Skipped: the probe's gender has no bust size.");
                if (presentationBustStep == PresentationBustSizes.Length)
                {
                    if (!UndoLastStep())
                    {
                        FailPresentationTest($"Undo failed after the last bust size: {actionStatus}");
                        return;
                    }
                    if (!SizeHeld(SizeBoost.Bust, PresentationBustSizes[^2], out var undoProblem))
                    {
                        FailPresentationTest($"Undo did not bring back bust size {PresentationBustSizes[^2]}: {undoProblem}");
                        return;
                    }
                    if (!PreviewNative(bust!, SizeBoost.CreatorMaximum) || !SizeHeld(SizeBoost.Bust, SizeBoost.CreatorMaximum, out _))
                    {
                        FailPresentationTest($"Bust size 100 did not take the bust size mod off after undo: {actionStatus}");
                        return;
                    }
                    Trace("test.presentation.undo", true, $"Undo took back the last bust size and left {PresentationBustSizes[^2]}; 100 took the bust size mod off.");
                }

                // Butt size through the player's path, then Undo back to 100. Only where Customize+ is ready and the
                // probe's body has a body mod's butt bones, which the test cannot install.
                const int buttProbe = 150;
                if (ShowsButtSize && butt.Shown == ButtSize.Default)
                {
                    if (!PreviewNative(ButtControl, buttProbe) || butt.Shown != buttProbe)
                    {
                        FailPresentationTest($"Sorcha could not apply butt size {buttProbe}: {actionStatus}");
                        return;
                    }
                    if (!UndoLastStep() || butt.Shown != ButtSize.Default)
                    {
                        FailPresentationTest($"Undo did not take butt size {buttProbe} back to 100: {actionStatus}");
                        return;
                    }
                    Trace("test.presentation.butt", true, $"Customize+ took butt size {buttProbe} as a temporary profile, and Undo took it off again.");
                }
                else
                {
                    Trace("test.presentation.butt", true, "Skipped: Customize+ is not ready or the probe's body has no butt bones.");
                }

                if (!glamourer.Cancel())
                {
                    FailPresentationTest("Glamourer identity rollback failed.");
                    return;
                }

                var chests = glamourer.ItemsFor(ModCategory.Chest, string.Empty);
                var dyedChest = chests.FirstOrDefault(item => item.DyeCount == 2);
                presentationTestItem = chests.FirstOrDefault(item => item.DyeCount > 0 && item != dyedChest);
                if (dyedChest is null || presentationTestItem is null || !glamourer.Preview(dyedChest))
                {
                    FailPresentationTest("Glamourer rejected the native equipment preview probe.");
                    return;
                }

                Trace("test.presentation.equipment", true, "One paged native equipment item applied through Glamourer.");
                // Both dye channels, then another item in the slot, which must keep the first channel's dye.
                if (glamourer.Dyes is not [var firstDye, .., var lastDye]
                    || !glamourer.SetDye(dyedChest, 0, firstDye.Id) || !glamourer.SetDye(dyedChest, 1, lastDye.Id)
                    || glamourer.DyesOn(dyedChest.Slot) != (firstDye.Id, lastDye.Id)
                    || !glamourer.Preview(presentationTestItem) || glamourer.DyesOn(dyedChest.Slot).First != firstDye.Id)
                {
                    FailPresentationTest($"Dyeing {dyedChest.Name}, or keeping its dye on {presentationTestItem.Name}, failed: {glamourer.Status}");
                    return;
                }
                Trace("test.presentation.dyes", true, $"{dyedChest.Name} dyed {firstDye.Name} and {lastDye.Name} ({glamourer.Dyes.Count} dyes); {presentationTestItem.Name} kept {firstDye.Name}.");
                // Nothing, first in the Body row's items, clicked the player's way: Glamourer must report the slot empty
                // (the row's "Nothing"), and Undo must put the item back.
                if (glamourer.ItemsFor(dyedChest.Slot, string.Empty) is not [var nothing, ..] || nothing.IconId != 0
                    || !PreviewNative(nothing) || !glamourer.IsSelected(nothing) || glamourer.WornItem(dyedChest.Slot) is not null)
                {
                    FailPresentationTest($"Nothing did not empty the Body slot: {actionStatus}");
                    return;
                }
                // Nothing takes dyes too (a body mod can dye bare skin through them), and stays Nothing.
                if (!glamourer.SetDye(nothing, 1, lastDye.Id) || !glamourer.IsSelected(nothing) || glamourer.DyesOn(nothing.Slot).Second != lastDye.Id)
                {
                    FailPresentationTest($"Dyeing Nothing on Body failed: {glamourer.Status}");
                    return;
                }
                Trace("test.presentation.nothing.dye", true, $"Nothing on Body dyed {lastDye.Name}.");
                if (!UndoLastStep() || !glamourer.IsSelected(presentationTestItem))
                {
                    FailPresentationTest($"Undo did not put {presentationTestItem.Name} back after Nothing: {actionStatus}");
                    return;
                }
                Trace("test.presentation.nothing", true, $"Nothing emptied the Body slot, and Undo put {presentationTestItem.Name} back.");
                // The left ring's Nothing has the right ring's id in Glamourer (GlamourerPreview.NothingFor); its own
                // number leaves the ring on.
                if (glamourer.ItemsFor(ApiEquipSlot.LFinger, string.Empty) is not [var noRing, var ring, ..]
                    || !PreviewNative(ring) || !glamourer.IsSelected(ring)
                    || !PreviewNative(noRing) || !glamourer.IsSelected(noRing) || glamourer.WornItem(ApiEquipSlot.LFinger) is not null)
                {
                    FailPresentationTest($"Nothing did not empty the Left ring slot: {actionStatus}");
                    return;
                }
                Trace("test.presentation.nothing.ring", true, $"Nothing emptied the Left ring slot after {ring.Name}.");
                presentationTestStep = PresentationTestStep.WaitingAfterEquipmentPreview;
                presentationTestNextFrame = frame + StudioTransitionFrames;
                break;

            case PresentationTestStep.WaitingAfterEquipmentPreview:
                if (frame < presentationTestNextFrame)
                    return;

                if (presentationTestItem is null || !glamourer.IsSelected(presentationTestItem) || !glamourer.Cancel())
                {
                    FailPresentationTest("Native equipment preview or rollback failed.");
                    return;
                }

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
                break;

            case PresentationTestStep.WaitingAfterHairPreview:
                if (frame < presentationTestNextFrame)
                    return;

                if (glamourer.ActorValue("Hairstyle") != presentationExpectedHairstyle)
                {
                    FailPresentationTest("The live actor did not report the hairstyle required by the hair mod.");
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
                break;

            case PresentationTestStep.WaitingAfterHairReplacement:
                if (frame < presentationTestNextFrame)
                    return;
                var activeHair = FindTestMod("Amaha New Bones - Au Ra Male [184]");
                if (activeHair is null || glamourer.ActorValue("Hairstyle") != presentationExpectedHairstyle
                    || TestPreviewedLayers() is not [var shownHair] || !IsSelectedMod(shownHair.ModDirectory, activeHair.Directory)
                    || !ToggleMod(activeHair) || TestPreviewedLayers().Length != 0)
                {
                    FailPresentationTest("Hair replacement, the required native hairstyle, or card toggle-off failed.");
                    return;
                }
                Trace("test.presentation.hair-replacement", true, "Amaha replaced the prior hair layer, selected its native hairstyle, and toggled off through the card action.");
                // Taking a mod off puts back the hairstyle it switched (SorchaWindow.PreviewSwitches.cs), past the Jae
                // Cut layer Amaha replaced.
                if (glamourer.ActorValue("Hairstyle") is not { } afterTakeOff || afterTakeOff != presentationOwnHairstyle)
                {
                    FailPresentationTest($"Taking Amaha off left hairstyle {glamourer.ActorValue("Hairstyle")} instead of the actor's own {presentationOwnHairstyle}.");
                    return;
                }
                Trace("test.presentation.hair-takeoff", true, $"Taking Amaha off put back the actor's own hairstyle {afterTakeOff}.");

                if (!preview.Cancel() || !glamourer.Cancel())
                {
                    FailPresentationTest("Hair preview rollback failed.");
                    return;
                }

                Trace("test.presentation.hair-rollback", true, "Hair fixture and native hairstyle restored.");

                // Taking a clothing mod off puts back the actor's own piece.
                presentationGearMod = FirstGearSwitchingMod();
                if (presentationGearMod is null)
                {
                    FailPresentationTest("No installed clothing mod puts on a piece the actor is not already wearing.");
                    return;
                }
                presentationGearBefore = [.. selectedEquipment.Values.Select(item => glamourer.GearIn(item.Slot)).OfType<SlotGear>()];
                if (!PreviewMod(presentationGearMod) || !selectedEquipment.Values.Any(item => glamourer.GearIn(item.Slot)?.Id == item.Id))
                {
                    FailPresentationTest($"Previewing {presentationGearMod.Name} did not put on its gear: {actionStatus}");
                    return;
                }
                Trace("test.presentation.gear", true, $"{presentationGearMod.Name} put on {string.Join(", ", selectedEquipment.Values.Select(item => item.Name))}.");
                presentationTestStep = PresentationTestStep.WaitingAfterGearPreview;
                presentationTestNextFrame = frame + StudioTransitionFrames;
                break;

            case PresentationTestStep.WaitingAfterGearPreview:
                if (frame < presentationTestNextFrame)
                    return;

                if (presentationGearMod is null || !IsPreviewed(presentationGearMod) || !ToggleMod(presentationGearMod) || IsPreviewed(presentationGearMod))
                {
                    FailPresentationTest($"Taking {presentationGearMod?.Name} off failed: {actionStatus}");
                    return;
                }
                var notBack = presentationGearBefore.Where(before => glamourer.GearIn(before.Slot) != before).ToArray();
                if (notBack.Length > 0)
                {
                    FailPresentationTest($"Taking {presentationGearMod.Name} off left {string.Join(", ", notBack.Select(before => $"{before.Slot} {glamourer.GearIn(before.Slot)?.Id} instead of {before.Id}"))}.");
                    return;
                }
                Trace("test.presentation.gear-takeoff", true, $"Taking {presentationGearMod.Name} off put back the actor's own {string.Join(", ", presentationGearBefore.Select(before => before.Slot))} with their dyes.");
                if (!preview.Cancel() || !glamourer.Cancel())
                {
                    FailPresentationTest("Gear preview rollback failed.");
                    return;
                }

                if (!brio.Rotate(RotationStep))
                {
                    FailPresentationTest("Brio rejected the rotation probe.");
                    return;
                }

                Trace("test.presentation.rotate", true, "Local actor rotated through Brio.");
                presentationTestStep = PresentationTestStep.WaitingAfterRotation;
                presentationTestNextFrame = frame + StudioTransitionFrames;
                break;

            case PresentationTestStep.WaitingAfterRotation:
                if (frame < presentationTestNextFrame)
                    return;

                if (!brio.FaceCamera())
                {
                    FailPresentationTest("Brio rejected the face-camera probe.");
                    return;
                }

                if (!preview.Refresh())
                {
                    FailPresentationTest("Penumbra catalog refresh failed.");
                    return;
                }

                var testMod = FindTestMod(PresentationTestMod);
                if (testMod is null)
                {
                    FailPresentationTest($"The {PresentationTestMod} fixture is missing.");
                    return;
                }

                var testGroup = preview.GetOptions(testMod).FirstOrDefault(group => group.Options.Length > 0);
                if (testGroup is null)
                {
                    FailPresentationTest($"The {PresentationTestMod} fixture has no selectable option group.");
                    return;
                }

                if (!preview.Preview(
                        testMod,
                        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                        {
                            [testGroup.Name] = [testGroup.Options[0]],
                        },
                        brio.Actor))
                {
                    FailPresentationTest("Penumbra rejected the temporary tattoo option preview.");
                    return;
                }

                Trace("test.presentation.preview", true, "Temporary tattoo fixture and one option group applied.");
                presentationTestStep = PresentationTestStep.WaitingAfterPreview;
                presentationTestNextFrame = frame + StudioTransitionFrames;
                break;

            case PresentationTestStep.WaitingAfterPreview:
                if (frame < presentationTestNextFrame)
                    return;

                // Every redraw so far has finished, so no faster catch-up animation may still be running.
                if (brio.IsCatchingUpAfterRedraw)
                {
                    FailPresentationTest("The faster animation after a preview redraw was still running; the model never reported being drawn again.");
                    return;
                }
                if (!brio.IsActorStanding)
                {
                    FailPresentationTest($"The actor left its standing idle after the preview redraws ({DescribeStance(brio.ReadLocalActorStance())}).");
                    return;
                }

                if (!preview.Cancel())
                {
                    FailPresentationTest("Penumbra rollback failed.");
                    return;
                }

                Trace("test.presentation.rollback", true, "Temporary tattoo fixture restored.");
                var restored = RestoreAndStop();
                if (!restored)
                {
                    FailPresentationTest("Session cleanup failed.");
                    return;
                }

                isOpen = false;
                presentationTestStep = PresentationTestStep.WaitingForExit;
                presentationTestDeadline = frame + 600;
                break;

            case PresentationTestStep.WaitingForExit:
                if (brio.IsGPosing || !IsSessionRestored)
                    return;

                FinishPresentationTest(true, "All presentation and restoration checks passed.");
                break;
        }
    }

    // Any installed clothing mod whose gear the actor is not wearing; the first by folder keeps the pick stable for one
    // library. Recolors are skipped, their gear is their base's. Shared with the demo test.
    private ModChoice? FirstGearSwitchingMod()
        => preview.Mods
            .Where(mod => (mod.Categories & ModCategory.Clothing) != 0 && !IsPreviewed(mod) && RequirementOf(mod).ShownBase is null)
            .OrderBy(mod => mod.Directory, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(SwitchesGear);

    // Whether the mod's preview would put on a piece the actor is not wearing. Selects the mod, as a card click does, so
    // selectedEquipment holds the gear its preview will use.
    private bool SwitchesGear(ModChoice mod)
    {
        SelectMod(mod);
        return selectedEquipment.Values.Any(item => glamourer.GearIn(item.Slot) is { } worn && worn.Id != item.Id);
    }

    // Picks every race the Race picker offers, then every gender the Gender picker offers for it, through the same
    // preview a click uses. A pair fails unless Glamourer reports it on the actor and the game's sheets gave it Height
    // and Hairstyle menus. Returns the failed pairs by name, such as "Hyur Male".
    private List<string> IdentityPresetFailures(out int pairs)
    {
        var failures = new List<string>();
        pairs = 0;
        foreach (var race in Control("Race")?.Choices ?? [])
        {
            if (Control("Race") is not { } raceControl || !glamourer.Preview(raceControl, race.Value))
            {
                failures.Add(race.Name);
                continue;
            }

            foreach (var gender in Control("Gender")?.Choices ?? [])
            {
                pairs++;
                if (Control("Gender") is not { } genderControl || !glamourer.Preview(genderControl, gender.Value)
                    || glamourer.ActorValue("Race") != race.Value || glamourer.ActorValue("Gender") != gender.Value
                    || Control("Height") is null || Control("Hairstyle") is null)
                    failures.Add($"{race.Name} {gender.Name}");
            }
        }
        if (pairs == 0)
            failures.Add("no race offered");
        return failures;

        NativeControl? Control(string field)
            => glamourer.ControlsFor(ModCategory.Body | ModCategory.Hair).FirstOrDefault(control => control.Field == field);
    }

    private void FailPresentationTest(string detail)
    {
        var cleaned = RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishPresentationTest(false, cleaned ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishPresentationTest(bool passed, string detail)
    {
        Trace("test.presentation.finish", passed, detail);
        chatGui.Print($"[Sorcha test] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        presentationTestStep = PresentationTestStep.Idle;
    }
}
