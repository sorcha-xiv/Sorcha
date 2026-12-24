using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// /sorcha test duet, on the pair test's steps (SorchaWindow.PairTest.cs): a couple split into two mods, each partner
// playing from its own, as when a bundle installs its two parts as two mods, the partner's part being an idle pose.
// With the studio open, it writes two packages: the first replaces a game dance (the
// first of DuetTestDances whose loop exists for the actor's race and for the partner's, the other gender), the second a
// standing pose other than pose 1, both with copies of the game's own loop files, so Penumbra serves them from the mods
// while each looks as usual. The second replaces its pose for one race the partner is not, with a file every body takes,
// as bundles made for one race per part do (AnimationLayout.ForEveryRace). Once both are listed, it previews the first, picks the second mod's pose from the list
// Partner plays offers (ModMotionsOf), and requires the partner holding that pose and loading its file from the
// second mod, which the actor does not wear. A final target copy gets the second mod's stock bind-point file through
// the shared download completion path while dancing, with its save still pending that frame. One more package arrives
// after Exit (SorchaWindow.DuetDownloadTest.cs). Only the game's own files are used. All test mods and copies are deleted.
internal sealed partial class SorchaWindow
{
    private const string DuetTestModName = "Sorcha duet test";
    private const string DuetTestPartnerModName = "Sorcha duet test partner";
    private static readonly string[] DuetTestDances = ["/harvestdance", "/stepdance", "/balldance", "/songbird", "/thavnairiandance"];

    private EmoteMotion? duetTestDance;
    private EmoteMotion? duetTestPose;
    private PreparedPackage? duetTestPartnerPackage;
    // The partner's pose loop for the partner's race: Penumbra must serve it to the partner from the second mod.
    private string duetTestPartnerFile = string.Empty;

    // A race other than the partner's with a file of its own for the pose: the only one the second mod replaces.
    private string? BorrowedPoseFile(EmoteMotion pose, ushort partnerRace)
        => (partnerRace / 100 % 2 == 1 ? new ushort[] { 901, 501 } : [801, 401])
            .Where(race => race != partnerRace)
            .Select(race => emotes.LoopFile(pose, race) is { } file && file.Contains($"c{race:D4}", StringComparison.Ordinal) ? file : null)
            .FirstOrDefault(file => file is not null);

    private bool WriteDuetTestPackage()
    {
        if (brio.ActorRaceSexId() is not { } race)
        {
            FailPairTest("The studio actor has no human model.");
            return false;
        }
        var partnerRace = OtherGender(race);
        bool BothRaces(EmoteMotion motion) => emotes.LoopFile(motion, race) is not null && emotes.LoopFile(motion, partnerRace) is not null;
        duetTestDance = DuetTestDances.Select(emotes.FindByCommand).OfType<EmoteMotion>().FirstOrDefault(BothRaces);
        duetTestPose = emotes.Poses().FirstOrDefault(pose => pose.LoopKey.StartsWith("emote/pose", StringComparison.Ordinal)
            && pose.LoopKey != "emote/pose01_loop" && BothRaces(pose) && BorrowedPoseFile(pose, partnerRace) is not null);
        if (duetTestDance is null || duetTestPose is null)
        {
            FailPairTest($"The game has no test dance or no standing pose past pose 1 for race codes {race} and {partnerRace}.");
            return false;
        }
        string[] Files(EmoteMotion motion)
            => [.. new[] { emotes.LoopFile(motion, race)!, emotes.LoopFile(motion, partnerRace)! }.Distinct(StringComparer.OrdinalIgnoreCase)];
        try
        {
            pairTestPackage = WriteDuetPackage(DuetTestModName, Files(duetTestDance));
            duetTestPartnerPackage = WriteDuetPackage(DuetTestPartnerModName, [BorrowedPoseFile(duetTestPose, partnerRace)!, SharedLook.EidPath(race)],
                emotes.LoopFile(duetTestPose, AnimationSkeletons.SharedByAll));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            FailPairTest($"The test packages could not be written ({exception.GetType().Name}).");
            return false;
        }
        Trace("test.pair.files", true, $"Wrote one mod replacing {duetTestDance.Command} and another replacing {duetTestPose.Name} for another race only, for race codes {race} and {partnerRace}.");
        return true;
    }

