namespace Sorcha;

// The order of the Saved looks list, which the player sets by dragging a row. RecipeStore keeps it as a list of look
// ids in look-order.json. A look the list does not name yet (every look before the first drag, and each look saved
// since) comes first, by name, so a newly kept look is at the top.
internal static class LookOrder
{
    internal static AppearanceRecipe[] Sort(IEnumerable<AppearanceRecipe> looks, IReadOnlyList<string> order)
    {
        var position = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < order.Count; index++)
            position.TryAdd(order[index], index);
        return looks
            .OrderBy(look => position.TryGetValue(look.Id, out var at) ? at : -1)
            .ThenBy(look => look.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static T[] Move<T>(IReadOnlyList<T> items, int from, int to)
    {
        var moved = items.ToList();
        var item = moved[from];
        moved.RemoveAt(from);
        moved.Insert(to, item);
        return moved.ToArray();
    }

    // The whole list after a tab of it (My looks or Partners) was reordered: the tab's looks fill the places they held,
    // in their new order, and the other tab's looks keep theirs. reordered holds the same looks as the tab, by id.
    internal static AppearanceRecipe[] Within(IReadOnlyList<AppearanceRecipe> all, IReadOnlyList<AppearanceRecipe> reordered)
    {
        var inTab = reordered.Select(look => look.Id).ToHashSet(StringComparer.Ordinal);
        var next = 0;
        return all.Select(look => inTab.Contains(look.Id) ? reordered[next++] : look).ToArray();
    }

    // The row under the pointer while dragging: rows start every pitch (a row and the gap below it) from top, and the
    // pointer above or below the list means the first or last row. The dragged row moves there, so it stays under the
    // pointer and the next frame finds the same row.
    internal static int RowAt(float pointerY, float top, float pitch, int count)
        => Math.Clamp((int)MathF.Floor((pointerY - top) / pitch), 0, count - 1);

#if DEBUG
    public static void SelfCheck()
    {
        static AppearanceRecipe Look(string id, string name) => new(2, id, name, "{}", []);
        var a = Look("a", "Zebra");
        var b = Look("b", "apple");
        var c = Look("c", "Mango");
        var d = Look("d", "banana");

        // Nothing ordered yet: by name, ignoring case.
        if (string.Concat(Sort([a, b, c, d], []).Select(look => look.Id)) != "bdca")
            throw new InvalidOperationException("Unordered looks are not sorted by name.");
        // Ordered looks keep their place; unknown ids (a deleted look) are ignored; unlisted looks come first.
        if (string.Concat(Sort([a, b, c, d], ["C", "gone", "a", "b"]).Select(look => look.Id)) != "dcab")
            throw new InvalidOperationException("Ordered looks are not kept in their saved order.");

        var letters = new[] { "a", "b", "c", "d" };
        if (string.Concat(Move(letters, 0, 2)) != "bcad" || string.Concat(Move(letters, 3, 0)) != "dabc")
            throw new InvalidOperationException("Moving a look put it in the wrong place.");

        // Partner looks b and d swap; a and c stay where they were.
        if (string.Concat(Within([a, b, c, d], [d, b]).Select(look => look.Id)) != "adcb"
            || string.Concat(Within([a, b, c, d], [a, b, c, d]).Select(look => look.Id)) != "abcd")
            throw new InvalidOperationException("Reordering one tab moved the other tab's looks.");

        // Rows of 20 px with a 4 px gap from y = 100: the gap belongs to the row above it.
        if (RowAt(100f, 100f, 24f, 4) != 0 || RowAt(123.9f, 100f, 24f, 4) != 0 || RowAt(124f, 100f, 24f, 4) != 1
            || RowAt(10f, 100f, 24f, 4) != 0 || RowAt(500f, 100f, 24f, 4) != 3)
            throw new InvalidOperationException("The dragged look's row was misread.");
    }
#endif
}
