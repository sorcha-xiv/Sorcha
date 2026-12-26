using Dalamud.Bindings.ImGui;

namespace Sorcha;

// The details panel's main button installs an XIV Mod Archive mod together with the one-click mods its description
// calls required (XmaSearch.RequiredIds) that are not installed yet: the mod first, as its own tryout, then each required
// mod in the description's order, one tryout at a time, previewed under the mod as it arrives (StartTryout's over,
// PreviewOver). XMA's pacing holds: one click starts the chain, the linked pages were already read for the panel's linked
// cards, and each install reads only its own page and file through XmaClient. A failed or stopped tryout ends the
// chain; the mods it did not reach stay as linked cards. Another body mod than the character's is not one of them: it would
// replace the character's body, and Fit to my body gets it itself when a fit needs it. A mod hosted where Sorcha cannot install it is left out, so the
// details still say what is missing once the mod is installed (SorchaWindow.Requirements.cs).
internal sealed partial class SorchaWindow
{
    // Key: the clicked mod's card. Over: its installed directory once it arrived. Left: the required mods still to get.
    private sealed class RequiredChain(string key, Queue<OnlineEntry> left)
    {
        public string Key { get; } = key;
        public Queue<OnlineEntry> Left { get; } = left;
        public string? Over { get; set; }
    }

    private RequiredChain? requiredChain;
    // The required mods last worked out for the main button, kept while the page's linked cards and Penumbra's mod list
    // stay the same, since the button's tooltip asks every frame it is hovered.
    private (XmaSearch.Details Details, IReadOnlyList<OnlineEntry> Linked, IReadOnlyList<ModChoice> Mods, string Body, OnlineEntry[] Required, string Tooltip)? requiredShown;

    // The one-click mods the page's description calls required that are not installed, in its order, once every
    // linked page was read; empty before.
    private (OnlineEntry[] Required, string Tooltip) RequiredToGet(OnlineEntry entry, XmaSearch.Details details)
    {
        if (details.Required.Length == 0 || !xmaSearch.LinkedRead(details))
            return ([], string.Empty);
        var linked = xmaSearch.LinkedFor(entry, details);
        var mods = preview.Mods;
        var body = CharacterBodyMod;
        if (requiredShown is { } shown && ReferenceEquals(shown.Details, details) && ReferenceEquals(shown.Linked, linked) && ReferenceEquals(shown.Mods, mods) && shown.Body == body)
            return (shown.Required, shown.Tooltip);
        OnlineEntry[] required = [.. linked.Where(card => details.Required.Contains(card.Mod.Id) && !IsOtherBody(card, body) && GetsInOneClick(card))];
        var tooltip = required.Length == 0 ? string.Empty : $"Also installs {string.Join(", ", required.Select(card => card.Title))}";
        requiredShown = (details, linked, mods, body, required, tooltip);
        return (required, tooltip);
    }

    private bool GetsInOneClick(OnlineEntry card)
        => !IsPoseCard(card) && StateOf(card) is { Installed: null, OpensOnSite: false, CanFetch: true } state && (!state.Versions || FittingVersion(card) >= 0);

    private static bool IsOtherBody(OnlineEntry card, string characterBody)
        => characterBody.Length > 0 && BodyMods.OfTitle(ModCatalog.WithoutCreatorTags(card.Title)) is { } body && body.Label != characterBody;

    // The main button's click: the mod's own action, and the chain when that started the mod's tryout.
    private void RunOnlineActionWithRequired(OnlineEntry entry, XmaSearch.Details? details)
    {
        var required = details is null ? [] : RequiredToGet(entry, details).Required;
        RunOnlineAction(entry);
        if (required.Length > 0 && tryout is { Over: null, Finish: null } started && started.Entry.Mod.Key == entry.Mod.Key)
        {
            requiredChain = new RequiredChain(entry.Mod.Key, new Queue<OnlineEntry>(required));
            Trace("tryout.required", true, $"Mod {entry.Mod.Key}: {required.Length} required mod(s) follow it.");
        }
    }

    private void DrawRequiredTooltip(OnlineEntry entry, XmaSearch.Details? details)
    {
        if (details is not null && ImGui.IsItemHovered() && RequiredToGet(entry, details).Tooltip is { Length: > 0 } tooltip)
            ImGui.SetTooltip(tooltip);
    }

    // After a shown tryout: the chain's next required mod, previewed under the mod once it arrives. Any other tryout ends
    // the chain.
    private void ContinueRequired(Tryout finished, ModChoice arrived)
    {
        if (requiredChain is not { } chain)
            return;
        var ours = finished.Over is null
            ? finished.Entry.Mod.Key == chain.Key
            : chain.Over is not null && finished.Over.Equals(chain.Over, StringComparison.OrdinalIgnoreCase);
        if (!ours)
        {
            requiredChain = null;
            return;
        }
        chain.Over ??= arrived.Directory;
        while (chain.Left.TryDequeue(out var next))
        {
            if (InstalledOnline(next, null) is null && StartTryout(next, null, chain.Over))
                return;
        }
        requiredChain = null;
    }
}
