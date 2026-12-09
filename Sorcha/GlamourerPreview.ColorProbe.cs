using Glamourer.Api.Enums;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// Presentation-test support: checks NativeColors against the colors the game draws. The actor's state is reverted to
// the game's (every advanced color back to Game, which then follows the customization), customizations are applied
// without any advanced color, and the colors Glamourer reads from the game are compared with NativeColors.Natural.
// Cancel afterwards puts the session's original appearance back.
//
// The revert and the probe run in separate frames. When the revert changes the model (a worn look of another race or
// gender), Glamourer's ResetState redraws the actor under its own temporary lock (ActorState.TempLock, key 1337) and
// refuses every key-0 call with InvalidKey until the new model is created, so the test waits for ColorProbeReady.
internal sealed partial class GlamourerPreview
{
    private static readonly string[] ProbedColors =
        ["SkinDiffuse", "HairDiffuse", "HairHighlight", "LeftEye", "RightEye", "FeatureColor", "LipDiffuse", "DecalColor",
         "FacePaintUvMultiplier", "FacePaintUvOffset"];

    // Null when the actor's state is back to the game's; else why not.
    public string? RevertForColorProbe()
    {
        if (activeObjectIndex is not { } objectIndex || !CheckApi())
            return "No actor is connected.";
        IsActive = true;
        HasLookChanges = true;
        var revert = revertState.Invoke(objectIndex, Key, ApplyFlag.Once | ApplyFlag.Customization | ApplyFlag.Equipment);
        return revert is GlamourerApiEc.Success or GlamourerApiEc.NothingDone ? null : $"Glamourer could not revert the actor: {revert}.";
    }

    // Whether Glamourer answers for the actor again, that is, a redraw started by RevertForColorProbe has finished.
    public bool ColorProbeReady => activeObjectIndex is { } objectIndex && getState.Invoke(objectIndex, Key).Item1 != GlamourerApiEc.InvalidKey;

    // Null when every probed color matched; else what differed, as palette bytes (expected/actual). Runs after
    // RevertForColorProbe once ColorProbeReady.
    public string? NaturalColorMismatches(out int compared)
    {
        compared = 0;
        if (activeObjectIndex is not { } objectIndex || !CheckApi())
            return "No actor is connected.";

        var facePaint = controls.FirstOrDefault(control => control.Field == "FacePaint")?.Choices.FirstOrDefault(choice => choice.Value != 0)?.Value ?? 1;
        (string Field, int Value)[][] cases =
        [
            [],
            [("SkinColor", 10), ("HairColor", 20), ("EyeColorLeft", 30), ("EyeColorRight", 40), ("TattooColor", 50)],
            [("HairColor", 21)],
            [("Highlights", 128), ("HighlightsColor", 60)],
            [("Lipstick", 128), ("LipColor", 5)],
            [("Lipstick", 128), ("LipColor", 130)],
            [("FacePaint", facePaint), ("FacePaintColor", 7)],
            [("FacePaint", facePaint), ("FacePaintColor", 140), ("FacePaintReversed", 128)],
            [("FacePaintColor", 20), ("LipColor", 140)],
            [("FacePaintColor", 150), ("LipColor", 20)],
        ];
        var mismatches = new List<string>();
        foreach (var change in cases)
        {
            var (readResult, state) = getState.Invoke(objectIndex, Key);
            if (readResult != GlamourerApiEc.Success || state?["Customize"] is not JObject)
                return $"Glamourer could not read the actor: {readResult}.";
            var candidate = (JObject)state.DeepClone();
            foreach (var parameter in (candidate["Parameters"] as JObject)?.Properties().Select(property => property.Value).OfType<JObject>() ?? [])
                parameter["Apply"] = false;
            foreach (var (field, value) in change)
                SetField((JObject)candidate["Customize"]!, field, value);
            var result = applyState.Invoke(candidate, objectIndex, Key, CustomizeFlags);
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
                return $"Glamourer rejected probe {string.Join(",", change.Select(item => item.Field))}: {result}.";
            var (afterResult, after) = getState.Invoke(objectIndex, Key);
            if (afterResult != GlamourerApiEc.Success || after?["Customize"] is not JObject customize || after["Parameters"] is not JObject parameters)
                return $"Glamourer could not read the actor back: {afterResult}.";
            var expected = NativeColors.Natural(palette, customize);
            var label = change.Length == 0 ? "start" : string.Join(",", change.Select(item => $"{item.Field}={item.Value}"));
            foreach (var name in ProbedColors)
            {
                if (!expected.TryGetValue(name, out var want) || parameters[name] is not JObject got)
                    continue;
                compared++;
                var actual = NativeColors.Keys(want.Length).Select(key => got[key]?.Value<float>() ?? float.NaN).ToArray();
                // The game darkens face paint by up to 3 steps; every other color matched to the byte.
                var tolerance = (name == "DecalColor" ? 4f : 1.5f) / 255f;
                if (want.Zip(actual).Any(pair => !(Math.Abs(pair.First - pair.Second) <= tolerance)))
                    mismatches.Add(want.Length == 1
                        ? $"{label} {name} {want[0]}/{actual[0]}"
                        : $"{label} {name} {Bytes(want)}/{Bytes(actual)} at [{string.Join(",", PaletteIndices(actual).Take(8))}] nearest [{string.Join(",", Nearest(actual))}]");
            }
        }
        foreach (var mismatch in mismatches)
            log.Information("[Colors] {Mismatch}", mismatch);
        return mismatches.Count == 0 ? null : string.Join("; ", mismatches.Take(4)) + $" ({mismatches.Count} in all, dalamud.log lists them)";
    }

