using System.Buffers.Binary;
using System.Text.Json;

namespace Sorcha;

// One mod of a shared look: its name, its own page (meta.json Website, untrusted, never opened as is), the options it
// has on, by option group, and its priority in the sender's collection, which decides between two mods on one file (0 in
// a share written before it was sent).
internal sealed record SharedMod(string Name, string Website, Dictionary<string, string[]> Options, int Priority = 0);

// A look a Sorcha player shares with every sync pair (LookShare): the mods on in the player's collection with their
// options and pages, so a recipient's Sorcha can fetch the mods itself; no mod file travels.
//
// It rides in the character's skeleton bind-point file (.eid, EidPath). The game loads that file at every redraw, and
// Lightless remembers an .eid file it sees replaced for the player and sends it to every pair from then on. The game's
// own file is a 16-byte header ("die\0", a version, the entry count, 4 unused bytes) and that count of 64-byte entries
// (c1301: 49 entries, 3152 bytes), and the game reads only those entries, so the carrier is the game's file unchanged,
// then the share as JSON, its length (4 bytes, little-endian) and Trailer. A file of any other layout gets nothing
// appended. A share read from another character is untrusted: its size, counts and lengths are bounded (IsSane).
internal sealed record SharedLook(int Version, SharedMod[] Mods)
{
    public const int CurrentVersion = 1;
    // A carrier larger than this is not read, a share larger than MaxShareBytes not written.
    public const int MaxCarrierBytes = 64 * 1024 + MaxShareBytes;
    private const int MaxShareBytes = 256 * 1024;
    private const int MaxMods = 1024;
    private const int MaxText = 512;
    private const int MaxOptions = 256;
    private const int EidHeader = 16;
    private const int EidEntry = 64;
    private static readonly byte[] EidMagic = "die\0"u8.ToArray();
    private static readonly byte[] Trailer = "SorchaSharedLook"u8.ToArray();

    public static string EidPath(ushort raceSexId) => $"chara/human/c{raceSexId:D4}/skeleton/base/b0001/eid_c{raceSexId:D4}b0001.eid";

    // The game's bind-point file with this share after it, or null when the file is not the layout above or the share
    // is too large.
    public byte[]? PackInto(byte[] eid)
    {
        if (!IsKnownEid(eid))
            return null;
        var share = JsonSerializer.SerializeToUtf8Bytes(this);
        if (share.Length > MaxShareBytes)
            return null;
        var carrier = new byte[eid.Length + share.Length + sizeof(int) + Trailer.Length];
        eid.CopyTo(carrier, 0);
        share.CopyTo(carrier, eid.Length);
        BinaryPrimitives.WriteInt32LittleEndian(carrier.AsSpan(eid.Length + share.Length), share.Length);
        Trailer.CopyTo(carrier, carrier.Length - Trailer.Length);
        return carrier;
    }

    // The share a carrier holds, or null for a plain bind-point file, a damaged carrier or an unknown version.
    public static SharedLook? ReadFrom(ReadOnlySpan<byte> carrier)
    {
        if (carrier.Length > MaxCarrierBytes || carrier.Length < EidHeader + sizeof(int) + Trailer.Length
            || !carrier[^Trailer.Length..].SequenceEqual(Trailer))
            return null;
        var lengthAt = carrier.Length - Trailer.Length - sizeof(int);
        var length = BinaryPrimitives.ReadInt32LittleEndian(carrier[lengthAt..]);
        if (length <= 0 || length > MaxShareBytes || length > lengthAt - EidHeader)
            return null;
        try
        {
            return JsonSerializer.Deserialize<SharedLook>(carrier.Slice(lengthAt - length, length)) is { } look && IsSane(look) ? look : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsKnownEid(byte[] eid)
    {
        if (eid.Length < EidHeader || !eid.AsSpan(0, EidMagic.Length).SequenceEqual(EidMagic))
            return false;
        var count = BinaryPrimitives.ReadInt32LittleEndian(eid.AsSpan(8));
        return count >= 0 && EidHeader + (long)count * EidEntry == eid.Length;
    }

    // Also checks a share kept with a saved partner look (SavedShare), read back from disk.
    public static bool IsSane(SharedLook look)
        => look.Version == CurrentVersion && look.Mods is { Length: <= MaxMods } && look.Mods.All(IsSane);

    private static bool IsSane(SharedMod mod)
        => mod is { Name.Length: > 0 and <= MaxText, Website.Length: <= MaxText, Options.Count: <= MaxOptions }
            && mod.Options.All(group => group.Key.Length <= MaxText && group.Value is { Length: <= MaxOptions }
                && group.Value.All(option => option is { Length: <= MaxText }));

    // The mods a recipient will accept. One past the limits would make the whole share unreadable, so it is left out, or
    // sent without its page when only that is too long.
    public static SharedMod[] Sendable(IEnumerable<SharedMod> mods)
        => mods.Select(mod => mod.Website.Length > MaxText ? mod with { Website = string.Empty } : mod).Where(IsSane).Take(MaxMods).ToArray();

#if DEBUG
    public static void SelfCheck()
    {
        var eid = new byte[EidHeader + 2 * EidEntry];
        EidMagic.CopyTo(eid, 0);
        "2101"u8.CopyTo(eid.AsSpan(4));
        BinaryPrimitives.WriteInt32LittleEndian(eid.AsSpan(8), 2);
        eid[EidHeader] = (byte)'j';
        var look = new SharedLook(CurrentVersion, [new SharedMod("Jacket", "https://www.xivmodarchive.com/modid/1", new() { ["Color"] = ["Red"] }, 7)]);
        if (look.PackInto(eid) is not { } carrier || !carrier.AsSpan(0, eid.Length).SequenceEqual(eid)
            || ReadFrom(carrier) is not { Mods: [{ Name: "Jacket", Website: "https://www.xivmodarchive.com/modid/1", Priority: 7 } mod] } || mod.Options["Color"] is not ["Red"])
            throw new InvalidOperationException("A shared look rides after the game's bind-point file, which stays unchanged, and reads back.");

        var grown = eid.Concat(new byte[1]).ToArray();
        var wrongMagic = (byte[])eid.Clone();
        wrongMagic[0] = (byte)'x';
        if (look.PackInto(grown) is not null || look.PackInto(wrongMagic) is not null || look.PackInto([]) is not null)
            throw new InvalidOperationException("Only a bind-point file of the known layout carries a share.");

        var damaged = (byte[])carrier.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(damaged.Length - Trailer.Length - sizeof(int)), carrier.Length);
        var unknown = new SharedLook(CurrentVersion + 1, look.Mods).PackInto(eid)!;
        var nameless = new SharedLook(CurrentVersion, [look.Mods[0] with { Name = string.Empty }]).PackInto(eid)!;
        if (ReadFrom(eid) is not null || ReadFrom(damaged) is not null || ReadFrom(unknown) is not null || ReadFrom(nameless) is not null)
            throw new InvalidOperationException("A plain bind-point file, a damaged carrier, an unknown version and a nameless mod read as no share.");

        var tooLong = new string('a', MaxText + 1);
        var sent = Sendable([look.Mods[0] with { Website = tooLong }, look.Mods[0] with { Name = string.Empty },
            look.Mods[0] with { Options = new() { ["Color"] = [tooLong] } }, look.Mods[0]]);
        if (sent is not [{ Name: "Jacket", Website: "" }, { Website.Length: > 0 }] || ReadFrom(new SharedLook(CurrentVersion, sent).PackInto(eid)!) is null)
            throw new InvalidOperationException("A mod past the limits must not make the share unreadable.");
    }
#endif
}
