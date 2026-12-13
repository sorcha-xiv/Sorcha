using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;

namespace Sorcha;

// The one control for sharing the player's looks with every sync pair (LookShare): a checkbox at the top of Saved looks,
// and /sorcha share on|off. It is global: a sync plugin sends the share to every pair, with no way to pick who.
// /sorcha share check reads what the target shares (the player's own character without a target), which proves a
// share arrived before anything uses it.
internal sealed partial class SorchaWindow
{
    private const string LookSharingTooltip = "Everyone who syncs with you gets the mods you have on and their options,\n"
        + "so their Sorcha can show your look on a partner. No mod file is sent.\n"
        + "Turning it off stops sharing; players who already received it keep it.";

    private void DrawLookSharing()
    {
        var enabled = lookShare.Enabled;
        if (ImGui.Checkbox("Share my looks with my sync pairs", ref enabled))
            lookShare.SetEnabled(enabled);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(lookShare.Enabled && lookShare.PublishedCarrier is null ? $"{LookSharingTooltip}\n\n{lookShare.Status}" : LookSharingTooltip);
        ImGui.Spacing();
    }

    public void SetLookSharing(bool enabled)
    {
        lookShare.SetEnabled(enabled);
        var detail = enabled ? "Sharing your looks with your sync pairs." : lookShare.Status;
        Trace(enabled ? "share.on" : "share.off", true, detail);
        chatGui.Print($"[Sorcha] {detail}");
    }

    public void CheckTargetShare()
    {
        string detail;
        if (objectTable.LocalPlayer is not { } player)
            detail = "Your character is not drawn yet.";
        else
        {
            var target = player.TargetObject as IPlayerCharacter;
            var who = target is null ? "Your character" : "Your target";
            detail = lookShare.ReadFrom(target ?? player) is { } shared
                ? $"{who} shares a look: {shared.Mods.Length} mods, {shared.Mods.Count(mod => mod.Website.Length > 0)} with a page."
                : $"{who} shares no look Sorcha can read.";
        }
        Trace("share.check", true, detail);
        chatGui.Print($"[Sorcha] {detail}");
    }
}
