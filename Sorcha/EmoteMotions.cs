using System.Globalization;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Sorcha;

// An emote the studio can play: its name, chat command ("/harvestdance") and the game's animations for it (ActionTimeline
// rows, LoopKey being the loop's key, "emote/..."): Loop, which the studio holds, and Intro, played once first (0 for
// none). Brio's own emote list reads the same Emote sheet columns (ActionTimeline[0] standard, [1] intro). An idle pose
// (Poses) has Id 0 and the command that cycles it, /cpose.
internal sealed record EmoteMotion(uint Id, string Name, string Command, ushort Loop, ushort Intro, string LoopKey);

// The game's playable emotes by Emote sheet row, and its idle poses, read once on first use from Lumina's cached sheets.
internal sealed partial class EmoteMotions(IDataManager dataManager, IPluginLog log)
{
    private static readonly string[] PoseKinds = [string.Empty, "s_", "j_", "l_"];
    private static readonly string[] PoseNames = ["standing", "sitting", "ground sitting", "dozing"];

    private Dictionary<uint, EmoteMotion>? motions;
    private EmoteMotion[]? poses;

    // The emote a mod's preview plays: the first of the emotes it replaces (lowest row) that has a chat command and an
    // animation. Penumbra names an emote for each animation file a mod replaces, so a file several emotes share names all
    // of them; a mod that only changes an emote's effect gets its emotes from EmoteEffects.
    public EmoteMotion? For(ModChoice mod)
    {
        foreach (var id in mod.EmoteIds)
            if (Load().TryGetValue(id, out var motion))
                return motion;
        return null;
    }

    // Every emote a mod replaces that the studio can play, by row: what the partner may play instead of the actor's emote
    // (SorchaWindow.Partner.cs), for couple mods that give each partner an emote of its own.
    public IReadOnlyList<EmoteMotion> AllFor(ModChoice mod)
        => [.. mod.EmoteIds.Select(id => Load().GetValueOrDefault(id)).OfType<EmoteMotion>()];

    // The idle poses whose loop a mod replaces for any race, from its pose loop game paths (ModFiles.PoseLoops, each
    // ".../bt_common/emote/...pose01_loop.pap"): what the partner may hold for a couple made of two poses (a couple mod
    // may replace doze poses 1 and 2, one per partner).
    public IReadOnlyList<EmoteMotion> PosesIn(IReadOnlyCollection<string> poseLoops)
    {
        const string common = "/bt_common/";
        if (poseLoops.Count == 0)
            return [];
        var keys = poseLoops
            .Select(path => path.LastIndexOf(common, StringComparison.OrdinalIgnoreCase) is var at and >= 0
                ? Path.ChangeExtension(path[(at + common.Length)..], null)
                : null)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. Poses().Where(pose => keys.Contains(pose.LoopKey))];
    }

    public EmoteMotion? FindByCommand(string command)
        => Load().Values.FirstOrDefault(motion => motion.Command.Equals(command, StringComparison.OrdinalIgnoreCase));

    // The idle poses /cpose cycles through, as their ActionTimeline loops: standing ("emote/pose01_loop"), then the chair,
    // ground and doze ones ("emote/s_pose01_loop", "j_", "l_"), each by number. Idle mods replace these loops, but
    // Penumbra names no emote for the standing ones and names a variant's sitting emote, whose own loop is another pose,
    // so the studio finds a mod's pose from its files (SorchaWindow.Emotes.cs) and plays it like an emote's loop. The
    // number is the file's, which is how mod pages name them ("Changes Pose 1" for pose01_loop).
    public IReadOnlyList<EmoteMotion> Poses()
    {
        if (poses is not null)
            return poses;
        var found = new Dictionary<string, (int Kind, int Number, EmoteMotion Pose)>(StringComparer.Ordinal);
        try
        {
            foreach (var timeline in dataManager.GetExcelSheet<ActionTimeline>())
            {
                var key = timeline.Key.ToString().ToLowerInvariant();
                if (timeline.RowId is 0 or > ushort.MaxValue || found.ContainsKey(key) || PoseKey().Match(key) is not { Success: true } match)
                    continue;
                var kind = Array.IndexOf(PoseKinds, match.Groups["kind"].Value);
                var number = int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture);
                found[key] = (kind, number, new EmoteMotion(0, $"{PoseNames[kind]} pose {number}", "/cpose", (ushort)timeline.RowId, 0, key));
            }
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the game's idle poses ({ErrorType}).", exception.GetType().Name);
        }
        return poses = [.. found.Values.OrderBy(pose => pose.Kind).ThenBy(pose => pose.Number).Select(pose => pose.Pose)];
    }

    // Animation-test support: the game file holding an emote's loop for a race and body code (1301), or null when the
    // game has none. An emote's animations sit under its timeline key in the race's bt_common folder, and most emotes
    // exist for a few races only: the others use Hyur Midlander male's (c0101). /harvestdance (emote/dance_female_loop)
    // has files for c0101 and c1101 only, so an Au Ra male plays c0101's.
    public string? LoopFile(EmoteMotion emote, ushort raceSexId)
    {
        foreach (var race in new[] { raceSexId, (ushort)101 })
        {
            var path = $"chara/human/c{race:D4}/animation/a0001/bt_common/{emote.LoopKey}.pap";
            if (dataManager.FileExists(path))
                return path;
        }
        return null;
    }

    [GeneratedRegex(@"^emote/(?<kind>[sjl]_)?pose(?<number>\d{2})_loop$", RegexOptions.CultureInvariant)]
    private static partial Regex PoseKey();

    // Whether the studio can play an emote: it has an animation and a chat command.
    public static bool IsPlayable(Emote emote)
        => emote.ActionTimeline[0] is { RowId: not 0 and <= ushort.MaxValue, ValueNullable: not null }
            && emote.TextCommand.ValueNullable?.Command.ToString() is { Length: > 0 };

    private Dictionary<uint, EmoteMotion> Load()
    {
        if (motions is not null)
            return motions;
        var loaded = new Dictionary<uint, EmoteMotion>();
        try
        {
            foreach (var emote in dataManager.GetExcelSheet<Emote>().Where(IsPlayable))
            {
                var loop = emote.ActionTimeline[0];
                var intro = emote.ActionTimeline[1].RowId;
                loaded[emote.RowId] = new EmoteMotion(emote.RowId, emote.Name.ToString(), emote.TextCommand.Value.Command.ToString(), (ushort)loop.RowId,
                    intro <= ushort.MaxValue ? (ushort)intro : (ushort)0, loop.Value.Key.ToString());
            }
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the game's emotes ({ErrorType}).", exception.GetType().Name);
        }
        return motions = loaded;
    }
}
