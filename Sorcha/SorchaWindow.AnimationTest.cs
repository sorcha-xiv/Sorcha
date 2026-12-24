using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// /sorcha test animation: an emote mod previewed in the studio plays its emote at once, with the mod's animation and not
// the game's. With the studio open, the test plays /harvestdance unmodded first, so the game has loaded and may keep the
// game's own animation, then hands Penumbra a generated package that swaps that dance's loop for another dance's, waits
// for the studio to list it under Emotes as a /harvestdance mod, opens its card and previews it. It requires the studio
// to play /harvestdance by itself once the redraw is done, and Penumbra to resolve the dance's loop for the studio actor
// to the other dance's file: a game that kept its first copy would load nothing and play the old dance. Taking the mod
// off must bring back the idle. Then it exits and deletes the mod from Penumbra again. Only the game's own files are used.
// /sorcha test idle runs the same steps for an idle mod: the package swaps standing pose 1's loop for pose 2's, which
// Penumbra ties to no emote, so the studio must list it under Emotes from its "Animation" item and find the pose from
// its files (SorchaWindow.Emotes.cs, ReplacedPose).
// /sorcha test effect runs them for a mod that only changes /dote's effect: Penumbra names no emote for it either, so the
// studio must find /dote from the game's animations (EmoteEffects).
internal sealed partial class SorchaWindow
{
    private enum AnimationTestStep
    {
        Idle,
        WaitingForStudio,
        PlayingUnmodded,
        WaitingForArrival,
        WaitingForPlay,
        WaitingForSwap,
        WaitingForIdle,
        WaitingForExit,
        WaitingForRemoval,
    }

    private const string AnimationTestPrefix = "Sorcha animation test ";
    private const string AnimationTestSource = "/harvestdance";
    private const string EffectTestSource = "/dote";
    private const string EffectTestSourceFile = "vfx/emote_sp/nage_kiss/eff/nk_emosp04_t0p.avfx";
    private const string EffectTestTargetFile = "vfx/emote_sp/bubble_emt/eff/em_bubble1_0c.avfx";
    // Dances whose loop the test mod plays in its place, the first one the character's race has.
    private static readonly string[] AnimationTestTargets = ["/stepdance", "/balldance", "/songbird", "/thavnairiandance"];
    // Long enough for the unmodded dance's loop to load after any intro.
    private const ulong AnimationTestUnmoddedFrames = 180;
    private const ulong AnimationTestPollFrames = 30;
    private static readonly TimeSpan AnimationTestWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan AnimationTestLimit = TimeSpan.FromSeconds(120);

    // The test's variants; each one's traces are test.<name>.*, in lower case.
    private enum AnimationTestKind
    {
        Animation,
        Idle,
        Effect,
    }

    private AnimationTestStep animationTestStep;
    private AnimationTestKind animationTestKind;
    private long animationTestStarted;
    private long animationTestWaitStarted;
    private ulong animationTestNextFrame;
    private string animationTestName = string.Empty;
    private string? animationTestPackage;
    private EmoteMotion? animationTestEmote;
    private string animationTestSourceFile = string.Empty;
    private string animationTestTargetFile = string.Empty;
    private IDisposable? animationTestWatch;
    // Penumbra raises its resolve event from whichever thread loads a file; the test reads these on the framework thread.
    private readonly ConcurrentQueue<(string GamePath, string FullPath)> animationTestResolves = new();
    private nint animationTestActor;
    private bool animationTestSourceResolvedUnmodded;

    private string AnimationTestTag => animationTestKind.ToString().ToLowerInvariant();

    // What the test mod replaces, as the player would name it.
    private string AnimationTestLabel => animationTestKind switch
    {
        AnimationTestKind.Idle => animationTestEmote?.Name ?? "standing pose",
        AnimationTestKind.Effect => EffectTestSource,
        _ => AnimationTestSource,
    };

    public void StartAnimationTest() => StartAnimationTest(AnimationTestKind.Animation);

    public void StartIdleTest() => StartAnimationTest(AnimationTestKind.Idle);

    public void StartEffectTest() => StartAnimationTest(AnimationTestKind.Effect);

    private void StartAnimationTest(AnimationTestKind kind)
    {
        var tag = kind.ToString().ToLowerInvariant();
        if (!CanStartTest($"[Sorcha {tag}]", tag))
            return;
        animationTestKind = kind;
        animationTestName = AnimationTestPrefix + Guid.NewGuid().ToString("N")[..8];
        animationTestEmote = null;
        animationTestSourceResolvedUnmodded = false;
        animationTestResolves.Clear();
        AnimationTrace("start", true, "Opening the studio before installing a test mod.");
        chatGui.Print($"[Sorcha {AnimationTestTag}] Installing a small test {(kind == AnimationTestKind.Idle ? "idle" : "emote")} mod through Penumbra, then deleting it again.");
        Open();
        animationTestStep = AnimationTestStep.WaitingForStudio;
        animationTestStarted = Stopwatch.GetTimestamp();
    }