    // A Penumbra package whose default option holds copies of the given game files; firstSource: the game file copied for
    // the first of them instead of its own.
    private PreparedPackage WriteDuetPackage(string name, string[] gameFiles, string? firstSource = null)
    {
        Directory.CreateDirectory(pairTestFolder);
        var path = Path.Combine(pairTestFolder, name + ".pmp");
        File.Delete(path);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var redirects = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var index = 0; index < gameFiles.Length; index++)
            {
                var data = dataManager.GetFile(index == 0 && firstSource is not null ? firstSource : gameFiles[index])?.Data
                    ?? throw new FileNotFoundException("A game file could not be read.");
                // A name of its own: the game keeps a file it has loaded, so the next run's would show this run's.
                var file = $"{Guid.NewGuid():N}{Path.GetExtension(gameFiles[index])}";
                using (var entry = archive.CreateEntry($"files/{file}").Open())
                    entry.Write(data);
                redirects[gameFiles[index]] = $"files\\{file}";
            }
            Write(archive, "meta.json", new
            {
                FileVersion = 3,
                Name = name,
                Author = "Sorcha",
                Description = "Created by /sorcha test duet. Safe to delete.",
                Version = "1.0",
                Website = string.Empty,
                ModTags = Array.Empty<string>(),
            });
            Write(archive, "default_mod.json", new
            {
                Name = string.Empty,
                Description = string.Empty,
                Files = redirects,
                FileSwaps = new Dictionary<string, string>(),
                Manipulations = Array.Empty<object>(),
            });
        }
        return new PreparedPackage(path, name, new FileInfo(path).Length);

        static void Write(ZipArchive archive, string entry, object value)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(JsonSerializer.Serialize(value));
        }
    }

    // Partner plays: the second mod's pose, as its list offers it.
    private bool PickDuetTestEmote(ModChoice mod)
    {
        var partnerMod = PairTestModNamed(DuetTestPartnerModName);
        if (emotes.For(mod) is not { } actorDance || actorDance.LoopKey != duetTestDance?.LoopKey || brio.ActorRaceSexId() is not { } race
            || partnerMod is null || ModMotionsOf(partnerMod).FirstOrDefault(motion => motion.LoopKey == duetTestPose?.LoopKey) is not { } partnerPose
            || emotes.LoopFile(partnerPose, OtherGender(race)) is not { } partnerFile)
        {
            FailPairTest("The first mod does not play its dance, or Partner plays does not offer the second mod's pose.");
            return false;
        }
        partnerPicks[mod.Directory] = new PartnerPick(partnerMod.Directory, partnerPose);
        duetTestPartnerFile = partnerFile;
        Trace("test.pair.duet", true, $"The actor plays {actorDance.Command}; Partner plays is set to {partnerPose.Name} from the second mod.");
        return true;
    }

    // Use the already installed test package for an offline handoff. The target starts without redirects so the
    // shared file can only arrive through the queue's final plan, even on a PC that normally replaces this file.
    private bool IsSharedDuetCopy => pairTestKind == PairTestKind.Duet && partnerLookChoice == PartnerLookChoice.Target && pairCopies.Count == 0;
    private CastPartner? duetSharedPartner;

    private bool PrepareSharedDuetCopy()
    {
        if (brio.Actor is not { } actor || glamourer.CopyState(actor.ObjectIndex) is not { } state)
            return false;
        targetLook = new PartnerLook("Duet", state, new Dictionary<string, string>(), string.Empty);
        studioTarget = new SharedTarget(targetLook, null);
        return true;
    }

    private void FinishSharedDuetDownload()
    {
        duetSharedPartner = FirstPartner;
        if (PairTestModNamed(DuetTestPartnerModName) is not { } installed)
        {
            FailPairTest("The duet package is gone from the library.");
            return;
        }
        // The previous fixture's picture has been checked. Use its cleanup slot for the target save and finish
        // the download in the same frame, before AdvanceRecipeIo can return the saved id.
        DeletePairTestLook();
        var exitName = $"[c] Sorcha duet exit {Guid.NewGuid():N} - Hair for HAMVERL and Bunboys";
        var share = new SharedLook(SharedLook.CurrentVersion,
            [new SharedMod("Duet shared look", string.Empty, []), new SharedMod(exitName, string.Empty, [])]);
        if (targetLook is not { } target)
        {
            FailPairTest("The duet's target copy is gone.");
            return;
        }
        studioTarget = new SharedTarget(target, share);
        if (!QueuePartnerLookSave(target, studioTarget.ToSaved(), recipe =>
            {
                pairTestLookId = recipe.Id;
                TargetLookSaved(recipe);
            }))
        {
            FailPairTest("The duet's target copy could not be saved.");
            return;
        }
        // Supply the first package now. The second is the one remaining download when the test exits.
        sharedDownload = new SharedDownload(studioTarget, [SharedLookPlan.For(share, []).Steps[0]], CharacterBodyMod);
        SharedModArrived(sharedDownload, installed);
    }

    private bool CheckSharedDuetCopy(CastPartner partner, PartnerLook look)
    {
        var passed = ReferenceEquals(partner, duetSharedPartner) && brio.ActorRaceSexId() is { } race
            && look.Files.TryGetValue(SharedLook.EidPath(race), out var file)
            && preview.DiskFileServed(partner.ObjectIndex, SharedLook.EidPath(race)) is { } served
            && string.Equals(FullPathOf(served), FullPathOf(file), StringComparison.OrdinalIgnoreCase)
            && preview.DiskFileServed(partner.ObjectIndex, duetTestPartnerFile) is not null;
        Trace("test.pair.shared", passed, "The same partner resolves the shared file and its dance after the queue finishes.");
        var saved = pairTestLookId is { } id && studioTarget.MatchesSaved(id)
            && recipeStore.Recipes.SingleOrDefault(recipe => recipe.Id == id) is { PartnerOnly: true, Partner: { } copy }
            && look.HasSameFiles(copy.Files);
        Trace("test.pair.shared.saved", saved, "The partner look saved before the download finished has the final files under its original id.");
        return passed && saved;
    }

    // Null when Penumbra served the partner its pose's loop from the second mod.
    private string? CheckDuetTestResolves(IReadOnlyCollection<(string GamePath, string FullPath)> served)
    {
        var folder = PairTestModNamed(DuetTestPartnerModName) is { } partnerMod ? preview.FolderOf(partnerMod.Directory) : null;
        return folder is not null && served.Any(resolve => resolve.GamePath.Replace('\\', '/').Equals(duetTestPartnerFile, StringComparison.OrdinalIgnoreCase)
                && FullPathOf(resolve.FullPath).StartsWith(FullPathOf(folder), StringComparison.OrdinalIgnoreCase))
            ? null
            : $"Penumbra did not serve the partner its pose's loop ({duetTestPartnerFile}) from the second mod.";
    }
}
