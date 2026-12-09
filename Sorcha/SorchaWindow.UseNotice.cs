using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The use notice the player accepts once, before the first studio session enters GPose. It states the AGPL's own
// no-warranty terms and the risks Sorcha cannot control; it is an acknowledgment, not extra license terms, since the
// AGPL lets anyone run the program unconditionally. Raise UseNoticeVersion when the text changes in substance, so every
// player accepts the new one.
internal sealed partial class SorchaWindow
{
    private const int UseNoticeVersion = 1;

    private bool NeedsUseNotice => settings.AcceptedNotice < UseNoticeVersion;

    // Drawn inside the onboarding card (DrawOnboarding), which keeps its Close Sorcha row under it.
    private void DrawUseNotice()
    {
        ImGui.TextColored(AccentGold, "BEFORE YOU START");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.Text("Use Sorcha at your own risk");
        ImGui.Spacing();
        ImGui.TextWrapped("Sorcha is a free personal project, shared as is under the GNU AGPL-3.0 with no warranty of any kind. Its authors are not liable for anything that comes from using it.");
        ImGui.Spacing();
        ImGui.TextWrapped("It runs only on your PC, so its authors cannot see, fix or undo what happens there.");
        ImGui.Spacing();
        ImGui.TextWrapped("Plugins like Sorcha go against Square Enix's terms of service, and using them can put your account at risk.");
        ImGui.Spacing();
        ImGui.TextWrapped("Mods come from their creators and from sites Sorcha does not run. Sorcha does not review them, so install only what you trust.");
        ImGui.Spacing();
        WrappedText(Muted, "The full license is the LICENSE file beside Sorcha's files.");
        ImGui.Spacing();
        if (!PrimaryButton("I understand", ButtonHeight.Action))
            return;
        settings.AcceptedNotice = UseNoticeVersion;
        Trace("notice.accepted", true, $"Use notice {UseNoticeVersion} accepted.");
    }
}