    private void AdvanceAnimationTest()
    {
        if (animationTestStep == AnimationTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(animationTestStarted) > AnimationTestLimit)
        {
            FailAnimationTest($"Timed out ({animationTestStep}).");
            return;
        }

        var frame = pluginInterface.UiBuilder.FrameCount;
        switch (animationTestStep)
        {
            case AnimationTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame + 30)
                    return;
                if (!PrepareAnimationTest(out var problem))
                {
                    FailAnimationTest(problem);
                    return;
                }
                animationTestActor = brio.Actor?.Address ?? 0;
                var actor = animationTestActor;
                animationTestWatch = preview.WatchResolves((gameObject, gamePath, fullPath) =>
                {
                    if (gameObject == actor && (gamePath.EndsWith(".pap", StringComparison.OrdinalIgnoreCase) || gamePath.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)))
                        animationTestResolves.Enqueue((gamePath, fullPath));
                });
                if (!brio.PlayEmote(animationTestEmote!))
                {
                    FailAnimationTest($"The studio could not play the unmodded {AnimationTestLabel}.");
                    return;
                }
                animationTestNextFrame = frame + AnimationTestUnmoddedFrames;
                animationTestStep = AnimationTestStep.PlayingUnmodded;
                break;

            case AnimationTestStep.PlayingUnmodded:
                if (frame < animationTestNextFrame)
                    return;
                animationTestSourceResolvedUnmodded = DrainAnimationResolves().Any(resolve => SamePath(resolve.GamePath, animationTestSourceFile));
                if (brio.ReadLocalActorStance() is not { } dancing || dancing.BaseOverride != animationTestEmote!.Loop)
                {
                    FailAnimationTest($"The unmodded {AnimationTestLabel} did not hold ({DescribeStance(brio.ReadLocalActorStance())}).");
                    return;
                }
                AnimationTrace("unmodded", true, animationTestSourceResolvedUnmodded
                    ? $"Played the unmodded {AnimationTestLabel}; Penumbra resolved its file for the studio actor."
                    : $"Played the unmodded {AnimationTestLabel}; Penumbra reported no load of its file (already loaded before the test).");
                brio.StopEmote();
                if (!preview.InstallPackage(animationTestPackage!))
                {
                    FailAnimationTest("Penumbra did not accept the test package.");
                    return;
                }
                animationTestWaitStarted = Stopwatch.GetTimestamp();
                animationTestStep = AnimationTestStep.WaitingForArrival;
                break;

            case AnimationTestStep.WaitingForArrival:
                if (FindAnimationTestMod() is not { } offered)
                {
                    if (Stopwatch.GetElapsedTime(animationTestWaitStarted) < AnimationTestWait)
                        return;
                    FailAnimationTest("The test mod did not arrive in the studio within 20 s.");
                    return;
                }
                // An idle mod names no emote, so its pose is found only once previewed.
                if (offered.Categories != ModCategory.Emotes
                    || (animationTestKind == AnimationTestKind.Idle ? emotes.For(offered) is not null : emotes.For(offered)?.Id != animationTestEmote!.Id))
                {
                    FailAnimationTest($"The test mod was listed under {ModCatalog.Label(offered.Categories)} with emote rows [{string.Join(", ", offered.EmoteIds)}], not as a {AnimationTestLabel} mod under Emotes.");
                    return;
                }
                AnimationTrace("arrived", true, animationTestKind == AnimationTestKind.Idle ? "Listed under Emotes, naming no emote." : $"Listed under Emotes as a {AnimationTestLabel} mod.");
                DrainAnimationResolves();
                OpenModCard(offered);
                if (!PreviewMod(offered) || CurrentCategory.Category != ModCategory.Emotes || !IsPreviewed(offered))
                {
                    FailAnimationTest($"Opening the mod's card did not show Emotes with the mod previewed: {actionStatus}");
                    return;
                }
                animationTestWaitStarted = Stopwatch.GetTimestamp();
                animationTestStep = AnimationTestStep.WaitingForPlay;
                break;

