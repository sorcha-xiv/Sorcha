using System.Diagnostics;
using Glamourer.Api.Enums;
using Penumbra.Api.Enums;

namespace Sorcha;

// /sorcha test recolor: what a player does with a recolor and its base, on Happy Crimmas Sweaters and [Yawn] Cropped
// Turtleneck: the recolor's design must show over the base, also after a color is picked. Runs by name only, since it
// needs those two mods. It previews the recolor, which must bring a base, switches to the turtleneck if it was another, takes the base off, which must take the
// recolor along, then previews and takes off the recolor, which must take the base along, and leave the chest as it was
// (skipped when a base is already on). With both on again, it picks another option on the
// base (as picking its body does, which can put the base back on top), then another option on the recolor, then dyes
// the recolor's Gear row item. After each step it reads from Penumbra's resource tree which mod serves the textures the
// recolor replaces, and requires one of them from the recolor with the base's gear still worn. A failed step is traced
// and the next one still runs.
// Then the same with the two mods worn: worn with the base on top, as a look kept before recolors were ordered has
// them, then an option on the base in the studio, then a dye from the worn recolor's Gear row; each must keep the
// recolor's option. The character's worn mods stay worn under the two, as when a player adds them to a look, and their
// own order and options are put back at the end (RestoreRecolorTestWorn); Glamourer's worn state is not touched. They
// must stay: the worn look decides the body, and without its body mod the turtleneck's model can ask for a skin
// material nothing provides, so the game draws none of the piece.
internal sealed partial class SorchaWindow
{
    private enum RecolorTestStep
    {
        Idle,
        WaitingForStudio,
        CheckingOver,
        CheckingBaseOff,
        CheckingRecolorOff,
        CheckingBaseOption,
        CheckingOption,
        CheckingDye,
        CheckingWornOrder,
        CheckingWornBaseOption,
        CheckingWornDye,
        WaitingForExit,
    }

    private const string RecolorTestRecolor = "Happy Crimmas Sweaters";
    private const string RecolorTestBase = "Cropped Turtleneck";
    // A redraw shows the new model within about 20 frames; textures follow.
    private const ulong RecolorTestSettleFrames = 90;
    private static readonly TimeSpan RecolorTestLimit = TimeSpan.FromSeconds(90);

    private RecolorTestStep recolorTestStep;
    private long recolorTestStarted;
    private ulong recolorTestDueFrame;
    private int recolorTestFailures;
    private ModChoice? recolorTestRecolor;
    private ModChoice? recolorTestBaseMod;
    // The chest before the first preview; null when a base is already on.
    private SlotGear? recolorTestChest;
    // The file serving the recolor's texture after the previous step, so an option change can be seen to change it.
    private string recolorTestShownFile = string.Empty;
    // The file the recolor's chosen option serves, which the worn steps must keep showing.
    private string recolorTestOptionFile = string.Empty;
    // The character's collection and its worn layers before the worn steps, put back at the end.
    private Guid? recolorTestCollection;
    private RecipeLayer[] recolorTestWornBefore = [];

    public void StartRecolorTest()
    {
        if (!CanStartTest("[Sorcha recolor]", "recolor"))
            return;
        recolorTestFailures = 0;
        recolorTestShownFile = recolorTestOptionFile = string.Empty;
        recolorTestCollection = null;
        Trace("test.recolor.start", true, "Opening the studio to preview a recolor over its base.");
        chatGui.Print("[Sorcha recolor] Previewing Happy Crimmas Sweaters over Yawn's Cropped Turtleneck, then changing its option and dye, then the same worn over your worn look (its order comes back at the end).");
        Open();
        recolorTestStep = RecolorTestStep.WaitingForStudio;
        recolorTestStarted = Stopwatch.GetTimestamp();
    }

