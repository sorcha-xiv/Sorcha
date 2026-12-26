using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Sorcha;

// /sorcha test tryout: the online cards' one-click path end to end. Lists a generated entry under Tattoos' XIV Mod
// Archive tab (a .zip bundle holding one empty Penumbra modpack, the shape of many creators' single-modpack .zip
// files), clicks its card's icon the way a player does, and requires the package checked, installed through Penumbra, filed under "Sorcha tryouts" and
// previewed; then a click removes it from the preview and the next click previews it again at once, without a
// second install. Then Remove from Penumbra: refused while the mod is moved out of the tryouts folder, accepted once
// it is back, and the mod leaves Penumbra and the TryoutLedger while still previewed. Exits and removes every file
// the test wrote.
// Two more tests run the same steps on a tattoo shared as a loose texture (TattooBuilder), and also require the built
// texture among the files on the character:
// - /sorcha test texture: a generated .zip holding a small overlay texture beside its normal map.
// - /sorcha test tattoo: a real tattoo's file from XIV Mod Archive (TattooTestModId), so it runs only by name.
// /sorcha test dawntrail runs the tryout steps on a generated mod made before Dawntrail (SorchaWindow.DawntrailTest.cs).
internal sealed partial class SorchaWindow
{
    private enum TryoutTestStep
    {
        Idle,
        ReadingPage,
        WaitingForStudio,
        WaitingForBareBody,
        WaitingForTryout,
        WaitingForTexture,
        WaitingForStale,
        WaitingForStaleCleared,
        ShowingBack,
        ShowingBackOff,
        ShowingFrontOff,
        WaitingForExit,
        WaitingForRemoval,
        // The dawntrail test's steps (SorchaWindow.DawntrailTest.cs): the click that updates the mod installed as it came,
        // and the check of the installed mods.
        WaitingForUpdate,
        CheckingLibrary,
    }

    private const string TryoutTestPrefix = "Sorcha tryout test tattoo ";
    // Never an XMA id, which are numbers. The entry is listed as an XMA mod because every entry has a source; its page
    // is never opened.
    private const string TryoutTestId = "sorcha-tryout-test";
    private static readonly TimeSpan TryoutTestLimit = TimeSpan.FromSeconds(90);
    // The tattoo test downloads through Sorcha's browser first.
    private static readonly TimeSpan TattooTestLimit = TimeSpan.FromMinutes(4);
    // The dawntrail test ends by building the update of every installed mod that needs one, seconds each.
    private static readonly TimeSpan DawntrailTestLimit = TimeSpan.FromMinutes(20);
    // "HEARTSTEEL Kayn Tattoo for TBSE": one transparent overlay, "Tattoo Overlay.png", hosted on XMA.
    private const string TattooTestModId = "104670";
    // A built texture streams in after the redraw; the files on the character are measured again this long.
    private static readonly TimeSpan TextureShownLimit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TextureHold = TimeSpan.FromSeconds(3);
    // Each further view (the back with the tattoo, the back and the front without it) is held this long for a recording.
    private static readonly TimeSpan ViewHold = TimeSpan.FromSeconds(1.5);

    // "tryout", "texture", "tattoo" or "dawntrail": which entry the test tries, and the name its trace steps carry.
    private string tryoutTestKind = "tryout";
    // The dawntrail test's first install skips the update, as installs did before Sorcha updated mods (ClaimTryoutArrival).
    private bool tryoutTestSkipsUpdate;
    private Task<string>? tryoutTestPage;
    private bool tryoutTestChoseVersion;
    private long tryoutTestInstalled;

    private TryoutTestStep tryoutTestStep;
    private long tryoutTestStarted;
    private long tryoutTestClicked;
    // This run's mod name. Its random suffix is what makes deleting by name safe.
    private string tryoutTestName = string.Empty;
    private string tryoutTestDirectory = string.Empty;
    private OnlineEntry? tryoutTestEntry;
    private string tryoutTestDetail = string.Empty;

    public void StartTryoutTest() => StartTryoutTest("tryout");

    public void StartTextureTest() => StartTryoutTest("texture");

    public void StartTattooTest() => StartTryoutTest("tattoo");

