using System.Buffers.Binary;

namespace Sorcha;

// Which bodies an animation file (.pap) moves without stretching them. A .pap names the skeleton it was made for in its
// header (1301: Au Ra men), whatever race's path a mod puts it on. The game converts it for a character whose skeleton
// file (.sklb) lists that skeleton as a parent, and otherwise plays it as it is: the bones then take the other race's
// lengths (a Roegadyn man's file puts a Viera woman's arms at 2.6 times their distance from the shoulder). Every tall
// race's skeleton takes Midlander men's files (c0101), including those that list no parent.
internal static class AnimationSkeletons
{
    public const int SharedByAll = 101;
    private const int RoegadynMan = 901;
    private const int HrothgarMan = 1501;
    // The start of each file that holds what is read here.
    public const int PapHeader = 12;
    private const int SklbHeader = 40;
    private const uint None = uint.MaxValue;

    // The skeleton a .pap was made for, or null for anything else.
    public static int? MadeFor(ReadOnlySpan<byte> pap)
        => pap.Length >= PapHeader && pap.StartsWith("pap "u8) ? BinaryPrimitives.ReadUInt16LittleEndian(pap[10..]) : null;

    // The skeletons whose animations a race's skeleton file takes: its own, its parents and c0101. Its header holds its own
    // code at 20, then up to four parents.
    public static HashSet<int> TakenBy(int raceSexId, ReadOnlySpan<byte> sklb)
    {
        HashSet<int> taken = [raceSexId, SharedByAll];
        // Hrothgar men list no such parent, but their body is a Roegadyn man's and mods make one file for both.
        if (raceSexId == HrothgarMan)
            taken.Add(RoegadynMan);
        if (sklb.Length >= SklbHeader && sklb.StartsWith("blks0031"u8))
            for (var at = 24; at < SklbHeader; at += 4)
                if (BinaryPrimitives.ReadUInt32LittleEndian(sklb[at..]) is not None and < 10000 and var parent)
                    taken.Add((int)parent);
        return taken;
    }

    // A skeleton as the partner's message names it: c0801 is also every other woman's parent, but Lalafell.
    public static string Body(int skeleton) => skeleton == 801 ? "women" : PreviewCheck.Body(skeleton.ToString("D4", System.Globalization.CultureInfo.InvariantCulture));

#if DEBUG
    public static void SelfCheck()
    {
        // The headers of the game's female Viera skeleton (parents c0101 and c0801) and of a Roegadyn man's emote.
        var viera = Convert.FromHexString("626C6B73303033313000000060010000FFFF0000090700006500000021030000FFFFFFFFFFFFFFFF");
        var emote = Convert.FromHexString("706170200100020001008503");
        if (MadeFor(emote) != RoegadynMan || MadeFor(emote.AsSpan(0, 11)) is not null || MadeFor(viera) is not null
            || !TakenBy(1801, viera).SetEquals([1801, 101, 801]) || !TakenBy(HrothgarMan, []).SetEquals([HrothgarMan, 101, RoegadynMan])
            || Body(801) != "women" || Body(RoegadynMan) != "Roegadyn men")
            throw new InvalidOperationException("An animation's skeleton and the skeletons a race takes must be read from the files' headers.");
    }
#endif
}