            case AnimationTestStep.WaitingForPlay:
                if (playingEmote is null || brio.ReadLocalActorStance() is not { } stance || stance.BaseOverride != animationTestEmote!.Loop)
                {
                    if (Stopwatch.GetElapsedTime(animationTestWaitStarted) < TimeSpan.FromSeconds(5))
                        return;
                    FailAnimationTest($"The studio did not play {AnimationTestLabel} after the preview ({DescribeStance(brio.ReadLocalActorStance())}).");
                    return;
                }
                AnimationTrace("played", true, $"The preview played {AnimationTestLabel} by itself after the redraw.");
                animationTestWaitStarted = Stopwatch.GetTimestamp();
                animationTestStep = AnimationTestStep.WaitingForSwap;
                break;

            case AnimationTestStep.WaitingForSwap:
                {
                    var loads = DrainAnimationResolves().Where(resolve => SamePath(resolve.GamePath, animationTestSourceFile)).ToList();
                    if (loads.Any(resolve => SamePath(resolve.FullPath, animationTestTargetFile)))
                    {
                        AnimationTrace("swap", true, "Penumbra served the mod's file in place of the game's, so the game did not keep its own copy.");
                        RemoveMod(FindAnimationTestMod()!.Directory);
                        animationTestWaitStarted = Stopwatch.GetTimestamp();
                        animationTestStep = AnimationTestStep.WaitingForIdle;
                        return;
                    }
                    if (loads.Count > 0)
                    {
                        FailAnimationTest($"Penumbra resolved the {AnimationTestLabel} file for the studio actor, but not to the mod's.");
                        return;
                    }
                    if (Stopwatch.GetElapsedTime(animationTestWaitStarted) < TimeSpan.FromSeconds(6))
                        return;
                    FailAnimationTest($"The game played {AnimationTestLabel} without loading its file again, so it kept the game's own (the cache case).");
                    return;
                }

            case AnimationTestStep.WaitingForIdle:
                if (playingEmote is not null || pendingEmote is not null || !brio.IsActorStanding)
                {
                    if (Stopwatch.GetElapsedTime(animationTestWaitStarted) < TimeSpan.FromSeconds(5))
                        return;
                    FailAnimationTest($"Taking the mod off did not bring back the idle ({DescribeStance(brio.ReadLocalActorStance())}).");
                    return;
                }
                AnimationTrace("idle", true, "Taking the mod off brought back the standing idle.");
                StopAnimationWatch();
                Close();
                animationTestStep = AnimationTestStep.WaitingForExit;
                break;

            case AnimationTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                RemoveAnimationTestMod();
                break;