    private void StartTryoutTest(string kind)
    {
        if (!CanStartTest($"[Sorcha {kind}]", kind))
            return;

        tryoutTestKind = kind;
        tryoutTestChoseVersion = false;
        tryoutTestSkipsUpdate = kind == "dawntrail";
        tryoutTestStarted = Stopwatch.GetTimestamp();
        if (kind == "tattoo")
        {
            tryoutTestPage = xma.GetJsonAsync($"/modid/{TattooTestModId}?json=true", CancellationToken.None);
            Trace("test.tattoo.start", true, $"Reading mod {TattooTestModId}'s page from XIV Mod Archive.");
            chatGui.Print("[Sorcha tattoo] Downloading a tattoo's loose texture from XIV Mod Archive, building and previewing it, then deleting it again.");
            tryoutTestStep = TryoutTestStep.ReadingPage;
            return;
        }

        tryoutTestName = TryoutTestPrefix + Guid.NewGuid().ToString("N")[..8];
        try
        {
            // A small test-only write on the framework thread; the player never waits on it.
            tryoutTestEntry = kind switch
            {
                "texture" => WriteTextureTestEntry(tryoutTestName),
                "dawntrail" => WriteDawntrailTestEntry(tryoutTestName),
                _ => WriteTryoutTestEntry(tryoutTestName),
            };
        }
        catch (Exception exception)
        {
            DeleteTryoutTestFiles();
            FinishTryoutTest(false, $"The test package could not be written ({exception.GetType().Name}).");
            return;
        }
        online.SetTestEntry(tryoutTestEntry);
        Trace($"test.{kind}.start", true, kind switch
        {
            "texture" => "Opening the studio before trying a generated loose texture.",
            "dawntrail" => "Opening the studio before trying a generated mod made before Dawntrail.",
            _ => "Opening the studio before trying a generated online mod.",
        });
        chatGui.Print($"[Sorcha {kind}] Installing a small test mod from the Tattoos part's XIV Mod Archive tab, then deleting it again.");
        Open();
        tryoutTestStep = TryoutTestStep.WaitingForStudio;
    }

    private void AdvanceTryoutTest()
    {
        if (tryoutTestStep == TryoutTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(tryoutTestStarted) > (tryoutTestKind switch { "tattoo" => TattooTestLimit, "dawntrail" => DawntrailTestLimit, _ => TryoutTestLimit }))
        {
            FailTryoutTest($"Timed out. {actionStatus}");
            return;
        }

        switch (tryoutTestStep)
        {
            case TryoutTestStep.ReadingPage:
                if (tryoutTestPage is not { IsCompleted: true } page)
                    return;
                tryoutTestPage = null;
                if (!page.IsCompletedSuccessfully || XmaSearch.ReadMod(page.Result) is not { } listed || !OnlineLibrary.TakesLooseTextures(listed))
                {
                    FailTryoutTest(page.IsCompletedSuccessfully
                        ? "The mod page did not map to a tattoo with a file hosted by XIV Mod Archive."
                        : $"The mod page could not be read: {page.Exception?.GetBaseException().GetType().Name}.");
                    return;
                }
                // Its own id and folder, so the player's copy of the mod, its file and its record stay untouched.
                var testMod = listed with { Id = $"test-{listed.Id}" };
                var title = OnlineCatalog.DisplayText(testMod.Name);
                var folder = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "tryout-test");
                tryoutTestName = TattooBuilder.ModName(title, null);
                tryoutTestEntry = new OnlineEntry(testMod, title, folder, Path.Combine(folder, "packages", testMod.Id, testMod.File.Name), false,
                    new PackageReport(PackageKind.Unsupported, string.Empty, [], null, "Not downloaded yet."), null);
                preview.Refresh();
                if (preview.Mods.Any(mod => mod.Name.StartsWith(title, StringComparison.OrdinalIgnoreCase)))
                {
                    // The test deletes the mod it installs, by name.
                    tryoutTestEntry = null;
                    FinishTryoutTest(false, "This tattoo is already installed. Remove it in Penumbra first: the test deletes what it installs.");
                    return;
                }
                // The mod's own public listing: it says under which of the list's body and race filters a player finds it.
                Trace("test.tattoo.page", true, $"Mod page read: XIV Mod Archive hosts a {Path.GetExtension(testMod.File.Name).ToLowerInvariant()} file for it, listed for {(testMod.BaseModel.Length > 0 ? testMod.BaseModel : "no body")} and {(testMod.Races.Length > 0 ? string.Join(", ", testMod.Races) : "no race")}.");
                online.SetTestEntry(tryoutTestEntry);
                Open();
                tryoutTestStep = TryoutTestStep.WaitingForStudio;
                break;

            case TryoutTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || pluginInterface.UiBuilder.FrameCount < studioSettledFrame || online.IsLoading)
                    return;
                (selectedSection, selectedCategory) = AppearanceNavigation.Locate(ModCategory.Tattoos);
                SelectCategory();
                tryoutTestStep = TryoutTestStep.WaitingForBareBody;
                break;

