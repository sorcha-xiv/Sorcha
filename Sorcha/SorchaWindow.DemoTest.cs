using System.Diagnostics;

namespace Sorcha;

// /sorcha test demo: a slow walk through the studio for the README's recording (tools\Record-Sorcha.ps1 -Test demo).
// It opens the studio and previews a few hairstyles, then outfits, then emotes, each held long enough to look at, and
// leaves through Exit so the recording ends on the character's own look. Every preview goes through the player's path
// (the card click, then its preview icon), and the part's previous preview comes off first, so one mod per part shows.
// An emote must be playing when its hold ends. Headgear is hidden first, a look change Exit undoes, so the hairstyles
// show. The fixtures fit a male Au Ra in the male body most outfit mods use.
// It refuses to start while a saved look is worn, since the studio would then edit that look and show its name.
// Nothing is printed until the end, so the chat shown in the studio stays as it was for the recording.
internal sealed partial class SorchaWindow
{
    private enum DemoTestStep
    {
        Idle,
        WaitingForStudio,
        Holding,
        WaitingForExit,
        HoldingAfterExit,
    }

    // Each part's mods by name fragment (FindTestMod), in the order shown, and how long each preview is held: an emote
    // needs time to play through its moves.
    private static readonly (string Part, string[] Mods, TimeSpan Hold)[] DemoParts =
    [
        ("hair", ["Jae Cut for Male Au Ra", "Ronin M AuRa", "Sampo - An HSR Hair"], TimeSpan.FromSeconds(2.5)),
        ("clothes", ["FF7 Remake Cloud Outfit", "Yuito Outfit", "Raykie's Dad Vibes"], TimeSpan.FromSeconds(3)),
        ("emote", ["Hips Don't Lie", "Magic Reading", "Kirby theme trumpet"], TimeSpan.FromSeconds(4)),
    ];
    private static readonly TimeSpan DemoTestLimit = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan DemoEdgeHold = TimeSpan.FromSeconds(2);

    private sealed record DemoStop(string Name, Func<string?> Act, TimeSpan Hold, Func<string?> Check);

    private DemoTestStep demoTestStep;
    private long demoTestStarted;
    private long demoTestStopStarted;
    private TimeSpan demoTestHold;
    private DemoStop[] demoStops = [];
    private int demoStop;

    public void StartDemoTest()
    {
        if (wear.WornRecipeId is not null)
        {
            chatGui.Print("[Sorcha demo] FAIL - A saved look is worn; take it off first (/sorcha takeoff).");
            Trace("test.demo.finish", false, "A saved look is worn; take it off first (/sorcha takeoff).");
            return;
        }
        if (!CanStartTest("[Sorcha demo]", "demo"))
            return;
        Trace("test.demo.start", true, "Opening the studio to preview hairstyles, outfits and emotes at a readable pace.");
        Open();
        demoTestStep = DemoTestStep.WaitingForStudio;
        demoTestStarted = Stopwatch.GetTimestamp();
    }