            case AnimationTestStep.WaitingForRemoval:
                if (frame % AnimationTestPollFrames != 0)
                    return;
                preview.Refresh();
                if (FindAnimationTestMod() is not null)
                    return;
                DeleteAnimationTestPackage();
                FinishAnimationTest(true, $"The test mod was listed under Emotes, its preview played {AnimationTestLabel} with the mod's file, and taking it off brought back the idle; the mod was deleted again.");
                break;
        }
    }

    // Finds the dances (or standing poses) and their loop files for the studio actor's race, and writes the test package.
    private bool PrepareAnimationTest(out string problem)
    {
        problem = string.Empty;
        if (!brio.CanPlayEmotes || brio.ActorRaceSexId() is not { } race)
        {
            problem = "The studio cannot play emotes on its actor (no human model, or a kept GPose pose).";
            return false;
        }
        if (animationTestKind == AnimationTestKind.Idle)
            return PrepareIdleTest(race, out problem);
        if (animationTestKind == AnimationTestKind.Effect)
        {
            if (emotes.FindByCommand(EffectTestSource) is { } dote && preview.GameHas(EffectTestSourceFile) && preview.GameHas(EffectTestTargetFile))
                return WriteAnimationTestPackage(dote, EffectTestSourceFile, EffectTestTargetFile, out problem);
            problem = $"The game has no {EffectTestSource} or its effects moved.";
            return false;
        }
        if (emotes.FindByCommand(AnimationTestSource) is not { } source || emotes.LoopFile(source, race) is not { } sourceFile)
        {
            problem = $"The game has no {AnimationTestSource} loop for race code {race}.";
            return false;
        }
        var target = AnimationTestTargets
            .Select(command => emotes.FindByCommand(command))
            .Select(emote => emote is null ? null : emotes.LoopFile(emote, race))
            .FirstOrDefault(file => file is not null && !SamePath(file, sourceFile));
        if (target is null)
        {
            problem = $"None of the test's other dances has a loop for race code {race}.";
            return false;
        }
        return WriteAnimationTestPackage(source, sourceFile, target, out problem);
    }

    // Standing pose 1 and the next standing pose with another file for the race.
    private bool PrepareIdleTest(ushort race, out string problem)
    {
        problem = string.Empty;
        var standing = emotes.Poses()
            .Where(pose => pose.LoopKey.StartsWith("emote/pose", StringComparison.Ordinal))
            .Select(pose => (Pose: pose, File: emotes.LoopFile(pose, race)))
            .Where(pose => pose.File is not null)
            .ToArray();
        if (standing.FirstOrDefault(pose => pose.Pose.LoopKey == "emote/pose01_loop") is not { Pose: not null } source)
        {
            problem = $"The game has no standing pose 1 for race code {race} ({emotes.Poses().Count} idle poses read).";
            return false;
        }
        if (standing.FirstOrDefault(pose => pose.Pose != source.Pose && !SamePath(pose.File!, source.File!)) is not { Pose: not null } target)
        {
            problem = $"The game has no other standing pose for race code {race}.";
            return false;
        }
        return WriteAnimationTestPackage(source.Pose, source.File!, target.File!, out problem);
    }

    private bool WriteAnimationTestPackage(EmoteMotion source, string sourceFile, string target, out string problem)
    {
        problem = string.Empty;
        (animationTestEmote, animationTestSourceFile, animationTestTargetFile) = (source, sourceFile, target);
        try
        {
            animationTestPackage = WriteAnimationTestPackage(animationTestName, sourceFile, target);
        }
        catch (Exception exception)
        {
            problem = $"The test package could not be written ({exception.GetType().Name}).";
            return false;
        }
        AnimationTrace("files", true, $"Swapping {sourceFile} for {target}.");
        return true;
    }

    private void AnimationTrace(string step, bool passed, string detail) => Trace($"test.{AnimationTestTag}.{step}", passed, detail);

    private List<(string GamePath, string FullPath)> DrainAnimationResolves()
    {
        var drained = new List<(string, string)>();
        while (animationTestResolves.TryDequeue(out var resolve))
            drained.Add(resolve);
        return drained;
    }

    private static bool SamePath(string left, string right)
        => left.Replace('\\', '/').EndsWith(right, StringComparison.OrdinalIgnoreCase);

    private ModChoice? FindAnimationTestMod()
        => preview.Mods.FirstOrDefault(mod => mod.Name == animationTestName);

    private void RemoveAnimationTestMod()
    {
        preview.Refresh();
        if (FindAnimationTestMod() is not { } mod || !preview.RemoveFromLibrary(mod))
        {
            FailAnimationTest("Penumbra did not accept deleting the test mod.");
            return;
        }
        animationTestStep = AnimationTestStep.WaitingForRemoval;
    }

    private void StopAnimationWatch()
    {
        animationTestWatch?.Dispose();
        animationTestWatch = null;
    }

    private void FailAnimationTest(string detail)
    {
        StopAnimationWatch();
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        DeleteAnimationTestPackage();
        preview.Refresh();
        var removed = FindAnimationTestMod() is not { } mod || preview.RemoveFromLibrary(mod);
        FinishAnimationTest(false, cleaned && removed
            ? detail
            : $"{detail} Cleanup also failed; use Exit, and delete the mod named \"{AnimationTestPrefix.Trim()}\" in Penumbra if it is listed.");
    }

    private void DeleteAnimationTestPackage()
    {
        if (animationTestPackage is not { } package)
            return;
        animationTestPackage = null;
        try
        {
            File.Delete(package);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not delete its animation test package ({ErrorType}).", exception.GetType().Name);
        }
    }

    private void FinishAnimationTest(bool passed, string detail)
    {
        AnimationTrace("finish", passed, detail);
        chatGui.Print($"[Sorcha {AnimationTestTag}] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        animationTestStep = AnimationTestStep.Idle;
    }

    // A Penumbra package whose default option swaps one game animation for another; it holds no files of its own.
    private string WriteAnimationTestPackage(string name, string sourceFile, string targetFile)
    {
        var directory = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "animation-test");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name + ".pmp");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        Write("meta.json", JsonSerializer.Serialize(new
        {
            FileVersion = 3,
            Name = name,
            Author = "Sorcha",
            Description = $"Created by /sorcha test {AnimationTestTag}. Safe to delete.",
            Version = "1.0",
            Website = string.Empty,
            ModTags = Array.Empty<string>(),
        }));
        Write("default_mod.json", JsonSerializer.Serialize(new
        {
            Name = string.Empty,
            Description = string.Empty,
            Files = new Dictionary<string, string>(),
            FileSwaps = new Dictionary<string, string> { [sourceFile] = targetFile },
            Manipulations = Array.Empty<object>(),
        }));
        return path;

        void Write(string entry, string json)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(json);
        }
    }
}