            case TryoutTestStep.WaitingForBareBody:
                // A player clicks once Tattoos shows the body without its outfit, so a built tattoo covers every skin
                // texture the bare body loads (SorchaWindow.BareBody.cs). Clicking on the frame Tattoos opened would build
                // it for the dressed body, which can load fewer skin textures (an Au Ra with The Body SE: 2 dressed, 3 bare).
                if (glamourer.IsBare != WantsBareBody || pluginInterface.UiBuilder.FrameCount < actorChangedFrame + VisibleFilesSettleFrames)
                    return;
                // A real tattoo's races may leave it out under the list's race filter; the generated entries fit any.
                if (tryoutTestKind != "tattoo" && !CurrentPartCards().Mods.Any(card => card.Online?.Mod.Key == tryoutTestEntry!.Mod.Key))
                {
                    FailTryoutTest("The generated entry was not in the Tattoos list.");
                    return;
                }
                if (!RunOnlineAction(tryoutTestEntry!) || tryout is null)
                {
                    FailTryoutTest($"Clicking the card did not start a tryout: {actionStatus}");
                    return;
                }
                tryoutTestClicked = Stopwatch.GetTimestamp();
                Trace($"test.{tryoutTestKind}.clicked", true, "The card started a tryout.");
                tryoutTestStep = TryoutTestStep.WaitingForTryout;
                break;

            case TryoutTestStep.WaitingForTryout:
                if (tryout is not null)
                    return;
                var waited = Stopwatch.GetElapsedTime(tryoutTestClicked).TotalMilliseconds;
                if (FindTryoutTestMod() is not { } mod)
                {
                    if (!TryTattooVersion())
                        FailTryoutTest($"The tryout ended without the mod installed: {actionStatus}");
                    return;
                }
                var place = preview.LibraryPath(mod);
                // Penumbra names a real mod's place after its own rules; the generated names pass through unchanged.
                if (tryoutTestKind == "tattoo" ? place?.StartsWith(TryoutFolder + "/", StringComparison.Ordinal) != true : place != $"{TryoutFolder}/{tryoutTestName}")
                {
                    FailTryoutTest($"The mod was not filed under {TryoutFolder} in Penumbra (found {(place is null ? "no place" : place.StartsWith(TryoutFolder + "/", StringComparison.Ordinal) ? "a different name" : "another folder")}).");
                    return;
                }
                if (!IsPreviewed(mod) || !IsSelectedMod(selectedModDirectory, mod.Directory))
                {
                    FailTryoutTest($"The installed mod was not previewed: {actionStatus}");
                    return;
                }
                tryoutTestDetail = $"installed and previewed in {waited:F0} ms";
                Trace($"test.{tryoutTestKind}.installed", true, $"{tryoutTestKind switch { "tryout" => "Checked", "dawntrail" => "Installed as it came, without the Dawntrail update", _ => "Built from a loose texture" }}, installed, filed under {TryoutFolder} and previewed {waited:F0} ms after the click.");
                if (tryoutTestKind == "dawntrail")
                {
                    StartDawntrailTestUpdate(mod);
                    break;
                }
                if (tryoutTestKind == "tryout")
                {
                    if (ClickTryoutTestOff(mod))
                        ClickTryoutTestOnAndRemove(mod);
                    break;
                }
                // Chest gear hides a body tattoo, and the bare body may ask for skin textures the dressed one did not:
                // the game's own invisible chest piece bares it for the check below and for a recording.
                var bare = glamourer.ItemsFor(ModCategory.Chest, "Emperor's New Robe").FirstOrDefault(item => item.Slot == Glamourer.Api.Enums.ApiEquipSlot.Body);
                var bared = bare is not null && glamourer.Preview(bare);
                preview.InvalidateVisibleFiles();
                Trace($"test.{tryoutTestKind}.bared", true, bared ? "The chest was bared after the build." : "The chest could not be bared; the dressed character is checked.");
                tryoutTestInstalled = Stopwatch.GetTimestamp();
                tryoutTestStep = TryoutTestStep.WaitingForTexture;
                break;