    // Whether the actor's advanced color now is the game's color for its customization, as palette bytes (actual and
    // expected) for the test's trace.
    public (bool Follows, string Detail) ColorFollows(string name)
    {
        var (result, state) = activeObjectIndex is { } objectIndex ? getState.Invoke(objectIndex, Key) : (GlamourerApiEc.ActorNotFound, null);
        if (result != GlamourerApiEc.Success || state?["Customize"] is not JObject customize
            || state["Parameters"]?[name] is not JObject got || !NativeColors.Natural(palette, customize).TryGetValue(name, out var want))
            return (false, $"Glamourer did not report {name}: {result}.");
        var actual = NativeColors.Keys(want.Length).Select(key => got[key]?.Value<float>() ?? float.NaN).ToArray();
        return (want.Zip(actual).All(pair => Math.Abs(pair.First - pair.Second) <= 1.5f / 255f), $"{Bytes(actual)} (game {Bytes(want)})");
    }

    private string PaletteBytes(int index)
    {
        var color = NativeColors.Color(palette, index);
        return $"{index}:{color & 0xFF}.{(color >> 8) & 0xFF}.{(color >> 16) & 0xFF}.{color >> 24}";
    }

    // The three palette entries closest to a color (RGB, and alpha when given), as index:bytes.
    private IEnumerable<string> Nearest(float[] color)
    {
        var target = color.Select(value => value * 255f).ToArray();
        return Enumerable.Range(0, palette.Length / 4)
            .Select(index => (Index: index, Distance: target.Select((value, channel) => MathF.Pow(palette[index * 4 + channel] - value, 2)).Sum()))
            .OrderBy(entry => entry.Distance).Take(3).Select(entry => PaletteBytes(entry.Index));
    }

    // Where the palette holds a color (RGB within one step), for finding the table the game drew it from.
    private IEnumerable<int> PaletteIndices(float[] color)
    {
        var rgb = color.Take(3).Select(value => (int)MathF.Round(value * 255f)).ToArray();
        for (var index = 0; index * 4 + 3 < palette.Length; index++)
            if (Math.Abs(palette[index * 4] - rgb[0]) <= 1 && Math.Abs(palette[index * 4 + 1] - rgb[1]) <= 1 && Math.Abs(palette[index * 4 + 2] - rgb[2]) <= 1)
                yield return index;
    }

    private static string Bytes(float[] values) => string.Join(".", values.Select(value => float.IsNaN(value) ? "?" : MathF.Round(value * 255f).ToString("0")));
}
