namespace Sorcha;

// Where a mod dragged on the Current look page lands in the layer stack (SorchaWindow.LayerRows.cs). The page shows the
// stack grouped by part, so a row's neighbours on screen need not be its neighbours in the stack. Only the dragged mod
// changes rank: it goes right next to the mod it was dropped at, and every other pair of layers keeps its order.
internal static class LayerOrder
{
    // layers: the stack, top first. fitOf: for each layer, the layer it is a body fit of, else -1 (BodyFit.FitSources).
    // moved and target: the layers of two rows. A row's fits move with it, and a drop beside a row clears that row's fits
    // too, since a fit shows only right over its original. Moving up lands above target, moving down below it.
    public static T[] Move<T>(IReadOnlyList<T> layers, IReadOnlyList<int> fitOf, int moved, int target)
    {
        if (moved == target)
            return [.. layers];
        bool InRow(int layer, int row) => layer == row || fitOf[layer] == row;
        var all = Enumerable.Range(0, layers.Count).ToArray();
        var row = all.Where(layer => InRow(layer, moved)).ToArray();
        var rest = all.Where(layer => !InRow(layer, moved)).ToArray();
        var at = target < moved
            ? Array.FindIndex(rest, layer => InRow(layer, target))
            : Array.FindLastIndex(rest, layer => InRow(layer, target)) + 1;
        return [.. rest.Take(at).Concat(row).Concat(rest.Skip(at)).Select(layer => layers[layer])];
    }

#if DEBUG
    public static void SelfCheck()
    {
        string[] plain = ["a", "b", "c"];
        int[] noFits = [-1, -1, -1];
        if (string.Concat(Move(plain, noFits, 2, 0)) != "cab"
            || string.Concat(Move(plain, noFits, 0, 1)) != "bac"
            || string.Concat(Move(plain, noFits, 0, 2)) != "bca"
            || string.Concat(Move(plain, noFits, 1, 1)) != "abc")
            throw new InvalidOperationException("A dragged layer landed in the wrong place.");

        // "A" is the fit of "a"; "x" is another part's layer between the two rows, which keeps its rank against "a".
        string[] fitted = ["A", "a", "x", "b"];
        int[] fits = [1, -1, -1, -1];
        if (string.Concat(Move(fitted, fits, 3, 1)) != "bAax"
            || string.Concat(Move(fitted, fits, 1, 3)) != "xbAa")
            throw new InvalidOperationException("A dragged layer and its body fit came apart.");
    }
#endif
}