            case TryoutTestStep.WaitingForTexture:
                if (preview.NeedsVisibleFiles)
                    return;
                if (FindTryoutTestMod() is not { } built)
                {
                    FailTryoutTest("The built mod left Penumbra before its texture was checked.");
                    return;
                }
                var shown = preview.VisibleFiles is { } files && files.TryGetValue(built.Directory, out var count) ? count : 0;
                // Held a moment with the tattoo on, so a recording shows it.
                if (shown == 0 || Stopwatch.GetElapsedTime(tryoutTestInstalled) < TextureHold)
                {
                    if (shown > 0)
                        return;
                    if (Stopwatch.GetElapsedTime(tryoutTestInstalled) < TextureShownLimit)
                        preview.InvalidateVisibleFiles();
                    else
                        FailTryoutTest("The built texture is not among the files on the character: the pack does not redirect its skin texture.");
                    return;
                }
                // The next tattoo must find the bare skin this pack kept, or it would be laid over this tattoo.
                var skin = preview.BodySkinTextures(brio.Actor);
                var uncovered = skin.Count(texture => TattooBuilder.SkinUnder(texture.ActualPath) == texture.ActualPath);
                if (skin.Count == 0 || uncovered > 0)
                {
                    FailTryoutTest(skin.Count == 0 ? "The body skin texture was not found again with the built tattoo on."
                        : $"{uncovered} of the {skin.Count} body skin textures now on the character do not come from the built pack, or it did not keep the skin it was laid over.");
                    return;
                }
                // Measured with the visible files: on the skin it was built for, the pack must not be flagged.
                if (staleTattoos.Contains(built.Directory))
                {
                    FailTryoutTest("Current look flagged the tattoo as made for another skin on the skin it was just built for.");
                    return;
                }
                // File names with their digits masked: which kinds of skin texture were found, not whose.
                var kinds = string.Join(", ", skin.Select(texture => new string([.. Path.GetFileName(texture.GamePath).Select(character => char.IsAsciiDigit(character) ? '#' : character)])).Distinct());
                Trace($"test.{tryoutTestKind}.shown", true, $"{shown} built texture(s) are among the files on the character ({kinds}), each with its bare skin kept for the next tattoo.");
                // Another race draws other skin files, which the pack does not redirect: Current look must flag it.
                if (glamourer.ControlsFor(ModCategory.Body).FirstOrDefault(control => control.Field == "Race") is not { } race
                    || race.Choices.FirstOrDefault(choice => choice.Value != glamourer.GetValue(race)) is not { } otherRace
                    || !PreviewNative(race, otherRace.Value))
                {
                    FailTryoutTest($"The race could not be changed to check the tattoo's flag: {actionStatus}");
                    return;
                }
                tryoutTestStep = TryoutTestStep.WaitingForStale;
                break;

            case TryoutTestStep.WaitingForStale:
                if (preview.NeedsVisibleFiles)
                    return;
                if (FindTryoutTestMod() is not { } changed || !staleTattoos.Contains(changed.Directory))
                {
                    FailTryoutTest("After a race change, Current look did not flag the tattoo as made for another skin.");
                    return;
                }
                // Undo puts the race back, and with it the skin the tattoo was built for.
                if (!UndoLastStep())
                {
                    FailTryoutTest($"Undo did not take the race change back: {actionStatus}");
                    return;
                }
                tryoutTestStep = TryoutTestStep.WaitingForStaleCleared;
                break;

