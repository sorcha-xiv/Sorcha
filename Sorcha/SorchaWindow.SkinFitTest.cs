using System.Diagnostics;

namespace Sorcha;

// /sorcha test skinfit <name>: Fit to my body for the installed Tattoos mod whose name holds <name> (SorchaWindow.SkinFit.cs).
// The studio opens on the worn look and its Tattoos card, so the settled read first learns the character's own skin, then
// previews the tattoo, and the next read traces what Penumbra serves for each texture of the body's skin materials. A
// tattoo the read plans no fit for passes when the body draws its material with every texture served and some its own.
// Otherwise the fit starts at once, as its card does after a moment, and must arrive right above the original, show
// files on the actor and leave the body skin material it serves with every texture served. The view is then held on the upper
// body long enough to record (tools\Record-Sorcha.ps1 -Test "skinfit <name>"): the files do not prove the glow. The fit
// stays installed like one the player made, and one already installed is reused.
internal sealed partial class SorchaWindow
{
    private enum SkinFitTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForOwnSkin,
        WaitingForNeed,
        WaitingForFit,
        WaitingForFiles,
        WaitingForSkin,
        Holding,
        WaitingForExit,
    }

    // A fit across layouts moves a few 4096 x 4096 textures through Sorcha Refit and Penumbra's codec.
    private static readonly TimeSpan SkinFitTestLimit = TimeSpan.FromMinutes(6);
    private static readonly TimeSpan SkinFitTestHold = TimeSpan.FromSeconds(4);

    private SkinFitTestStep skinFitTestStep;
    private long skinFitTestStarted;
    private long skinFitTestStepStarted;
    private ModChoice? skinFitTestMod;
    private string skinFitTestLayer = string.Empty;
    private string skinFitTestOutcome = string.Empty;

    public void StartSkinFitTest(string modName)
    {
        if (!CanStartTest("[Sorcha skinfit]", "skinfit"))
            return;
        if (modName.Length == 0 || !preview.Refresh())
        {
            FinishSkinFitTest(false, modName.Length == 0 ? "Name the Tattoos mod: /sorcha test skinfit <name>." : "Penumbra's mod list could not be read.");
            return;
        }
        // A fit carries its source's name ("Love womb tattoo (Bibo+ on Gen3 skin)"), so fits are passed.
        skinFitTestMod = preview.Mods.FirstOrDefault(mod => (mod.Categories & ModCategory.Tattoos) != 0
            && mod.Name.Contains(modName, StringComparison.OrdinalIgnoreCase)
            && !preview.Mods.Any(source => BodyFit.FittedTo(mod.Name, source.Name) is not null));
        if (skinFitTestMod is null)
        {
            FinishSkinFitTest(false, $"No installed Tattoos mod is named like \"{modName}\".");
            return;
        }
        Trace("test.skinfit.proteus", true, proteusRefit.ConvertsSkinTextures
            ? $"{ProteusRefit.Name} moves skin textures between layouts."
            : $"{ProteusRefit.Name} does not move skin textures, so only a fit within one layout can pass.");
        skinFitTestStarted = Stopwatch.GetTimestamp();
        skinFitTestStep = SkinFitTestStep.WaitingForStudio;
        Open();
    }

    private void AdvanceSkinFitTest()
    {
        if (skinFitTestStep == SkinFitTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(skinFitTestStarted) > SkinFitTestLimit)
        {
            FailSkinFitTest($"Timed out at {skinFitTestStep}.");
            return;
        }
        var mod = skinFitTestMod!;
        switch (skinFitTestStep)
        {
            case SkinFitTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || pluginInterface.UiBuilder.FrameCount < studioSettledFrame)
                    return;
                // The card selects Tattoos, whose settled read learns the skin the character wears before the tattoo shows.
                OpenModCard(mod);
                skinFitTestStepStarted = Stopwatch.GetTimestamp();
                skinFitTestStep = SkinFitTestStep.WaitingForOwnSkin;
                break;

            case SkinFitTestStep.WaitingForOwnSkin:
                if (ownSkin.Count == 0)
                {
                    if (Stopwatch.GetElapsedTime(skinFitTestStepStarted) < TimeSpan.FromSeconds(15) || brio.Actor is not { } bare)
                        return;
                    var drawn = preview.BodySkinMaterials(bare);
                    var readable = drawn.Count(entry => preview.ReadMaterial(entry.File) is { } bytes && DawntrailHair.Parse(bytes) is { Shader: SkinFit.SkinShader });
                    FailSkinFitTest($"Sorcha learned no skin of the character: the actor draws {drawn.Count} body skin material(s), {readable} readable as skin, "
                        + $"{(tattooFitReadFor == actorChangedFrame ? "read" : "not read")} since the last change, outfit {(glamourer.IsBare ? "hidden" : "shown")}.");
                    return;
                }
                if (tattooFitReadFor != actorChangedFrame || glamourer.IsBare != WantsBareBody)
                    return;
                Trace("test.skinfit.own", true, $"The character's skin: {string.Join(", ", ownSkin.Keys.Select(path => SkinFit.Label(SkinFit.Layout(path) ?? "?")).Order(StringComparer.Ordinal))}.");
                if (!PreviewMod(mod))
                {
                    FailSkinFitTest($"Previewing {mod.Name} failed: {FailedActionStatus ?? "no reason given"}");
                    return;
                }
                skinFitTestStepStarted = Stopwatch.GetTimestamp();
                skinFitTestStep = SkinFitTestStep.WaitingForNeed;
                break;

            case SkinFitTestStep.WaitingForNeed:
                if (Stopwatch.GetElapsedTime(skinFitTestStepStarted) > TimeSpan.FromSeconds(30))
                {
                    FailSkinFitTest($"The actor did not settle with {mod.Name} shown. {DescribeSkinTextures(mod)}");
                    return;
                }
                if (tattooFitReadFor != actorChangedFrame || glamourer.IsBare != WantsBareBody)
                    return;
                Trace("test.skinfit.textures", true, DescribeSkinTextures(mod));
                if (!skinFitNeeds.TryGetValue(mod.Directory, out var need))
                {
                    SkinFitTestAsMade(mod);
                    return;
                }
                var carried = need.Textures.Count(texture => texture.Source is not null);
                Trace("test.skinfit.need", true, $"{mod.Name} is made for {SkinFit.Label(need.From)} skin on {SkinFit.Label(need.To)} skin: "
                    + $"{carried} texture(s) to move, {need.Textures.Length - carried} to take from the character's skin, {UnservedSkinTextures(need.MaterialFile)} nothing serves.");
                if (BodyFitPlanFor(mod) is not { Skin: not null } plan)
                {
                    FailSkinFitTest($"The card of {mod.Name} offers no skin fit: {BodyFitPlanFor(mod)?.Blocker ?? "no plan"}.");
                    return;
                }
                StartBodyFit(mod);
                if (bodyFit is null)
                {
                    FailSkinFitTest($"The fit of {mod.Name} did not start: {FailedActionStatus ?? "no reason given"}");
                    return;
                }
                Trace("test.skinfit.start", true, $"Fitting {mod.Name} to the character's {plan.Body}.");
                skinFitTestStep = SkinFitTestStep.WaitingForFit;
                break;

            case SkinFitTestStep.WaitingForFit:
                if (bodyFit is not null)
                    return;
                var layers = preview.ActiveLayers;
                var index = -1;
                for (var i = 0; i < layers.Count; i++)
                {
                    if (IsSelectedMod(layers[i].ModDirectory, mod.Directory))
                        index = i;
                }
                // ActiveLayers[0] is on top, so the fit is the layer just before the original.
                if (index <= 0 || FindInstalled(layers[index - 1].ModDirectory) is not { } fit
                    || BodyFit.FittedTo(fit.Name, mod.Name) is not { } onto || !SkinFit.IsOnto(onto))
                {
                    var stack = string.Join(", ", layers.Select(layer => layer.ModName));
                    FailSkinFitTest(FailedActionStatus ?? $"No skin fit layer arrived right above the original (at {index} of {layers.Count}: {stack}).");
                    return;
                }
                skinFitTestLayer = layers[index - 1].ModDirectory;
                Trace("test.skinfit.arrived", true, $"{fit.Name} is previewed right above the original after {Stopwatch.GetElapsedTime(skinFitTestStarted).TotalSeconds:0} s.");
                skinFitTestStep = SkinFitTestStep.WaitingForFiles;
                break;

            case SkinFitTestStep.WaitingForFiles:
                if (preview.NeedsVisibleFiles)
                    return;
                var files = preview.VisibleFiles is { } visible && visible.TryGetValue(skinFitTestLayer, out var count) ? count : -1;
                if (files < 1)
                {
                    FailSkinFitTest($"The fit layer shows {files} file(s) on the actor (-1 = unmeasured).");
                    return;
                }
                Trace("test.skinfit.files", true, $"The fit layer shows {files} file(s) on the actor.");
                skinFitTestStep = SkinFitTestStep.WaitingForSkin;
                break;

            case SkinFitTestStep.WaitingForSkin:
                if (brio.Actor is not { } actor || preview.FolderOf(skinFitTestLayer) is not { } folder)
                {
                    FailSkinFitTest("The actor or the fit's folder is gone.");
                    return;
                }
                var material = preview.BodySkinMaterials(actor).FirstOrDefault(entry => SkinFit.IsIn(entry.File, folder));
                if (material.File is null)
                {
                    FailSkinFitTest("The actor draws no body skin material from the fit.");
                    return;
                }
                var unserved = UnservedSkinTextures(material.File);
                if (unserved != 0)
                {
                    FailSkinFitTest($"The fit's skin material names {unserved} texture(s) nothing serves (-1 = unreadable).");
                    return;
                }
                Trace("test.skinfit.skin", true, $"The body draws the fit's {SkinFit.Label(SkinFit.Layout(material.GamePath) ?? "?")} skin material with every texture served.");
                skinFitTestOutcome = $"{mod.Name} was fitted to the character's skin, previewed above the original and drawn with every texture served.";
                brio.Frame(CameraFrame.UpperBody);
                skinFitTestStepStarted = Stopwatch.GetTimestamp();
                skinFitTestStep = SkinFitTestStep.Holding;
                break;

            case SkinFitTestStep.Holding:
                if (Stopwatch.GetElapsedTime(skinFitTestStepStarted) < SkinFitTestHold)
                    return;
                Trace("test.skinfit.view", true, $"The skin was held {SkinFitTestHold.TotalSeconds:0} s on the upper body.");
                Close();
                skinFitTestStep = SkinFitTestStep.WaitingForExit;
                break;

            case SkinFitTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored)
                    return;
                FinishSkinFitTest(true, skinFitTestOutcome);
                break;
        }
    }

    // A tattoo the read plans no fit for passes when the body draws its skin material with every texture served and at
    // least one of them its own, so its picture is not another layer's.
    private void SkinFitTestAsMade(ModChoice mod)
    {
        if (brio.Actor is not { } actor || preview.FolderOf(mod.Directory) is not { } folder)
        {
            FailSkinFitTest("The actor or the mod's folder is gone.");
            return;
        }
        var material = preview.BodySkinMaterials(actor).FirstOrDefault(entry => SkinFit.IsIn(entry.File, folder));
        if (material.File is null)
        {
            FailSkinFitTest($"{mod.Name} needs no fit, yet the body draws no skin material of it.");
            return;
        }
        var own = preview.ReadMaterial(material.File) is { } bytes && DawntrailHair.Parse(bytes) is { } parsed
            ? SkinFit.Textures(parsed).Select(texture => texture.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(path => SkinFit.IsIn(preview.ServedToPreviewActor(path), folder))
            : 0;
        var unserved = UnservedSkinTextures(material.File);
        if (unserved != 0 || own == 0)
        {
            FailSkinFitTest($"{mod.Name} needs no fit, yet its skin material draws {own} texture(s) of its own and {unserved} nothing serves (-1 = unreadable).");
            return;
        }
        skinFitTestOutcome = $"{mod.Name} needs no fit: the body draws its {SkinFit.Label(SkinFit.Layout(material.GamePath) ?? "?")} skin material with {own} texture(s) of its own and every other served.";
        Trace("test.skinfit.skin", true, skinFitTestOutcome);
        brio.Frame(CameraFrame.UpperBody);
        skinFitTestStepStarted = Stopwatch.GetTimestamp();
        skinFitTestStep = SkinFitTestStep.Holding;
    }

    // How many textures the skin material file names that nothing serves the actor and the game does not ship, else -1
    // when it cannot be read.
    private int UnservedSkinTextures(string file)
        => preview.ReadMaterial(file) is { } bytes && DawntrailHair.Parse(bytes) is { } material
            ? SkinFit.Textures(material).Select(texture => texture.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(path => string.Equals(preview.ServedToPreviewActor(path), path, StringComparison.OrdinalIgnoreCase) && !preview.GameHas(path))
            : -1;

    // For each body skin material the actor draws, or the mod serves at a sibling path: its layout, where it comes from,
    // and what Penumbra serves for each texture it names (the mod's own file, another file, another game path, the path
    // itself the game ships or not, or no answer). Names no file path.
    private string DescribeSkinTextures(ModChoice mod)
    {
        if (brio.Actor is not { } actor || preview.FolderOf(mod.Directory) is not { } folder)
            return "No actor or mod folder.";
        var materials = preview.BodySkinMaterials(actor);
        var parts = new List<string>();
        foreach (var (gamePath, file) in materials)
        {
            parts.Add(Describe(gamePath, file, "drawn"));
            foreach (var sibling in SkinFit.Siblings(gamePath))
            {
                if (!materials.Any(material => string.Equals(material.GamePath, sibling, StringComparison.OrdinalIgnoreCase))
                    && preview.ServedToPreviewActor(sibling) is { } served && SkinFit.IsIn(served, folder))
                    parts.Add(Describe(sibling, served, "not drawn"));
            }
        }
        return parts.Count == 0 ? "The actor draws no body skin material." : string.Join(" | ", parts);

        string Describe(string gamePath, string file, string state)
        {
            var origin = SkinFit.IsIn(file, folder) ? "the mod's" : Path.IsPathFullyQualified(file) ? $"{ServingMod(file)}'s" : "the game's";
            if (preview.ReadMaterial(file) is not { } bytes || DawntrailHair.Parse(bytes) is not { } material)
                return $"{SkinFit.Label(SkinFit.Layout(gamePath) ?? "?")} material ({state}, {origin}): unreadable";
            var textures = SkinFit.Textures(material).Select(texture =>
            {
                var served = preview.ServedToPreviewActor(texture.Path);
                var answer = served is null ? "no answer"
                    : SkinFit.IsIn(served, folder) ? "the mod's file"
                    : Path.IsPathFullyQualified(served) ? $"{ServingMod(served)}'s file"
                    : !string.Equals(served, texture.Path, StringComparison.OrdinalIgnoreCase) ? "another game path"
                    : preview.GameHas(texture.Path) ? "the game's" : "missing";
                return $"{texture.Sampler:X8} #{texture.Index}: {answer}";
            });
            return $"{SkinFit.Label(SkinFit.Layout(gamePath) ?? "?")} material ({state}, {origin}, {material.Shader}): {string.Join(", ", textures)}";
        }

        string ServingMod(string file)
            => preview.Mods.FirstOrDefault(candidate => preview.FolderOf(candidate.Directory) is { } other && SkinFit.IsIn(file, other))?.Name ?? "an unknown mod";
    }

    private void FailSkinFitTest(string detail)
    {
        CancelBodyFit();
        var cleaned = RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishSkinFitTest(false, cleaned ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishSkinFitTest(bool passed, string detail)
    {
        Trace("test.skinfit.finish", passed, detail);
        chatGui.Print($"[Sorcha skinfit] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        skinFitTestStep = SkinFitTestStep.Idle;
        skinFitTestMod = null;
    }
}