    private void AdvanceRecolorTest()
    {
        if (recolorTestStep == RecolorTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(recolorTestStarted) > RecolorTestLimit)
        {
            FailRecolorTest("Timed out.");
            return;
        }

        var frame = pluginInterface.UiBuilder.FrameCount;
        switch (recolorTestStep)
        {
            case RecolorTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame)
                    return;
                recolorTestRecolor = preview.Mods.FirstOrDefault(mod => mod.Name.Contains(RecolorTestRecolor, StringComparison.OrdinalIgnoreCase));
                recolorTestBaseMod = preview.Mods.FirstOrDefault(mod => mod.Name.Contains(RecolorTestBase, StringComparison.OrdinalIgnoreCase));
                if (recolorTestRecolor is null || recolorTestBaseMod is null)
                {
                    FailRecolorTest("Install Happy Crimmas Sweaters and [Yawn] Cropped Turtleneck in Penumbra first.");
                    return;
                }
                if (!preview.Requirements.TryGetValue(recolorTestRecolor.Directory, out var bases)
                    || !bases.Contains(recolorTestBaseMod.Directory, StringComparer.OrdinalIgnoreCase))
                {
                    // Right after a reload the first pass over the library is still reading.
                    if (Stopwatch.GetElapsedTime(recolorTestStarted) > RecolorTestLimit / 2)
                        FailRecolorTest("Happy Crimmas Sweaters was not found to recolor Yawn's Cropped Turtleneck.");
                    return;
                }
                OpenModCard(recolorTestRecolor);
                recolorTestChest = RequirementOf(recolorTestRecolor).Met ? null : glamourer.GearIn(ApiEquipSlot.Body);
                if (!PreviewWithBase())
                    return;
                recolorTestDueFrame = frame + RecolorTestSettleFrames;
                recolorTestStep = RecolorTestStep.CheckingOver;
                break;

            case RecolorTestStep.CheckingOver:
                if (frame < recolorTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                CheckRecolorShown("over", "Preview with its base");
                if (recolorTestChest is not null)
                {
                    CheckBothOff("base-off", recolorTestBaseMod!, "the base");
                    recolorTestDueFrame = frame + RecolorTestSettleFrames;
                    recolorTestStep = RecolorTestStep.CheckingBaseOff;
                    return;
                }
                if (!PickAnotherOption(recolorTestBaseMod!, "the base"))
                    return;
                recolorTestDueFrame = frame + RecolorTestSettleFrames;
                recolorTestStep = RecolorTestStep.CheckingBaseOption;
                break;

            case RecolorTestStep.CheckingBaseOff:
                if (frame < recolorTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                if (!PreviewWithBase())
                    return;
                CheckBothOff("recolor-off", recolorTestRecolor!, "the recolor");
                recolorTestDueFrame = frame + RecolorTestSettleFrames;
                recolorTestStep = RecolorTestStep.CheckingRecolorOff;
                break;

            case RecolorTestStep.CheckingRecolorOff:
                if (frame < recolorTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                if (!PreviewWithBase() || !PickAnotherOption(recolorTestBaseMod!, "the base"))
                    return;
                recolorTestDueFrame = frame + RecolorTestSettleFrames;
                recolorTestStep = RecolorTestStep.CheckingBaseOption;
                break;

            case RecolorTestStep.CheckingBaseOption:
                if (frame < recolorTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                CheckRecolorShown("base-option", "Another option on the base");
                if (!PickAnotherOption(recolorTestRecolor!, "the recolor"))
                    return;
                recolorTestDueFrame = frame + RecolorTestSettleFrames;
                recolorTestStep = RecolorTestStep.CheckingOption;
                break;

            case RecolorTestStep.CheckingOption:
                if (frame < recolorTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                var before = recolorTestShownFile;
                if (CheckRecolorShown("option", "Another option") && recolorTestShownFile.Equals(before, StringComparison.OrdinalIgnoreCase))
                    RecolorStepFailed("option", "Another option left the same texture on the sweater.");
                recolorTestOptionFile = recolorTestShownFile;
                // The details panel's Gear row, and its first dye swatch (SorchaWindow.Dyes.cs).
                if (selectedEquipment.Values.FirstOrDefault(item => item.Slot == ApiEquipSlot.Body) is not { } gear
                    || glamourer.Dyes.FirstOrDefault(dye => dye.Id != 0) is not { } color)
                {
                    RecolorStepFailed("dye", "The recolor's details show no chest item to dye, or the game's dyes did not load.");
                    EndRecolorTest();
                    return;
                }
                ApplyDye(gear, 0, color.Id, recolorTestRecolor);
                recolorTestDueFrame = frame + RecolorTestSettleFrames;
                recolorTestStep = RecolorTestStep.CheckingDye;
                break;

            case RecolorTestStep.CheckingDye:
                if (frame < recolorTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                CheckRecolorShown("dye", "A dye from the Gear row");
                if (!WearRecolorUnderBase())
                {
                    EndRecolorTest();
                    return;
                }
                recolorTestDueFrame = frame + RecolorTestSettleFrames;
                recolorTestStep = RecolorTestStep.CheckingWornOrder;
                break;

            case RecolorTestStep.CheckingWornOrder:
                if (frame < recolorTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                CheckWornRecolorShown("worn-order", "Wearing a look with the base above the recolor");
                if (!PickAnotherOption(recolorTestBaseMod!, "the worn base"))
                    return;
                recolorTestDueFrame = frame + RecolorTestSettleFrames;
                recolorTestStep = RecolorTestStep.CheckingWornBaseOption;
                break;

            case RecolorTestStep.CheckingWornBaseOption:
                if (frame < recolorTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                CheckWornRecolorShown("worn-base-option", "An option on the worn base");
                // The worn look as saved again (Undo every change), then the worn recolor's details and its Gear row's dye, as a player would.
                preview.Cancel();
                OpenModCard(recolorTestRecolor!);
                var shownGear = selectedEquipment.Values.FirstOrDefault(item => item.Slot == ApiEquipSlot.Body);
                var baseGear = PreviewableGear(recolorTestBaseMod!);
                if (shownGear is null || !baseGear.Any(item => item.Id == shownGear.Id)
                    || glamourer.Dyes.FirstOrDefault(dye => dye.Id != 0) is not { } wornColor)
                {
                    RecolorStepFailed("worn-dye", $"The worn recolor's Gear row shows {shownGear?.Name ?? "no chest item"} instead of the base's item.");
                    EndRecolorTest();
                    return;
                }
                ApplyDye(shownGear, 0, wornColor.Id, recolorTestRecolor);
                recolorTestDueFrame = frame + RecolorTestSettleFrames;
                recolorTestStep = RecolorTestStep.CheckingWornDye;
                break;

            case RecolorTestStep.CheckingWornDye:
                if (frame < recolorTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                CheckWornRecolorShown("worn-dye", "A dye from the worn recolor's Gear row");
                EndRecolorTest();
                break;

            case RecolorTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                FinishRecolorTest(recolorTestFailures == 0, recolorTestFailures == 0
                    ? "The recolor's texture stayed on the base's gear through its preview, an option on each mod and a dye, in the studio and worn."
                    : $"{recolorTestFailures} step(s) failed; see the test.recolor lines above.");
                break;
        }
    }

    // The recolor's preview button, then "Preview over" when it brought another of its bases. False after failing the test.
    private bool PreviewWithBase()
    {
        if (PreviewMod(recolorTestRecolor!) && RequirementOf(recolorTestRecolor!) is { ShownBase: { } brought }
            && (IsPreviewed(recolorTestBaseMod) || PreviewOver(recolorTestRecolor!, recolorTestBaseMod!) && !IsPreviewed(brought)) && IsPreviewed(recolorTestBaseMod))
            return true;
        FailRecolorTest($"Previewing the recolor did not bring its base: {actionStatus}");
        return false;
    }

    private void CheckBothOff(string step, ModChoice taken, string which)
    {
        if (!RemoveMod(taken.Directory) || IsPreviewed(recolorTestRecolor) || RequirementOf(recolorTestRecolor!).Met || glamourer.GearIn(ApiEquipSlot.Body) != recolorTestChest)
            RecolorStepFailed(step, $"Taking {which} off left the other mod or its chest piece on: {actionStatus}");
        else
            Trace($"test.recolor.{step}", true, $"Taking {which} off took both mods off and put the chest back.");
    }

    // The worn half's start: the recolor and its base, with the options the studio steps chose, worn with the base on top.
    private bool WearRecolorUnderBase()
    {
        if (brio.Actor is not { } actor || preview.PlayerCollection() is not { } collection)
            return RecolorStepFailed("worn-order", $"The character has no collection of its own to wear on: {preview.Status}");
        var recolor = LayerOf(recolorTestRecolor!);
        var baseLayer = LayerOf(recolorTestBaseMod!);
        recolorTestWornBefore = [.. preview.WornLayers];
        recolorTestCollection = collection;
        var underneath = recolorTestWornBefore.Where(layer => !IsSelectedMod(layer.ModDirectory, recolor.ModDirectory)
            && !IsSelectedMod(layer.ModDirectory, baseLayer.ModDirectory));
        if (!preview.Cancel() || !preview.Wear(collection, [baseLayer, recolor, .. underneath]))
            return RecolorStepFailed("worn-order", $"Wearing the recolor under its base failed: {preview.Status}");
        // Wear redraws the real character only; the studio's actor shows worn mods from its next redraw.
        preview.Redraw(actor);
        return true;

        RecipeLayer LayerOf(ModChoice mod)
            => preview.ActiveLayers.FirstOrDefault(layer => IsSelectedMod(layer.ModDirectory, mod.Directory)) ?? new(mod.Directory, mod.Name, true, []);
    }

    // CheckRecolorShown, and the recolor still shows the option the studio steps chose.
    private void CheckWornRecolorShown(string step, string action)
    {
        if (CheckRecolorShown(step, action) && !recolorTestShownFile.Equals(recolorTestOptionFile, StringComparison.OrdinalIgnoreCase))
            RecolorStepFailed(step, $"{action} shows another option of the recolor than the one worn.");
    }

    private void RestoreRecolorTestWorn()
    {
        if (recolorTestCollection is not { } collection)
            return;
        recolorTestCollection = null;
        var restored = recolorTestWornBefore.Length > 0 ? preview.Wear(collection, recolorTestWornBefore) : preview.TakeOff();
        if (!restored)
            RecolorStepFailed("worn-restore", $"Your worn look's mods were not put back: {preview.Status} Type /sorcha takeoff, then wear the look again.");
    }

    private void EndRecolorTest()
    {
        RestoreRecolorTestWorn();
        Close();
        recolorTestStep = RecolorTestStep.WaitingForExit;
    }

    // What opening the mod's details and picking the last entry of its first single-choice group with several does
    // (DrawModDetail). False after failing the test.
    private bool PickAnotherOption(ModChoice mod, string which)
    {
        OpenModCard(mod);
        if (modOptionGroups.FirstOrDefault(group => group.Type == GroupType.Single && group.Options.Length > 1) is not { } group)
        {
            FailRecolorTest($"{which} has no single-choice group with several options.");
            return false;
        }
        selectedOptions[group.Name] = new HashSet<string>([group.Options[^1]], StringComparer.Ordinal);
        if (PreviewMod(mod))
            return true;
        FailRecolorTest($"Picking another option on {which} failed: {actionStatus}");
        return false;
    }

    // Traces where each texture the recolor replaces comes from, and whether the base's gear is still worn.
    private bool CheckRecolorShown(string step, string action)
    {
        var recolor = recolorTestRecolor!;
        var baseMod = recolorTestBaseMod!;
        var textures = preview.RecolorTextures(recolor.Directory);
        var baseGear = PreviewableGear(baseMod);
        var worn = baseGear.FirstOrDefault(glamourer.IsSelected);
        var baseFiles = preview.VisibleFiles is { } visible && visible.TryGetValue(baseMod.Directory, out var count) ? count : -1;
        if (preview.ServedFiles(brio.Actor, textures) is not { } served)
            return RecolorStepFailed(step, "Penumbra could not list the actor's files.");

        var origins = textures.Select(path =>
        {
            var name = path[(path.LastIndexOf('/') + 1)..];
            if (!served.TryGetValue(path, out var file))
                return $"{name} not loaded";
            var origin = file.Directory.Length == 0 ? "the game"
                : file.Directory.Equals(recolor.Directory, StringComparison.OrdinalIgnoreCase) ? "the recolor"
                : file.Directory.Equals(baseMod.Directory, StringComparison.OrdinalIgnoreCase) ? "the base"
                : "another mod";
            return $"{name} from {origin}";
        });
        var fromRecolor = served.Values
            .Where(file => file.Directory.Equals(recolor.Directory, StringComparison.OrdinalIgnoreCase))
            .Select(file => file.File)
            .FirstOrDefault();
        var detail = $"{string.Join(", ", origins)}; chest {(worn is null ? "not the base's gear" : $"the base's {worn.ModelFolder}")}; "
            + $"{(baseFiles < 0 ? "base files not measured" : $"{baseFiles} files from the base")}.";
        recolorTestShownFile = fromRecolor ?? string.Empty;
        if (fromRecolor is null || worn is null)
        {
            var tracked = worn is null ? "none" : $"{worn.ModelFolder} variant {worn.Variant}, game set {glamourer.MaterialSet(worn)?.ToString() ?? "unknown"}";
            Trace($"test.recolor.{step}.diagnosis", true,
                $"tracked chest {tracked} | {preview.RecolorDiagnosis(brio.Actor, recolor.Directory, baseMod.Directory, textures)}");
            return RecolorStepFailed(step, $"{action} does not show the recolor on the base: {detail}");
        }
        Trace($"test.recolor.{step}", true, $"{action} shows the recolor on the base: {detail}");
        return true;
    }

    private bool RecolorStepFailed(string step, string detail)
    {
        recolorTestFailures++;
        Trace($"test.recolor.{step}", false, detail);
        return false;
    }

    private void FailRecolorTest(string detail)
    {
        RestoreRecolorTestWorn();
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishRecolorTest(false, cleaned ? detail : $"{detail} Cleanup also failed; use Exit.");
    }

    private void FinishRecolorTest(bool passed, string detail)
    {
        Trace("test.recolor.finish", passed, detail);
        chatGui.Print($"[Sorcha recolor] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        recolorTestStep = RecolorTestStep.Idle;
    }
}
