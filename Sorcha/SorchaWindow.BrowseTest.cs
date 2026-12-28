using System.Diagnostics;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// /sorcha test browse: opens the studio and visits every section and part the way the navigation buttons do, on its
// Installed tab (tests never search XIV Mod Archive, so its tab would draw no cards), then Current look and
// Saved looks, twice: the first pass pays one-time costs (first draw of each panel, first thumbnail loads), the second shows what every later
// visit costs. It times every frame Sorcha draws on the way. A stop whose slowest frame passes SlowDrawMilliseconds is
// traced; one that passes DroppedFrameMilliseconds fails the test. Every stop also checks the outfit
// (SorchaWindow.BareBody.cs): hidden on Body, Tattoos and Piercings unless the player shows it, worn
// everywhere else, and never part of the look. Leaving Tattoos runs the same put-back as the shirt icon. The list's
// scrollbar must not flip on and off at any stop (StableScroll). Record it with tools\Record-Sorcha.ps1 -Test browse
// to see camera moves and card loading between stops.
internal sealed partial class SorchaWindow
{
    private enum BrowseTestStep
    {
        Idle,
        WaitingForStudio,
        Browsing,
        WaitingForClose,
    }

    // Half a second per stop: long enough for thumbnails to start loading and the camera to settle, including a
    // full-body glide from a close-up and its correction (15 + 2 + 8 frames, BrioPreview.Camera.cs).
    private const ulong BrowseHoldFrames = 30;
    private const double SlowDrawMilliseconds = 8;
    // Two frames at 60 fps: a player sees a stutter.
    private const double DroppedFrameMilliseconds = 33;

    private BrowseTestStep browseTestStep;
    private ulong browseTestDeadline;
    private ulong browseTestNextFrame;
    private readonly List<(string Name, Action Select)> browseStops = [];
    private int browseStopIndex;
    private double browseStopSlowest;
    // Slowest frame of each pass: [0] first visits, [1] repeat visits.
    private readonly (string Name, double Milliseconds)[] browseSlowest = new (string, double)[2];
    // Frames left out because a full (generation 2) garbage collection ran during them: after a hot reload the old
    // plugin's code is collected, and such a pause can take 47 ms inside an otherwise 3 ms draw. Smaller
    // collections stay in the measurement, since a player feels those too.
    private int browseCollectedFrames;
    // The look's gear when browsing started; browsing changes nothing, so every stop must still capture it.
    private JToken? browseLookGear;
    // The scrolling areas' rapid flips when the stop began.
    private int browseStopFlips;
    // Bytes the draw allocated on the render thread: in the stop so far, and per frame on repeat visits (the steady state
    // a player sits in), which sets how often the garbage collector pauses a frame.
    private long browseStopBytes;
    private long browseStopFrames;
    private (string Name, double BytesPerFrame) browseMostAllocating;
    private long browseRepeatBytes;
    private long browseRepeatFrames;

    public void StartBrowseTest()
    {
        if (!CanStartTest("[Sorcha browse]", "browse"))
            return;

        browseTestStep = BrowseTestStep.WaitingForStudio;
        browseTestDeadline = pluginInterface.UiBuilder.FrameCount + PresentationTestTimeoutFrames;
        Array.Clear(browseSlowest);
        browseCollectedFrames = 0;
        browseMostAllocating = default;
        browseRepeatBytes = browseRepeatFrames = 0;
        Trace("test.browse.start", true, "Navigation and draw-cost test started.");
        Open();
    }

    // Times the frame while the browse test runs; Draw (SorchaWindow.Audit.cs) calls it on every frame.
    private void DrawTimedForBrowse()
    {
        if (browseTestStep != BrowseTestStep.Browsing)
        {
            DrawFrame();
            return;
        }
        var collections = GC.CollectionCount(2);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        DrawFrame();
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        browseStopBytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
        browseStopFrames++;
        if (GC.CollectionCount(2) != collections)
            browseCollectedFrames++;
        else
            browseStopSlowest = Math.Max(browseStopSlowest, elapsed);
    }

    private void AdvanceBrowseTest()
    {
        if (browseTestStep == BrowseTestStep.Idle)
            return;

        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame > browseTestDeadline)
        {
            FailBrowseTest("Timed out while browsing.");
            return;
        }