            case TryoutTestStep.WaitingForStaleCleared:
                if (preview.NeedsVisibleFiles)
                    return;
                if (FindTryoutTestMod() is not { } restored || staleTattoos.Contains(restored.Directory))
                {
                    FailTryoutTest("With the race undone, the tattoo stayed flagged as made for another skin.");
                    return;
                }
                Trace($"test.{tryoutTestKind}.stale", true, "Flagged as made for another skin after a race change, and no longer once Undo put the race back.");
                // For a recording: the back with the tattoo, then the back and the front without it.
                brio.Rotate(MathF.PI);
                Trace($"test.{tryoutTestKind}.view", true, "Turned around: the back, with the tattoo.");
                tryoutTestInstalled = Stopwatch.GetTimestamp();
                tryoutTestStep = TryoutTestStep.ShowingBack;
                break;

            case TryoutTestStep.ShowingBack:
                if (Stopwatch.GetElapsedTime(tryoutTestInstalled) < ViewHold)
                    return;
                if (FindTryoutTestMod() is not { } backed || !ClickTryoutTestOff(backed))
                {
                    if (tryoutTestStep != TryoutTestStep.Idle)
                        FailTryoutTest("The built mod left Penumbra while it was shown.");
                    return;
                }
                Trace($"test.{tryoutTestKind}.view", true, "The back, without the tattoo.");
                tryoutTestInstalled = Stopwatch.GetTimestamp();
                tryoutTestStep = TryoutTestStep.ShowingBackOff;
                break;

            case TryoutTestStep.ShowingBackOff:
                if (Stopwatch.GetElapsedTime(tryoutTestInstalled) < ViewHold)
                    return;
                brio.Rotate(MathF.PI);
                Trace($"test.{tryoutTestKind}.view", true, "Turned back: the front, without the tattoo.");
                tryoutTestInstalled = Stopwatch.GetTimestamp();
                tryoutTestStep = TryoutTestStep.ShowingFrontOff;
                break;

            case TryoutTestStep.ShowingFrontOff:
                if (Stopwatch.GetElapsedTime(tryoutTestInstalled) < ViewHold)
                    return;
                if (FindTryoutTestMod() is not { } front)
                {
                    FailTryoutTest("The built mod left Penumbra while it was shown.");
                    return;
                }
                ClickTryoutTestOnAndRemove(front);
                break;

            case TryoutTestStep.WaitingForRemoval:
                if (pluginInterface.UiBuilder.FrameCount % ArrivalTestPollFrames != 0)
                    return;
                preview.Refresh();
                if (FindTryoutTestMod() is not null)
                    return;
                if (tryoutLedger.Contains(tryoutTestDirectory))
                {
                    FailTryoutTest("The deleted tryout stayed in the record of installed tryouts.");
                    return;
                }
                Close();
                tryoutTestStep = TryoutTestStep.WaitingForExit;
                break;

            case TryoutTestStep.WaitingForUpdate:
                AdvanceDawntrailTestUpdate();
                break;

            case TryoutTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                DeleteTryoutTestFiles();
                if (tryoutTestKind == "dawntrail" && StartDawntrailLibraryCheck())
                {
                    tryoutTestStep = TryoutTestStep.CheckingLibrary;
                    break;
                }
                FinishTryoutTest(tryoutTestKind != "dawntrail", $"One click {tryoutTestDetail}; filed under {TryoutFolder}; Remove from Penumbra refused outside that folder, then deleted it from the preview and Penumbra."
                    + (tryoutTestKind == "dawntrail" ? " The game's sample hair material could not be read, so the installed mods were not checked." : string.Empty));
                break;

