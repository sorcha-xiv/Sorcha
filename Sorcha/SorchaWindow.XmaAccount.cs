using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The XIV Mod Archive account (NSFW mods through the player's XMA sign-in, XmaAccount), a person icon at the right edge
// of the navigation's title. It is in the navigation rather than beside the XMA tab's pager because the sign-in applies
// to every part's search, not one list. Its glyph and color are the state, its tooltip names it, and a click opens a
// small menu under it with one line and its buttons. While the sign-in window is up or the sign-in is checked, a
// spinner stands in for the icon, and the status line under the part list says what the player has to do
// (XmaAccount.Status).
internal sealed partial class SorchaWindow
{
    private const string XmaAccountMenu = "##SorchaXmaAccount";
    private const string XmaAccountWait = "##XmaAccountWait";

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
        var open = false;
        if (state is XmaSignIn.SigningIn or XmaSignIn.Checking)
        {
            // A wait, not a control: nothing to click until the window or the check is done.
            var start = ImGui.GetCursorScreenPos();
            var size = new Vector2(HeightOf(ButtonHeight.Row));
            ImGui.Dummy(size);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(tooltip);
            DrawPictureSpinner(ImGui.GetWindowDrawList(), start, size, scale, XmaAccountWait, ActionSpinnerRadius);
        }
        else
        {
            ClearPictureWait(XmaAccountWait);
            open = IconButton(icon, tooltip, color);
        }
        var below = new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + StudioSpacing.Hairline * scale);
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
                ImGui.TextUnformatted("Sign in to XIV Mod Archive with Discord to see NSFW mods.");
                XmaAccountButton("Sign in", account.SignIn, primary: true);
                break;
            case XmaSignIn.SignedIn:
                ImGui.TextUnformatted("Signed in to XIV Mod Archive. NSFW mods are shown.");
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
                // Checking or signing in: the spinner replaces the icon, so a menu left open just closes.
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