    private void AdvanceDemoTest()
    {
        if (demoTestStep == DemoTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(demoTestStarted) > DemoTestLimit)
        {
            FailDemoTest($"Timed out ({demoTestStep}, stop {demoStop}).");
            return;
        }

        switch (demoTestStep)
        {
            case DemoTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || pluginInterface.UiBuilder.FrameCount < studioSettledFrame)
                    return;
                if (!brio.IsActorInView)
                {
                    FailDemoTest(brio.ActorViewStatus);
                    return;
                }
                var stops = new List<DemoStop> { new("studio", HideDemoHeadgear, DemoEdgeHold, () => null) };
                // An emote mod plays only when Penumbra names an emote it replaces that the studio can play; listing
                // every one that cannot saves a recording per bad fixture.
                var silent = DemoParts.Where(part => part.Part == "emote").SelectMany(part => part.Mods)
                    .Where(name => FindTestMod(name) is { } mod && emotes.For(mod) is null).ToArray();
                if (silent.Length > 0)
                {
                    FailDemoTest($"No playable emote in: {string.Join(", ", silent)}.");
                    return;
                }
                foreach (var (part, names, hold) in DemoParts)
                {
                    ModChoice? previous = null;
                    for (var i = 0; i < names.Length; i++)
                    {
                        if (FindTestMod(names[i]) is not { } mod)
                        {
                            FailDemoTest($"The {part} mod {names[i]} is not installed.");
                            return;
                        }
                        var shown = previous;
                        Func<string?> check = part == "emote" ? () => CheckDemoEmote(mod) : () => null;
                        stops.Add(new($"{part}-{i + 1}", () => ShowDemoMod(shown, mod), hold, check));
                        previous = mod;
                    }
                }
                demoStops = [.. stops];
                demoStop = -1;
                NextDemoStop();
                break;

            case DemoTestStep.Holding:
                if (Stopwatch.GetElapsedTime(demoTestStopStarted) < demoTestHold)
                    return;
                if (demoStops[demoStop].Check() is { } missing)
                {
                    FailDemoTest($"{demoStops[demoStop].Name}: {missing}");
                    return;
                }
                Trace($"test.demo.{demoStops[demoStop].Name}", true, $"Held {demoTestHold.TotalSeconds:0.0} s.");
                if (demoStop + 1 < demoStops.Length)
                {
                    NextDemoStop();
                    return;
                }
                Close();
                demoTestStep = DemoTestStep.WaitingForExit;
                break;

            case DemoTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                demoTestStopStarted = Stopwatch.GetTimestamp();
                demoTestStep = DemoTestStep.HoldingAfterExit;
                break;

            case DemoTestStep.HoldingAfterExit:
                if (Stopwatch.GetElapsedTime(demoTestStopStarted) < DemoEdgeHold)
                    return;
                FinishDemoTest(true, "The hairstyles, outfits and emotes previewed, each emote played, and Exit put the character's own look back.");
                break;
        }
    }

    private void NextDemoStop()
    {
        demoStop++;
        var stop = demoStops[demoStop];
        if (stop.Act() is { } problem)
        {
            FailDemoTest($"{stop.Name}: {problem}");
            return;
        }
        demoTestHold = stop.Hold;
        demoTestStopStarted = Stopwatch.GetTimestamp();
        demoTestStep = DemoTestStep.Holding;
    }

    private string? HideDemoHeadgear()
    {
        if (glamourer.HeadgearShown != true)
            return null;
        var status = string.Empty;
        return RunPreview(() =>
        {
            var hidden = glamourer.SetHeadgearShown(false);
            status = glamourer.Status;
            return hidden;
        }, () => status)
            ? null
            : $"The headgear stayed shown: {status}";
    }

    // Takes the part's previous preview off, then opens the mod's card and previews it.
    private string? ShowDemoMod(ModChoice? previous, ModChoice mod)
    {
        if (previous is not null && IsPreviewed(previous) && !RemoveMod(previous.Directory))
            return $"{previous.Name} did not come off: {actionStatus}";
        return OpenDemoCard(mod) ?? PreviewDemoCard(mod);
    }

    // KeepEmotePlaying starts an emote mod's emote once its preview's redraw is done.
    private string? CheckDemoEmote(ModChoice mod)
        => playingEmote is { } playing && IsSelectedMod(playing.ModDirectory, mod.Directory)
            ? null
            : $"{mod.Name}'s emote is not playing.";

    // Goes to the mod's part on its Installed tab, turns to the page holding its card and clicks the card, as the player
    // would, so its details open beside the list.
    private string? OpenDemoCard(ModChoice mod)
    {
        (selectedSection, selectedCategory) = AppearanceNavigation.Locate(mod.Categories);
        SelectCategory();
        partTab = PartTab.Installed;
        var index = CurrentPartCards().Mods.ToList().FindIndex(card => card.Installed is { } shown && IsSelectedMod(shown.Directory, mod.Directory));
        if (index < 0)
            return $"{mod.Name} has no card on its part.";
        partPage = index / CardsPerPage;
        otherTabPage = 0;
        resetOptionsScroll = true;
        ClickPartCard(new PartCard(mod, null));
        return detailsOpen ? null : $"{mod.Name}'s details did not open.";
    }

    // The card's preview icon.
    private string? PreviewDemoCard(ModChoice mod)
    {
        selectedOnlineKey = string.Empty;
        return ToggleMod(mod) && IsPreviewed(mod) ? null : $"{mod.Name} did not preview: {actionStatus}";
    }

    private void FailDemoTest(string detail)
    {
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishDemoTest(false, cleaned ? detail : $"{detail} Cleanup also failed; use Exit.");
    }

    private void FinishDemoTest(bool passed, string detail)
    {
        Trace("test.demo.finish", passed, detail);
        chatGui.Print($"[Sorcha demo] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        demoTestStep = DemoTestStep.Idle;
    }
}
