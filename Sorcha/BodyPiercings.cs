namespace Sorcha;

// Whether a piercing mod goes through the body's skin, so that it fits one body mod and not another, or only through the
// face, which body mods leave alone. The bones its models move with say: a nipple, navel or hip piercing follows the
// trunk, a lip ring only the face.
internal static class BodyPiercings
{
    private const long MostModelBytes = 32 * 1024 * 1024;
    // The hips, spine and breasts. The upper spine and neck (j_sebo_c, j_kubi) also carry neck and collar jewellery.
    private static readonly string[] TrunkBones = ["j_kosi", "j_sebo_a", "j_sebo_b", "j_mune_l", "j_mune_r"];
    private static readonly EnumerationOptions ModelSearch = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    // Reads the mod's models up to the first on the trunk, off the framework thread. A folder that cannot be read has none.
    public static bool In(string modFolder)
    {
        try
        {
            return new DirectoryInfo(modFolder).EnumerateFiles("*.mdl", ModelSearch)
                .Any(file => file.Length <= MostModelBytes && ModelFile.Parse(File.ReadAllBytes(file.FullName)) is { } model && OnTrunk(model.Bones));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool OnTrunk(string[] bones) => bones.Any(TrunkBones.Contains);

#if DEBUG
    public static void SelfCheck()
    {
        // The bones of [TWV] Pierce Me Pretty's barbell, [Yawn] Canis Hip Piercings and Fang Piercings.
        if (!OnTrunk(["j_asi_a_l", "j_asi_a_r", "j_kosi", "j_mune_l", "j_mune_r", "j_sebo_a", "j_sebo_b", "ya_fukubu_phys"])
            || !OnTrunk(["j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c"]) || OnTrunk(["j_f_umlip_02_l", "j_f_umlip_02_r"]) || OnTrunk([]))
            throw new InvalidOperationException("A piercing on the body must be told from one on the face.");
    }
#endif
}
