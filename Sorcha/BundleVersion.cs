namespace Sorcha;

// Which version of a downloaded bundle a card's click installs without asking. A shared look names its version instead
// (SharedBundle).
internal static class BundleVersion
{
    // The version named for the character's body mod; when no version names that body, the one named like the mod itself,
    // the others being its extras ("Yet Another Body+" beside "Yet Another Piercing+"). -1 when the player chooses.
    public static int Pick(string title, IReadOnlyList<PackageVariant> variants, string bodyMod)
    {
        if (variants.Any(variant => BodyMods.Fits(variant.Label, bodyMod)))
            return BodyMods.FittingVersion([.. variants.Select(variant => variant.Label)], bodyMod);
        var name = Plain(title);
        if (name.Length == 0)
            return -1;
        int[] named = [.. Enumerable.Range(0, variants.Count).Where(index => Plain(Path.GetFileNameWithoutExtension(variants[index].Entry)) == name)];
        // The mod saved once for each tool: Penumbra's own format is the one made for it.
        int[] penumbra = named.Length > 1 ? [.. named.Where(index => variants[index].Entry.EndsWith(".pmp", StringComparison.OrdinalIgnoreCase))] : named;
        return penumbra is [var only] ? only : -1;
    }

    // The mod name for a version whose package names none: its file's name, after the mod's own when it does not say it,
    // since a file called "Large" would pass for any other mod's.
    public static string ModName(string title, string label)
        => Plain(label).Contains(Plain(title), StringComparison.Ordinal) ? label : $"{title} - {label}";

    private static string Plain(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

#if DEBUG
    public static void SelfCheck()
    {
        static PackageVariant[] Versions(params string[] entries) => [.. entries.Select(entry => new PackageVariant(entry, Path.GetFileNameWithoutExtension(entry), 1))];
        // XMA mods 19086, 62528 and 62653.
        if (Pick("Tight&Firm Bonfire", Versions("Tight&Firm-Bonfire-AltEquip.ttmp2", "Tight&Firm-Bonfire.ttmp2"), "RueXB+") != 1
            || Pick("Yet Another Body+", Versions("Yet Another Body+.pmp", "Yet Another Muscle+.pmp", "Yet Another Piercing+.pmp"), "RueXB+") != 0
            || Pick("Yet Another Lingerie Set+", Versions("High Resolution - Penumbra Only/Yet Another Lingerie Set++.pmp", "Low Resolution/Yet Another Lingerie Set+.ttmp2"), string.Empty) != 0)
            throw new InvalidOperationException("A click must install the version named like the mod, in Penumbra's format when it comes in both.");
        if (Pick("Dress", Versions("Dress.pmp", "Dress Rue.pmp"), "RUE+") != 1 || Pick("Dress", Versions("Dress.pmp", "Dress Rue S.pmp", "Dress Rue M.pmp"), "RUE+") != -1
            || Pick("Dress", Versions("Dress S.pmp", "Dress M.pmp"), string.Empty) != -1 || Pick("Dress", Versions("a/Dress.pmp", "b/Dress.pmp"), string.Empty) != -1
            || Pick("!!", Versions("+.pmp", "Dress.pmp"), string.Empty) != -1 || Pick("Dress", [], string.Empty) != -1)
            throw new InvalidOperationException("The character's body mod comes before the mod's name, and the player chooses when neither tells one version.");
        if (ModName("Simply Lewd Happis", "Simply Lewd Happis v1 - Everything") != "Simply Lewd Happis v1 - Everything" || ModName("Ladies", "Large (Erect)") != "Ladies - Large (Erect)")
            throw new InvalidOperationException("A version without a name of its own must be told apart from other mods' versions.");
    }
#endif
}
