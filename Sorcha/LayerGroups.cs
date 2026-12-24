namespace Sorcha;

// The Current look page's rows grouped under the part each layer's mod belongs to, so emotes do not mix with clothes.
// Groups follow the navigation's section order; inside a group the rows keep the stack's order, top first, so Penumbra's
// priority still reads from the top. Mods that replace the same files are nearly always in one part, and a row's
// "Wins over" tooltip still names a winner in another part.
internal static class LayerGroups
{
    // sections: each layer's section index, top layer first. Returns every section present, in section order, with its
    // layers' indexes in stack order.
    public static (int Section, int[] Layers)[] Group(IReadOnlyList<int> sections)
        => [.. Enumerable.Range(0, sections.Count)
            .GroupBy(index => sections[index])
            .OrderBy(group => group.Key)
            .Select(group => (group.Key, group.ToArray()))];

#if DEBUG
    public static void SelfCheck()
    {
        var groups = Group([2, 5, 0, 2, 5]);
        if (groups.Length != 3
            || groups[0].Section != 0 || !groups[0].Layers.SequenceEqual([2])
            || groups[1].Section != 2 || !groups[1].Layers.SequenceEqual([0, 3])
            || groups[2].Section != 5 || !groups[2].Layers.SequenceEqual([1, 4])
            || Group([]).Length != 0)
            throw new InvalidOperationException("Sorcha's layer grouping self-check failed.");
    }
#endif
}
