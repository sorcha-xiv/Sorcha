using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// /sorcha test arrival: with the studio open, hands Penumbra a generated package (a mod whose one file is a texture at
// a path neither the game nor any material uses, named as a tattoo so it has a category), waits for the studio's
// catalog to list it, checks that opening its card opens Tattoos on the mod's page and previews it, that it is found
// to recolor a mod that is not installed (ModRequirements), then exits and deletes that mod from Penumbra again.
// Penumbra works through its install queue from its own UI drawing, which its hide-UI settings can stop while the
// studio hides the HUD. So when the mod does not arrive with the studio open, the test closes the studio and reports
// whether Penumbra finished the install then.
internal sealed partial class SorchaWindow
{
    private enum ArrivalTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForArrival,
        ShowingDetails,
        WaitingForExit,
        WaitingForLateArrival,
        WaitingForRemoval,
    }

    private const string ArrivalTestPrefix = "Sorcha arrival test tattoo ";
    // Under a real game folder, so the game's file index answers for it, and named by no material.
    private const string ArrivalTestTexture = "chara/sorcha/arrival_test_d.tex";
    private const ulong ArrivalTestPollFrames = 30;
    // Half a second at 60 fps with the details panel open, so it must be drawn and a recording shows it.
    private const ulong ArrivalTestDetailFrames = 30;
    private static readonly TimeSpan ArrivalTestWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ArrivalTestLimit = TimeSpan.FromSeconds(100);

    private ArrivalTestStep arrivalTestStep;
    private long arrivalTestStarted;
    private long arrivalTestWaitStarted;
    // This run's mod name. Its random suffix is what makes deleting by name safe.
    private string arrivalTestName = string.Empty;
    private string? arrivalTestPackage;
    private bool arrivalTestLate;
    private ulong arrivalTestDetailsUntil;

    public void StartArrivalTest()
    {
        if (!CanStartTest("[Sorcha arrival]", "arrival"))
            return;

        arrivalTestName = ArrivalTestPrefix + Guid.NewGuid().ToString("N")[..8];
        arrivalTestLate = false;
        try
        {
            // A small test-only write on the framework thread; the player never waits on it.
            arrivalTestPackage = WriteArrivalTestPackage(arrivalTestName);
        }
        catch (Exception exception)
        {
            DeleteArrivalTestPackage();
            FinishArrivalTest(false, $"The test package could not be written ({exception.GetType().Name}).");
            return;
        }

        Trace("test.arrival.start", true, "Opening the studio before installing a test mod.");
        chatGui.Print("[Sorcha arrival] Installing a small test mod through Penumbra, then deleting it again.");
        Open();
        arrivalTestStep = ArrivalTestStep.WaitingForStudio;
        arrivalTestStarted = Stopwatch.GetTimestamp();
    }

    private void AdvanceArrivalTest()
    {
        if (arrivalTestStep == ArrivalTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(arrivalTestStarted) > ArrivalTestLimit)
        {
            FailArrivalTest("Timed out.");
            return;
        }

        var frame = pluginInterface.UiBuilder.FrameCount;
        switch (arrivalTestStep)
        {
            case ArrivalTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame)
                    return;
                if (!preview.InstallPackage(arrivalTestPackage!))
                {
                    FailArrivalTest("Penumbra did not accept the test package.");
                    return;
                }
                Trace("test.arrival.requested", true, "Penumbra queued the test package.");
                arrivalTestWaitStarted = Stopwatch.GetTimestamp();
                arrivalTestStep = ArrivalTestStep.WaitingForArrival;
                break;

            case ArrivalTestStep.WaitingForArrival:
                // preview.Mods changes during a session only through AdvanceArrivals' reload.
                if (FindArrivalTestMod() is not { } offered)
                {
                    if (Stopwatch.GetElapsedTime(arrivalTestWaitStarted) < ArrivalTestWait)
                        return;
                    arrivalTestLate = true;
                    Trace("test.arrival.stalled", false, "The mod did not arrive within 20 s with the studio open; closing it to see whether Penumbra finishes then.");
                    Close();
                    arrivalTestStep = ArrivalTestStep.WaitingForExit;
                    return;
                }

                var waited = Stopwatch.GetElapsedTime(arrivalTestWaitStarted).TotalMilliseconds;
                if ((offered.Categories & ModCategory.Tattoos) == 0)
                {
                    FailArrivalTest($"The arrived mod was listed under {ModCatalog.Label(offered.Categories)} instead of Tattoos.");
                    return;
                }
                Trace("test.arrival.arrived", true, $"Listed in the studio {waited:F0} ms after the request, under Tattoos.");
                OpenModCard(offered);
                if (!PreviewMod(offered)
                    || CurrentCategory.Category != ModCategory.Tattoos
                    || !IsSelectedMod(selectedModDirectory, offered.Directory)
                    || !IsPreviewed(offered)
                    || !CurrentPartCards().Page(partPage).Any(card => card.Installed is { } shown && IsSelectedMod(shown.Directory, offered.Directory)))
                {
                    FailArrivalTest($"Opening the mod's card did not show Tattoos with the mod previewed: {actionStatus}");
                    return;
                }
                Trace("test.arrival.shown", true, "Its card opened Tattoos on the mod's page, and the mod previewed.");
                // What a click on the mod's row in Current appearance does (OpenLayer), from another part.
                (selectedSection, selectedCategory) = (0, 0);
                SelectCategory();
                if (FindInstalled(offered.Directory) is { } layerMod)
                    OpenModCard(layerMod);
                if (CurrentCategory.Category != ModCategory.Tattoos
                    || !detailsOpen
                    || CurrentSelection()?.Installed is not { } detailed
                    || !IsSelectedMod(detailed.Directory, offered.Directory)
                    || !CurrentPartCards().Page(partPage).Any(card => card.Installed is { } shown && IsSelectedMod(shown.Directory, offered.Directory)))
                {
                    FailArrivalTest("Opening the mod from Current appearance did not bring back Tattoos with its card and its details open.");
                    return;
                }
                Trace("test.arrival.layer", true, "Current appearance opened the mod's part on its Installed page with its details open.");
                // Installed outside a tryout, so Sorcha must not offer to delete it.
                if (ArmTryoutRemoval(offered) || IsSelectedMod(removeArmedDirectory, offered.Directory))
                {
                    FailArrivalTest("Remove from Penumbra was allowed for a mod Sorcha did not install as a tryout.");
                    return;
                }
                arrivalTestDetailsUntil = frame + ArrivalTestDetailFrames;
                arrivalTestStep = ArrivalTestStep.ShowingDetails;
                break;

            case ArrivalTestStep.ShowingDetails:
                if (frame < arrivalTestDetailsUntil)
                    return;
                if (!detailsOpen || detailsDrawnFrame + 2 < frame)
                {
                    FailArrivalTest("The mod's details panel was not drawn beside the list.");
                    return;
                }
                // The refresh's background pass finds recolors after reading every mod, a moment after the arrival.
                if (FindArrivalTestMod() is not { } arrived || !preview.Requirements.TryGetValue(arrived.Directory, out var bases))
                {
                    if (Stopwatch.GetElapsedTime(arrivalTestWaitStarted) < ArrivalTestWait)
                        return;
                    FailArrivalTest("The mod's lone texture, which the game does not have, did not mark it as a recolor.");
                    return;
                }
                if (bases.Length != 0 || RequirementOf(arrived) is not { NeedsBase: true, Met: false, Bases.Length: 0 })
                {
                    FailArrivalTest("The test mod was given a base mod, though no material names its texture.");
                    return;
                }
                // Tattoos reads which tattoos fit once the preview has settled with the outfit hidden. The lone texture is on
                // no body, so it is another body's tattoo, yet it stays listed while previewed and open (SorchaWindow.TattooFit.cs).
                if (tattooFitReadFor != actorChangedFrame)
                {
                    if (Stopwatch.GetElapsedTime(arrivalTestWaitStarted) < ArrivalTestWait)
                        return;
                    FailArrivalTest("Tattoos never read which tattoos fit the body on screen.");
                    return;
                }
                if (!otherBodyTattoos.Contains(arrived.Directory)
                    || !CurrentPartCards().Mods.Any(card => card.Installed is { } listed && IsSelectedMod(listed.Directory, arrived.Directory)))
                {
                    FailArrivalTest("The test tattoo, made for no body, was not set apart as another body's, or left the list while previewed.");
                    return;
                }
                Trace("test.arrival.fit", true, $"Set apart as a tattoo for another body ({otherBodyTattoos.Count} in all) and still listed while previewed.");
                Trace("test.arrival.recolor", true, "Its lone texture marked it as a recolor of a mod that is not installed.");
                Trace("test.arrival.details", true, "The details panel was drawn beside the list.");
                Close();
                arrivalTestStep = ArrivalTestStep.WaitingForExit;
                break;

            case ArrivalTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                if (arrivalTestLate)
                {
                    arrivalTestWaitStarted = Stopwatch.GetTimestamp();
                    arrivalTestStep = ArrivalTestStep.WaitingForLateArrival;
                    return;
                }
                RemoveArrivalTestMod();
                break;

            case ArrivalTestStep.WaitingForLateArrival:
                if (frame % ArrivalTestPollFrames != 0)
                    return;
                preview.Refresh();
                if (FindArrivalTestMod() is null)
                {
                    if (Stopwatch.GetElapsedTime(arrivalTestWaitStarted) < ArrivalTestWait)
                        return;
                    // Penumbra skips a queued package whose file is gone, so removing it cancels the install.
                    DeleteArrivalTestPackage();
                    FinishArrivalTest(false, "Penumbra did not install the test package, with the studio open or closed.");
                    return;
                }
                RemoveArrivalTestMod();
                break;

            case ArrivalTestStep.WaitingForRemoval:
                if (frame % ArrivalTestPollFrames != 0)
                    return;
                preview.Refresh();
                if (FindArrivalTestMod() is not null)
                    return;
                DeleteArrivalTestPackage();
                FinishArrivalTest(!arrivalTestLate, arrivalTestLate
                    ? "Penumbra finished the install only after the studio closed, so a mod cannot arrive during a session; the test mod was deleted again."
                    : "Installed through Penumbra, listed and previewed in the studio, then deleted from Penumbra again.");
                break;
        }
    }

    private ModChoice? FindArrivalTestMod()
        => preview.Mods.FirstOrDefault(mod => mod.Name == arrivalTestName);

    private void RemoveArrivalTestMod()
    {
        preview.Refresh();
        if (FindArrivalTestMod() is not { } mod || !preview.RemoveFromLibrary(mod))
        {
            FailArrivalTest("Penumbra did not accept deleting the test mod.");
            return;
        }
        arrivalTestStep = ArrivalTestStep.WaitingForRemoval;
    }

    private void FailArrivalTest(string detail)
    {
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        DeleteArrivalTestPackage();
        preview.Refresh();
        var removed = FindArrivalTestMod() is not { } mod || preview.RemoveFromLibrary(mod);
        FinishArrivalTest(false, cleaned && removed
            ? detail
            : $"{detail} Cleanup also failed; use Exit, and delete the mod named \"Sorcha arrival test tattoo\" in Penumbra if it is listed.");
    }

    private void DeleteArrivalTestPackage()
    {
        if (arrivalTestPackage is not { } package)
            return;
        arrivalTestPackage = null;
        try
        {
            File.Delete(package);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not delete its arrival test package ({ErrorType}).", exception.GetType().Name);
        }
    }

    private void FinishArrivalTest(bool passed, string detail)
    {
        Trace("test.arrival.finish", passed, detail);
        chatGui.Print($"[Sorcha arrival] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        arrivalTestStep = ArrivalTestStep.Idle;
    }

    // A minimal Penumbra package: the mod's metadata and a default option holding one tiny texture at a path no game
    // or mod material uses, so installing it changes nothing in the game. Written under Sorcha's own config directory.
    private string WriteArrivalTestPackage(string name)
    {
        var directory = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "arrival-test");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name + ".pmp");
        arrivalTestPackage = path;
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        Write("meta.json", JsonSerializer.Serialize(new
        {
            FileVersion = 3,
            Name = name,
            Author = "Sorcha",
            Description = "Created by /sorcha test arrival. Safe to delete.",
            Version = "1.0",
            Website = string.Empty,
            ModTags = Array.Empty<string>(),
        }));
        Write("default_mod.json", JsonSerializer.Serialize(new
        {
            Name = string.Empty,
            Description = string.Empty,
            Files = new Dictionary<string, string> { [ArrivalTestTexture] = "arrival_test_d.tex" },
            FileSwaps = new Dictionary<string, string>(),
            Manipulations = Array.Empty<object>(),
        }));
        // Penumbra reads every texture's header while importing (MigrationManager.FixMipMaps) and skips the whole mod
        // when one is not a texture, so this is a real one: 4x4 B8G8R8A8, one mip level.
        using (var texture = new BinaryWriter(archive.CreateEntry("arrival_test_d.tex").Open()))
        {
            texture.Write(0x0080_0000u); // 2D texture
            texture.Write(0x1450u); // B8G8R8A8
            texture.Write((ushort)4);
            texture.Write((ushort)4);
            texture.Write((ushort)1); // depth
            texture.Write((byte)1); // mip levels
            texture.Write((byte)1); // array size
            texture.Write(0u); // level-of-detail offsets
            texture.Write(1u);
            texture.Write(2u);
            texture.Write(80u); // the one surface, right after the 80-byte header
            for (var surface = 1; surface < 13; surface++)
                texture.Write(0u);
            texture.Write(new byte[4 * 4 * 4]);
        }
        return path;

        void Write(string entry, string json)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(json);
        }
    }
}
