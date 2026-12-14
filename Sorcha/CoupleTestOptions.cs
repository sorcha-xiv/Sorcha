using System.Globalization;

namespace Sorcha;

// What /sorcha test couple tries (SorchaWindow.CoupleTest.cs), from its arguments:
//   <XIV Mod Archive id> [<actor pose #> <partner pose #>] [place <side> <up> <forward> <turn> <height>]
//   [self <side> <up> <forward> <turn>] [view <degrees>] [hold <seconds>] [relook] [group]
// Pose numbers count from 1 in the pack's order; place saves a partner placement for the test's card first
// (PosePlacement: meters, degrees, and the height as a share of the actor's), self the actor's own placement from its
// spot (SorchaWindow.PartnerPlacement.cs); view turns the pair by that many degrees
// once both hold their poses, to see them from another side; hold is how long they are held for a recording; relook then
// brings the partner back as a copy of the actor and then as the other gender again, as picks under Partner looks like
// do, and checks it all again each time; group then adds everyone (SorchaWindow.PoseCast.cs) and checks each partner.
internal sealed record CoupleTestOptions(string ModId, int? ActorPose, int? PartnerPose, PosePlacement? Placement, float ViewDegrees, int HoldSeconds,
    bool Relook = false, bool Group = false, PosePlacement? Self = null)
{
    public const int DefaultHoldSeconds = 10;
    private const int MaxHoldSeconds = 60;

    // Null for anything else, so a mistyped test runs nothing.
    public static CoupleTestOptions? Parse(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words is not [var modId, ..] || modId.Length is 0 or > 9 || !modId.All(char.IsAsciiDigit))
            return null;
        var options = new CoupleTestOptions(modId, null, null, null, 0f, DefaultHoldSeconds);
        var at = 1;
        if (words.Length >= at + 2 && Count(words[at]) is { } actor && Count(words[at + 1]) is { } partner)
        {
            options = options with { ActorPose = actor, PartnerPose = partner };
            at += 2;
        }
        while (at < words.Length)
        {
            switch (words[at])
            {
                case "place" when words.Length >= at + 6 && Numbers(words.AsSpan(at + 1, 5)) is [var side, var up, var forward, var turn, var height]:
                    var placement = new PosePlacement(side, up, forward, turn, height);
                    if (placement.Clamped() != placement)
                        return null;
                    options = options with { Placement = placement };
                    at += 6;
                    break;
                case "self" when words.Length >= at + 5 && Numbers(words.AsSpan(at + 1, 4)) is [var selfSide, var selfUp, var selfForward, var selfTurn]:
                    var self = new PosePlacement(selfSide, selfUp, selfForward, selfTurn, 1f);
                    if (self.Clamped() != self)
                        return null;
                    options = options with { Self = self };
                    at += 5;
                    break;
                case "view" when words.Length >= at + 2 && Numbers(words.AsSpan(at + 1, 1)) is [var view] && MathF.Abs(view) <= 180f:
                    options = options with { ViewDegrees = view };
                    at += 2;
                    break;
                case "hold" when words.Length >= at + 2 && int.TryParse(words[at + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var hold)
                    && hold is >= 1 and <= MaxHoldSeconds:
                    options = options with { HoldSeconds = hold };
                    at += 2;
                    break;
                case "relook":
                    options = options with { Relook = true };
                    at++;
                    break;
                case "group":
                    options = options with { Group = true };
                    at++;
                    break;
                default:
                    return null;
            }
        }
        return options;
    }

    private static int? Count(string word)
        => int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count is >= 1 and <= 256 ? count : null;

    private static float[]? Numbers(ReadOnlySpan<string> words)
    {
        var numbers = new float[words.Length];
        for (var i = 0; i < words.Length; i++)
        {
            if (!float.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) || !float.IsFinite(numbers[i]))
                return null;
        }
        return numbers;
    }

#if DEBUG
    public static void SelfCheck()
    {
        var full = Parse("16704 3 2 place 0 0 0.45 180 1.1 view 90 hold 20");
        if (Parse("164975") != new CoupleTestOptions("164975", null, null, null, 0f, DefaultHoldSeconds)
            || full != new CoupleTestOptions("16704", 3, 2, new PosePlacement(0f, 0f, 0.45f, 180f, 1.1f), 90f, 20)
            || Parse("16704 view -90") is not { ActorPose: null, ViewDegrees: -90f, Relook: false, Group: false }
            || Parse("16704 hold 3 relook") is not { HoldSeconds: 3, Relook: true, Group: false }
            || Parse("16704 1 2 group") is not { ActorPose: 1, PartnerPose: 2, Group: true }
            || Parse("16704 self 0.3 -0.2 0 90 hold 3") is not { Self: { Side: 0.3f, Up: -0.2f, Forward: 0f, Turn: 90f, Height: 1f }, HoldSeconds: 3, Placement: null })
            throw new InvalidOperationException("The couple test's options must be read from its arguments.");
        foreach (var refused in (string[])["", "abc", "1234567890", "16704 0 1", "16704 3", "16704 place 0 0 0 0", "16704 place 9 0 0 0 1",
            "16704 view 200", "16704 hold 0", "16704 hold 90", "16704 dance",
            "16704 self 0 0 0", "16704 self 0 9 0 0"])
        {
            if (Parse(refused) is not null)
                throw new InvalidOperationException($"The couple test must refuse \"{refused}\".");
        }
    }
#endif
}
