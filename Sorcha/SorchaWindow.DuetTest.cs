using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// /sorcha test duet, on the pair test's steps (SorchaWindow.PairTest.cs): a couple split into two mods, each partner
// playing from its own, as when a bundle installs its two parts as two mods, the partner's part being an idle pose.
// With the studio open, it writes two packages: the first replaces a game dance (the
// first of DuetTestDances whose loop exists for the actor's race and for the partner's, the other gender), the second a
// standing pose other than pose 1, both with copies of the game's own loop files, so Penumbra serves them from the mods
// while each looks as usual. Once both are listed, it previews the first, picks the second mod's pose from the list
// Partner plays offers (PartnerMotionsOf), and requires the partner holding that pose and loading its file from the
// second mod, which the actor does not wear. Only the game's own files are used, and both mods are deleted again.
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

    // The other gender of a body code, as Glamourer dresses the partner: male codes have an odd hundred (1701 male Viera,
    // 1801 female).
    private static ushort OtherGender(ushort raceSexId) => (ushort)(raceSexId / 100 % 2 == 1 ? raceSexId + 100 : raceSexId - 100);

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
            && pose.LoopKey != "emote/pose01_loop" && BothRaces(pose));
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
            duetTestPartnerPackage = WriteDuetPackage(DuetTestPartnerModName, Files(duetTestPose));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            FailPairTest($"The test packages could not be written ({exception.GetType().Name}).");
            return false;
        }
        Trace("test.pair.files", true, $"Wrote one mod replacing {duetTestDance.Command} and another replacing {duetTestPose.Name}, for race codes {race} and {partnerRace}.");
        return true;
    }

    // A Penumbra package whose default option holds copies of the given game animation files.
    private PreparedPackage WriteDuetPackage(string name, string[] gameFiles)
    {
        Directory.CreateDirectory(pairTestFolder);
        var path = Path.Combine(pairTestFolder, name + ".pmp");
        File.Delete(path);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var redirects = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var index = 0; index < gameFiles.Length; index++)
            {
                var data = dataManager.GetFile(gameFiles[index])?.Data
                    ?? throw new FileNotFoundException("A game animation could not be read.");
                using (var entry = archive.CreateEntry($"files/{index}.pap").Open())
                    entry.Write(data);
                redirects[gameFiles[index]] = $"files\\{index}.pap";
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
            || partnerMod is null || PartnerMotionsOf(partnerMod).FirstOrDefault(motion => motion.LoopKey == duetTestPose?.LoopKey) is not { } partnerPose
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