        switch (browseTestStep)
        {
            case BrowseTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame)
                    return;
                if (!glamourer.TryCaptureState(out var look))
                {
                    FailBrowseTest($"The look could not be read before browsing: {glamourer.Status}");
                    return;
                }
                browseLookGear = JObject.Parse(look)["Equipment"];
                BuildBrowseStops();
                // Every stop holds BrowseHoldFrames; the margin covers the camera glides and the closing fade.
                browseTestDeadline = frame + (ulong)browseStops.Count * (BrowseHoldFrames + 5) + PresentationTestTimeoutFrames;
                browseStopIndex = -1;
                browseTestStep = BrowseTestStep.Browsing;
                NextBrowseStop(frame);
                break;

            case BrowseTestStep.Browsing:
                if (frame < browseTestNextFrame)
                    return;
                var stop = browseStops[browseStopIndex].Name;
                var pass = browseStopIndex < browseStops.Count / 2 ? 0 : 1;
                if (browseStopSlowest > browseSlowest[pass].Milliseconds)
                    browseSlowest[pass] = (stop, browseStopSlowest);
                if (pass == 1 && browseStopFrames > 0)
                {
                    browseRepeatBytes += browseStopBytes;
                    browseRepeatFrames += browseStopFrames;
                    if (browseStopBytes / (double)browseStopFrames > browseMostAllocating.BytesPerFrame)
                        browseMostAllocating = (stop, browseStopBytes / (double)browseStopFrames);
                }
                // Category changes glide the camera to their framing; it must have arrived within the hold.
                if (brio.IsCameraGliding)
                {
                    FailBrowseTest($"The camera was still moving to the {stop} framing after {BrowseHoldFrames} frames.");
                    return;
                }
                if (browseStopSlowest > DroppedFrameMilliseconds)
                {
                    FailBrowseTest($"Drawing {stop} took {browseStopSlowest:0.0} ms in one frame.");
                    return;
                }
                if (BrowseOutfitProblem() is { } outfitProblem)
                {
                    FailBrowseTest($"{stop}: {outfitProblem}");
                    return;
                }
                if (ScrollFlips() != browseStopFlips)
                {
                    FailBrowseTest($"{stop}: a scrollbar turned on and off within a few frames ({ScrollFlips() - browseStopFlips} time(s)), so the list jumped between two layouts.");
                    return;
                }
                if (browseStopSlowest > SlowDrawMilliseconds)
                    Trace("test.browse.slow", true, $"{stop}: slowest frame {browseStopSlowest:0.0} ms.");
                if (browseStopIndex + 1 < browseStops.Count)
                {
                    NextBrowseStop(frame);
                    return;
                }
                if (CheckGearSlots() is { } slotProblem)
                {
                    FailBrowseTest(slotProblem);
                    return;
                }
                if (CheckBodyRows() is { } bodyProblem)
                {
                    FailBrowseTest(bodyProblem);
                    return;
                }
                Close();
                browseTestStep = BrowseTestStep.WaitingForClose;
                break;