            case TryoutTestStep.CheckingLibrary:
                if (DawntrailLibraryResult() is not { } library)
                    return;
                FinishTryoutTest(library.Passed, $"One click {tryoutTestDetail}; filed under {TryoutFolder}; Remove from Penumbra refused outside that folder, then deleted it from the preview and Penumbra; {library.Detail}.");
                break;
        }
    }

    // The second click: off. False after failing the test.
    private bool ClickTryoutTestOff(ModChoice mod)
    {
        // The tattoo test's entry was listed before its file was downloaded; the card a player sees is renewed then.
        if (tryoutTestEntry is { Downloaded: false } pending)
        {
            tryoutTestEntry = pending with { Downloaded = true, Package = ModPackage.Inspect(pending.PackagePath, looseTextures: true) };
            online.SetTestEntry(tryoutTestEntry);
        }
        if (!RunOnlineAction(tryoutTestEntry!) || IsPreviewed(mod))
        {
            FailTryoutTest($"A second click did not remove the mod from the preview: {actionStatus}");
            return false;
        }
        return true;
    }

    // The third click (on again from the installed copy), then Remove from Penumbra through the button's own two steps.
    private void ClickTryoutTestOnAndRemove(ModChoice mod)
    {
        var again = Stopwatch.GetTimestamp();
        if (!RunOnlineAction(tryoutTestEntry!) || tryout is not null || !IsPreviewed(mod))
        {
            FailTryoutTest($"A third click did not preview the installed mod at once: {actionStatus}");
            return;
        }
        tryoutTestDetail += $", previewed again in {Stopwatch.GetElapsedTime(again).TotalMilliseconds:F0} ms without reinstalling";
        Trace($"test.{tryoutTestKind}.again", true, $"Removed by a click, then previewed again in {Stopwatch.GetElapsedTime(again).TotalMilliseconds:F0} ms without a second install.");

        tryoutTestDirectory = mod.Directory;
        if (!tryoutLedger.Contains(mod.Directory))
        {
            FailTryoutTest("The installed tryout was not recorded as installed by Sorcha.");
            return;
        }
        if (!preview.MoveInLibrary(mod, string.Empty) || ArmTryoutRemoval(mod) || !preview.MoveInLibrary(mod, TryoutFolder))
        {
            FailTryoutTest("Remove was not refused while the mod was outside the tryouts folder.");
            return;
        }
        if (!ArmTryoutRemoval(mod) || !RemoveTryout(mod.Directory) || IsPreviewed(mod))
        {
            FailTryoutTest($"Remove from Penumbra did not delete the previewed tryout: {actionStatus}");
            return;
        }
        Trace($"test.{tryoutTestKind}.remove", true, "Remove was refused outside the tryouts folder, then took the mod out of the preview and asked Penumbra to delete it.");
        tryoutTestStep = TryoutTestStep.WaitingForRemoval;
    }

    // The tattoo test's first click downloaded a file that holds several textures, which a player chooses from in the
    // card's details: tries one that names itself an overlay, else the first. True when that tryout started.
    private bool TryTattooVersion()
    {
        if (tryoutTestKind != "tattoo" || tryoutTestChoseVersion || tryoutTestEntry is not { } entry || !File.Exists(entry.PackagePath))
            return false;
        var report = ModPackage.Inspect(entry.PackagePath, looseTextures: true);
        if (report.Kind != PackageKind.Textures || report.Variants.Count < 2)
            return false;
        tryoutTestChoseVersion = true;
        var variant = report.Variants.FirstOrDefault(candidate => candidate.Label.Contains("overlay", StringComparison.OrdinalIgnoreCase)
            || candidate.Label.Contains("transparent", StringComparison.OrdinalIgnoreCase)) ?? report.Variants[0];
        tryoutTestEntry = entry with { Downloaded = true, Package = report };
        online.SetTestEntry(tryoutTestEntry);
        tryoutTestName = TattooBuilder.ModName(entry.Title, variant.Label);
        // The creator's own file names, cut short: they show what the versions list offers and what was left out.
        static string Short(string label) => OnlineCatalog.DisplayText(label.Length > 40 ? label[..40] : label);
        Trace("test.tattoo.version", true, $"The file holds {report.Variants.Count} textures ({string.Join(" | ", report.Variants.Select(candidate => Short(candidate.Label)))}); trying \"{Short(variant.Label)}\".");
        tryoutTestClicked = Stopwatch.GetTimestamp();
        return StartTryout(tryoutTestEntry, variant);
    }

    private ModChoice? FindTryoutTestMod()
        => preview.Mods.FirstOrDefault(mod => mod.Name == tryoutTestName);

    private void FailTryoutTest(string detail)
    {
        CancelTryout();
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        DeleteTryoutTestFiles();
        preview.Refresh();
        var removed = FindTryoutTestMod() is not { } mod || preview.RemoveFromLibrary(mod);
        FinishTryoutTest(false, cleaned && removed
            ? detail
            : $"{detail} Cleanup also failed; use Exit, and delete the mod named \"{TryoutTestPrefix.Trim()}\" in Penumbra if it is listed.");
    }

    private void FinishTryoutTest(bool passed, string detail)
    {
        tryoutTestSkipsUpdate = false;
        Trace($"test.{tryoutTestKind}.finish", passed, detail);
        chatGui.Print($"[Sorcha {tryoutTestKind}] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        tryoutTestPage = null;
        tryoutTestStep = TryoutTestStep.Idle;
    }

    // The bundle under Sorcha's config folder (tryout-test) and the entry that lists it. The modpack inside is the
    // arrival test's empty package, so installing it changes nothing in the game.
    private OnlineEntry WriteTryoutTestEntry(string name)
    {
        var directory = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "tryout-test");
        Directory.CreateDirectory(directory);
        var modpack = WriteArrivalTestPackage(name);
        arrivalTestPackage = null;
        var bundle = Path.Combine(directory, name + ".zip");
        try
        {
            using (var archive = ZipFile.Open(bundle, ZipArchiveMode.Create))
                archive.CreateEntryFromFile(modpack, $"{name}/{name}.pmp");
        }
        finally
        {
            File.Delete(modpack);
        }
        return TryoutTestEntry(name, directory, bundle);
    }

    // A .zip like many tattoos': a transparent overlay texture in a body's folder, beside its normal map, which must be
    // left out so that one click is enough. The overlay is 256 x 256 with one opaque square.
    private OnlineEntry WriteTextureTestEntry(string name)
    {
        var directory = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "tryout-test");
        Directory.CreateDirectory(directory);
        const int side = 256;
        var pixels = new byte[side * side * 4];
        for (var y = 96; y < 160; y++)
        {
            for (var x = 96; x < 160; x++)
            {
                var index = (y * side + x) * 4;
                (pixels[index], pixels[index + 1], pixels[index + 2], pixels[index + 3]) = (40, 40, 200, 255);
            }
        }
        var texture = TattooBuilder.RgbaTex(pixels, side, side);
        var bundle = Path.Combine(directory, name + ".zip");
        using (var archive = ZipFile.Open(bundle, ZipArchiveMode.Create))
        {
            foreach (var entry in new[] { $"{name}/TBSE/Overlay.tex", $"{name}/TBSE/Overlay_n.tex" })
            {
                using var stream = archive.CreateEntry(entry).Open();
                stream.Write(texture);
            }
        }
        return TryoutTestEntry(name, directory, bundle);
    }

    private static OnlineEntry TryoutTestEntry(string name, string directory, string bundle)
    {
        var bytes = new FileInfo(bundle).Length;
        string sha256;
        using (var stream = File.OpenRead(bundle))
            sha256 = Convert.ToHexStringLower(SHA256.HashData(stream));
        var mod = new OnlineMod(ModSources.XivModArchive, TryoutTestId, "https://www.xivmodarchive.com/", name, "Sorcha", "1.0", "Tattoo", string.Empty, [], "Unisex",
            DateOnly.FromDateTime(DateTime.UtcNow), ModCategory.Tattoos, new OnlineFile(Path.GetFileName(bundle), bytes, sha256));
        return new OnlineEntry(mod, name, directory, bundle, true, ModPackage.Inspect(bundle, looseTextures: true), null);
    }

    private void DeleteTryoutTestFiles()
    {
        online.SetTestEntry(null);
        if (tryoutTestEntry is not { } entry)
            return;
        tryoutTestEntry = null;
        try
        {
            if (entry.PackagePath.Length > 0)
                File.Delete(entry.PackagePath);
            var unpacked = OnlineLibrary.UnpackedFolder(entry);
            if (Directory.Exists(unpacked))
                Directory.Delete(unpacked, true);
            // The tattoo test's download.
            var packages = Path.Combine(entry.Folder, "packages");
            if (Directory.Exists(packages))
                Directory.Delete(packages, true);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not delete its tryout test files ({ErrorType}).", exception.GetType().Name);
        }
    }
}
