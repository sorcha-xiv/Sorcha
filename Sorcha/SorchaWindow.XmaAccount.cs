using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The XIV Mod Archive account (NSFW mods through the player's XMA sign-in, XmaAccount), a person icon at the right edge
// of the navigation's title. It is in the navigation rather than beside the XMA tab's pager because the sign-in applies
// to every part's search, not one list. Its glyph and color are the state, its tooltip names it, and a click opens a
// small menu under it that says what signing in does before any window opens. While the sign-in window is up or the
// sign-in is checked, the icon waits, and the status line under the part list says what the player has to do
// (XmaAccount.Status).
internal sealed partial class SorchaWindow
{
    private const string XmaAccountMenu = "##SorchaXmaAccount";

    private void DrawXmaAccount(float scale)
    {
        var account = xma.Account;
        var state = account.State;
        var (icon, color, tooltip) = state switch
        {
            XmaSignIn.SignedIn => (FontAwesomeIcon.UserCheck, AccentGold, "Signed in to XIV Mod Archive: NSFW mods are included."),
            XmaSignIn.NsfwOff => (FontAwesomeIcon.UserCheck, Warning, "Signed in to XIV Mod Archive, but NSFW Content is off in your Dashboard."),
            XmaSignIn.Expired => (FontAwesomeIcon.UserTimes, Warning, "Your XIV Mod Archive sign-in ended."),
            XmaSignIn.CheckFailed => (FontAwesomeIcon.UserTimes, Warning, "Sorcha could not check your XIV Mod Archive sign-in."),
            XmaSignIn.SigningIn => (FontAwesomeIcon.UserClock, Muted, "Signing in to XIV Mod Archive..."),
            XmaSignIn.Checking => (FontAwesomeIcon.UserClock, Muted, "Checking your XIV Mod Archive sign-in..."),
            _ => (FontAwesomeIcon.User, Muted, "Sign in to XIV Mod Archive to see NSFW mods."),
        };
        ImGui.BeginDisabled(state is XmaSignIn.SigningIn or XmaSignIn.Checking);
        var open = IconButton(icon, tooltip, color);
        var below = new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + 2f * scale);
        ImGui.EndDisabled();
        if (open)
            ImGui.OpenPopup(XmaAccountMenu);
        ImGui.SetNextWindowPos(below, ImGuiCond.Appearing);
        if (!ImGui.BeginPopup(XmaAccountMenu))
            return;
        CloseOnEscape();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 320f * scale);
        switch (state)
        {
            case XmaSignIn.SignedOut:
                ImGui.TextUnformatted("Sign in to XIV Mod Archive to include NSFW mods in its searches.");
                // Not WrappedText: its wrap at the window's edge would let this auto-sized menu grow to any width.
                ImGui.PushStyleColor(ImGuiCol.Text, Muted);
                ImGui.TextUnformatted("XIV Mod Archive signs in with Discord, in a window Sorcha opens; if the Discord app is open, it may ask you there. Sorcha keeps your XIV Mod Archive sign-in and deletes Discord's once you are done. NSFW Content must also be on in your XIV Mod Archive Dashboard.");
                ImGui.PopStyleColor();
                XmaAccountButton("Sign in", account.SignIn, primary: true);
                break;
            case XmaSignIn.SignedIn:
                ImGui.TextUnformatted("Signed in to XIV Mod Archive. Its searches include NSFW mods.");
                XmaAccountButton("Sign out", account.SignOut);
                break;
            case XmaSignIn.NsfwOff:
                ImGui.TextUnformatted(XmaAccount.NsfwOffHelp);
                XmaAccountButton("Open the Dashboard", () => Dalamud.Utility.Util.OpenLink(XmaAccount.DashboardPage), primary: true);
                ImGui.SameLine();
                XmaAccountButton("Check again", account.CheckAgain);
                ImGui.SameLine();
                XmaAccountButton("Sign out", account.SignOut);
                break;
            case XmaSignIn.Expired:
                ImGui.TextUnformatted("Your XIV Mod Archive sign-in ended, so NSFW mods are hidden.");
                XmaAccountButton("Sign in again", account.SignIn, primary: true);
                ImGui.SameLine();
                XmaAccountButton("Sign out", account.SignOut);
                break;
            case XmaSignIn.CheckFailed:
                ImGui.TextUnformatted("Sorcha could not check your XIV Mod Archive sign-in, so NSFW mods are hidden.");
                XmaAccountButton("Check again", account.CheckAgain, primary: true);
                ImGui.SameLine();
                XmaAccountButton("Sign out", account.SignOut);
                break;
            default:
                // Checking or signing in: the icon is disabled, so a menu left open just closes.
                ImGui.CloseCurrentPopup();
                break;
        }
        ImGui.PopTextWrapPos();
        ImGui.EndPopup();
    }

    private static void XmaAccountButton(string label, Action action, bool primary = false)
    {
        var clicked = primary ? PrimaryButton(label, ButtonHeight.Row, FitWidth(label)) : SecondaryButton(label, ButtonHeight.Row, FitWidth(label));
        if (!clicked)
            return;
        action();
        ImGui.CloseCurrentPopup();
    }
}
