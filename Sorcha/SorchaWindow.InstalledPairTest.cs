namespace Sorcha;

// /sorcha test pair <words of an installed mod's name> with <words of another's>: the pair test's steps
// (SorchaWindow.PairTest.cs) on two mods the player has, the actor previewing the first and the partner playing from the
// second, as Partner plays sets it for the mods of one bundle. Nothing is downloaded, installed or deleted. The partner
// must load its emote's loop from the second mod; test.pair.limbs traces how high each one's hips and head are, which
// tells a lying or sitting animation from the game's standing one without a picture.
internal sealed partial class SorchaWindow
{
    private const string InstalledPairSeparator = " with ";

    // The two mods' words, or null when the command does not name two mods.
    public static (string Actor, string Partner)? InstalledPairOf(string arguments)
        => arguments.Split(InstalledPairSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is [var actor, var partner]
            ? (actor, partner)
            : null;

    public void StartPairTest(string actorWords, string partnerWords)
    {
        if (!CanStartTest(PairTestLabelOf(PairTestKind.Installed), "pair"))
            return;
        preview.Refresh();
        if (InstalledEmoteMod(actorWords) is not { } actorMod || InstalledEmoteMod(partnerWords) is not { } partnerMod)
        {
            Trace("test.pair.finish", false, "Each part of the command must fit the name of exactly one installed emote mod.");
            return;
        }
        BeginPairTest(PairTestKind.Installed);
        pairTestPackage = new PreparedPackage(string.Empty, actorMod.Name, 0);
        duetTestPartnerPackage = new PreparedPackage(string.Empty, partnerMod.Name, 0);
    }

    private ModChoice? InstalledEmoteMod(string words)
    {
        var wanted = words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return preview.Mods.Where(mod => mod.Categories == ModCategory.Emotes
            && wanted.All(word => mod.Name.Contains(word, StringComparison.OrdinalIgnoreCase))).Take(2).ToArray() is [var only] ? only : null;
    }

    // Partner plays: the second mod's first emote or pose, as its list offers it.
    private bool PickInstalledPairEmote(ModChoice mod)
    {
        if (InstalledPairPartner() is not { } partnerMod || ModMotionsOf(partnerMod) is not [var motion, ..])
        {
            FailPairTest("The second mod has no emote or pose for the partner.");
            return false;
        }
        partnerPicks[mod.Directory] = new PartnerPick(partnerMod.Directory, motion);
        Trace("test.pair.installed", true, $"Partner plays is set to {motion.Command} from the second mod.");
        return true;
    }

    private ModChoice? InstalledPairPartner() => duetTestPartnerPackage is { } package ? PairTestModNamed(package.ModName) : null;

    // Null when Penumbra served the partner its emote's loop from the second mod.
    private string? CheckInstalledPairResolves(IReadOnlyCollection<(string GamePath, string FullPath)> served)
    {
        var motion = PartnerMotion(playingEmote!.ModDirectory, playingEmote.Emote);
        var folder = InstalledPairPartner() is { } partnerMod ? preview.FolderOf(partnerMod.Directory) : null;
        var loops = served.Where(resolve => resolve.GamePath.EndsWith($"/{motion.LoopKey}.pap", StringComparison.OrdinalIgnoreCase))
            .Select(resolve => (Path: resolve.GamePath, Fitted: preview.IsFittedAnimation(resolve.FullPath), Mod: folder is not null && FullPathOf(resolve.FullPath).StartsWith(FullPathOf(folder), StringComparison.OrdinalIgnoreCase)))
            .Distinct().ToArray();
        var own = loops.Length > 0 && loops.All(loop => loop.Mod || loop.Fitted);
        var detail = loops.Length == 0 ? "it asked for no loop" : string.Join(", ", loops.Select(loop => $"{loop.Path} from {(loop.Mod ? "the mod" : loop.Fitted ? "its fitted copy" : "elsewhere")}"));
        Trace("test.pair.loop", own, $"The partner's {motion.LoopKey}: {detail}.");
        return own ? null : $"The partner's loop did not come from the second mod ({detail}).";
    }
}
