using System.Text.RegularExpressions;

namespace Sorcha;

// Which of a pack's pose files suits a character, from what couple packs write in their file names: the character's
// gender and race, and often its partner's after "for" in brackets ("Little Flirt [M Au Ra Min] (for Au Ra F)",
// "With_you_Female_Pose", "Against the Wall - m"). Names that say neither leave the pack's order to decide.
internal static class PoseNames
{
    // A model's race-sex id (c1301 is 1301, an Au Ra male): odd hundreds are male, and each race takes two hundreds in
    // this order.
    private static readonly string[][] RaceWords =
    [
        ["midlander", "midlanders"],
        ["highlander", "highlanders"],
        ["elezen"],
        ["miqo", "miqote"],
        ["roe", "roegadyn"],
        ["lala", "lalafell", "lalas"],
        ["aura"],
        ["hroth", "hrothgar"],
        ["viera"],
    ];
    private static readonly HashSet<string> MaleWords = ["m", "male", "males", "man", "men", "boy", "guy", "masc"];
    private static readonly HashSet<string> FemaleWords = ["f", "female", "females", "woman", "women", "girl", "lady", "fem"];
    // "for" and the words after it up to the bracket that closes it; a title's own "for" is left alone.
    private static readonly Regex ForPartner = new(@"(?<![a-z])for(?![a-z])([^\(\)\[\]]*)(?=[\)\]])", RegexOptions.CultureInvariant);
    // "Au Ra", "Au'Ra", "Au_Ra" and "AuRa" as one word.
    private static readonly Regex AuRa = new(@"(?<![a-z])au[^a-z]*ra(?![a-z])", RegexOptions.CultureInvariant);

    private readonly record struct Traits(bool? Male, int? Race);

    // The actor's file, or null when no name says which suits it.
    public static int? ActorStart(IReadOnlyList<PoseFile> poses, ushort actor) => Best(poses, actor, null, static _ => false);

    // A partner's file among those no other character holds (taken: the actor's and the other partners'), or null when no
    // name says which suits it. Once every file is held, only the actor's is left out, so a big group repeats files.
    public static int? PartnerStart(IReadOnlyList<PoseFile> poses, IReadOnlyCollection<int> taken, int actorIndex, ushort partner, ushort? actor)
    {
        var free = Enumerable.Range(0, poses.Count).Any(index => !taken.Contains(index));
        return Best(poses, partner, actor, index => free ? taken.Contains(index) : poses.Count > 1 && index == actorIndex);
    }

    private static int? Best(IReadOnlyList<PoseFile> poses, ushort who, ushort? other, Func<int, bool> skip)
    {
        int? best = null;
        var bestScore = 0;
        for (var index = 0; index < poses.Count; index++)
        {
            if (skip(index))
                continue;
            var score = Score(poses[index].Label, who, other);
            if (score > bestScore)
                (best, bestScore) = (index, score);
        }
        return best;
    }

    // The file's own gender weighs most, then its race, then what it says of the partner.
    private static int Score(string label, ushort who, ushort? other)
    {
        var text = AuRa.Replace(label.ToLowerInvariant(), "aura");
        var partner = ForPartner.Match(text);
        var score = Compare(Read(partner.Success ? text.Remove(partner.Index, partner.Length) : text), who, 4, 2);
        if (partner.Success && other is { } otherId)
            score += Compare(Read(partner.Groups[1].Value), otherId, 1, 1);
        return score;
    }

    private static int Compare(Traits traits, ushort raceSex, int gender, int race)
    {
        var male = raceSex / 100 % 2 == 1;
        var score = traits.Male is { } said ? (said == male ? gender : -gender) : 0;
        return traits.Race == (raceSex / 100 + 1) / 2 ? score + race : score;
    }

    private static Traits Read(string text)
    {
        var words = Regex.Split(text, "[^a-z]+");
        var male = words.Any(MaleWords.Contains);
        var female = words.Any(FemaleWords.Contains);
        var race = Array.FindIndex(RaceWords, names => words.Any(names.Contains));
        return new Traits(male == female ? null : male, race >= 0 ? race + 1 : null);
    }

#if DEBUG
    public static void SelfCheck()
    {
        const ushort AuRaMale = 1301, AuRaFemale = 1401;
        static PoseFile[] Pack(params string[] labels) => [.. labels.Select(label => new PoseFile(label, "{}", null, null))];
        var flirt = Pack("Little Flirt [F Au Ra Min] (for Au Ra M)", "Little Flirt [F Au Ra Min] (for Miqo M)", "Little Flirt [M Au Ra Min] (for Au Ra F)",
            "Little Flirt [M Elezen Max] (for Viera)", "Little Flirt [M Miqo Max] (for Au Ra F)", "Little Flirt [Viera Min] (for Elezen M)");
        var wall = Pack("[Squish] Against the Wall - f (different arms)", "[Squish] Against the Wall - f", "[Squish] Against the Wall - m");
        var hug = Pack("With_you_Female_Pose", "With_you_Male_Pose");
        var nap = Pack("Naptime Snuggle [Female Au Ra Min for Au Ra Male]", "Naptime Snuggle [Female Au Ra Min]", "Naptime Snuggle [Male Au Ra Mid]");
        var plain = Pack("[Mika] Adored - Pulled Closer", "[Mika] Adored - Smother");
        var title = Pack("Waiting for You [F]", "Waiting for You [M]");
        if (ActorStart(flirt, AuRaMale) != 2 || PartnerStart(flirt, [2], 2, AuRaFemale, AuRaMale) != 0
            || ActorStart(wall, AuRaMale) != 2 || PartnerStart(wall, [2], 2, AuRaFemale, AuRaMale) != 0
            || ActorStart(hug, AuRaMale) != 1 || PartnerStart(hug, [1], 1, AuRaFemale, AuRaMale) != 0
            || ActorStart(nap, AuRaMale) != 2 || PartnerStart(nap, [2], 2, AuRaFemale, AuRaMale) != 0
            || ActorStart(hug, AuRaFemale) != 0 || PartnerStart(hug, [0], 0, AuRaMale, AuRaFemale) != 1
            || ActorStart(plain, AuRaMale) is not null || PartnerStart(plain, [0], 0, AuRaFemale, AuRaMale) is not null
            || ActorStart(title, AuRaMale) != 1)
            throw new InvalidOperationException("A pose pack's file names must give each character the file made for its gender and race.");
        // A group: the second woman gets the other female file, and once every file is held only the actor's is left out.
        if (PartnerStart(wall, [2, 0], 2, AuRaFemale, AuRaMale) != 1 || PartnerStart(hug, [1, 0], 1, AuRaFemale, AuRaMale) != 0
            || PartnerStart(hug, [1, 0], 1, AuRaMale, AuRaFemale) is not null)
            throw new InvalidOperationException("A group's partners must take the files no one holds, and repeat one only when every file is held.");
    }
#endif
}