            case BrowseTestStep.WaitingForClose:
                if (isOpen || ExitFadeOpacity > 0f)
                    return;
                FinishBrowseTest(true, $"Visited {browseStops.Count / 2} stops twice; slowest frame {browseSlowest[0].Milliseconds:0.0} ms on first visits ({browseSlowest[0].Name}), {browseSlowest[1].Milliseconds:0.0} ms on repeat visits ({browseSlowest[1].Name}); {browseRepeatBytes / (double)Math.Max(1, browseRepeatFrames) / 1024:0.0} KB allocated per frame on repeat visits, most at {browseMostAllocating.Name} ({browseMostAllocating.BytesPerFrame / 1024:0.0} KB); {browseCollectedFrames} frame(s) with a full garbage collection left out.");
                break;
        }
    }

    private string? BrowseOutfitProblem()
    {
        if (bareBodyFailed)
            return glamourer.Status;
        if (glamourer.IsBare != WantsBareBody)
            return WantsBareBody ? "the outfit was not hidden." : "the outfit was still hidden.";
        if (glamourer.HasLookChanges || !glamourer.TryCaptureState(out var look) || !JToken.DeepEquals(JObject.Parse(look)["Equipment"], browseLookGear))
            return "hiding or showing the outfit changed the look.";
        return null;
    }

    // Each stop does what its navigation button does (Panels.cs), so the draw path is the player's.
    private void BuildBrowseStops()
    {
        browseStops.Clear();
        for (var section = 0; section < AppearanceNavigation.AppearanceSections.Length; section++)
        {
            var children = AppearanceNavigation.AppearanceSections[section].Children;
            for (var category = 0; category < children.Length; category++)
            {
                var (sectionIndex, categoryIndex) = (section, category);
                var name = $"{AppearanceNavigation.AppearanceSections[section].Name} / {children[category].Name}";
                browseStops.Add((name, () => SelectBrowseStop(sectionIndex, categoryIndex)));
            }
        }
        browseStops.Add(("Current look", OpenCurrentLook));
        browseStops.Add(("Saved looks", SelectLooksStop));
        browseStops.AddRange(browseStops.Select(stop => (stop.Name + " again", stop.Select)).ToArray());
    }

    // Current look must have a row for every body mod the character's body was read from, in the look or in the collection.
    private string? CheckBodyRows()
    {
        var body = CurrentBody;
        var stack = CurrentStackNow();
        if (body.Mods.FirstOrDefault(mod => !IsPreviewed(mod) && !(stack.Bodies.Contains(mod) && stack.Groups.Any(group => group.Section == BodySection))) is { } missing)
            return $"Current look has no row for the body mod {missing.Name}.";
        Trace("test.browse.body", true, $"The body is {(body.Label.Length > 0 ? body.Label : "unknown")}, read from {body.Mods.Length} mod(s); Current look shows {stack.Bodies.Length} on in Penumbra.");
        return null;
    }

    // The slots of XIV Mod Archive gear cards (GearSlots) against the game's English item names: the invisible set by
    // its names must give Chest and Feet, and real affects texts from XMA are traced with what they gave.
    private string? CheckGearSlots()
    {
        if (glamourer.GearNames is not { Count: > 0 } names)
            return "The game's English item names did not load while the studio was open.";
        var invisible = names.Find("the_emperors_new_robe, The Emperor's New Boots");
        if (invisible != (ModCategory.Chest | ModCategory.Feet))
            return $"The Emperor's New Robe and Boots gave the slots \"{GearSlots.Describe(invisible)}\" instead of Chest, Feet.";
        string[] samples = ["Amaurotine Ring of Aiming [BOTH]", "Leather Choker Series", "toad head", "Tail 1, Whalaqee Bracelet",
            "Urban Coat, Rebel Coat, Urban Boots, Rebel Boots, Boulevardier's Hat, Quaintrelle's Hat, The Emperor", "claws of the beast"];
        var found = samples.Select(sample => $"{sample}: {(GearSlots.Describe(names.Find(sample)) is { Length: > 0 } slots ? slots : "none")}");
        Trace("test.browse.slots", true, $"{names.Count} English item names; {string.Join("; ", found)}.");
        return null;
    }

    private void SelectLooksStop()
    {
        selectedSection = LooksSection;
        resetOptionsScroll = true;
    }

    private void SelectBrowseStop(int section, int category)
    {
        selectedSection = section;
        selectedCategory = category;
        SelectCategory();
        partTab = PartTab.Installed;
    }

    private void NextBrowseStop(ulong frame)
    {
        browseStopIndex++;
        browseStopSlowest = 0;
        browseStopBytes = browseStopFrames = 0;
        browseStopFlips = ScrollFlips();
        browseStops[browseStopIndex].Select();
        browseTestNextFrame = frame + BrowseHoldFrames;
    }

    private int ScrollFlips() => optionsScroll.RapidFlips + detailsScroll.RapidFlips;

    private void FailBrowseTest(string detail)
    {
        var cleaned = RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishBrowseTest(false, cleaned ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishBrowseTest(bool passed, string detail)
    {
        Trace("test.browse.finish", passed, detail);
        chatGui.Print($"[Sorcha browse] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        browseTestStep = BrowseTestStep.Idle;
    }
}
