using Microsoft.Web.WebView2.Core;

namespace Sorcha;

// The player's XIV Mod Archive sign-in, in Sorcha's XMA browser (XmaAccount decides when and checks the result). XMA's
// only login is Discord's: /login redirects to discord.com/oauth2/authorize, which shows Discord's login when the
// browser has no Discord session, then sends the player back to XMA with its session cookie set.
//
// Boundaries while the window is up for it: top-level pages may also be on discord.com, and requests and frames may also
// reach Discord's hosts and hCaptcha, which Discord's login can ask for (XmaSignInRules); popups, permissions, downloads
// and dev tools stay off, and Sorcha reads nothing from the pages. The player types their Discord details into Discord's
// own page. Once the sign-in ends, however it ends, every site's storage and every cookie not on XMA's hosts are deleted
// from the profile (ForgetOtherSitesAsync): Discord keeps its account token in its site storage, and Sorcha must not keep
// it. So only XMA's session cookie stays, and a later sign-in asks for Discord's login again.
internal sealed partial class XmaBrowser
{
    // The longest a sign-in window waits for the player (Discord may email a code for a new location).
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(10);
    private int signInShown;

    // True while the window is up for the player to sign in.
    public bool SignInShown => Volatile.Read(ref signInShown) != 0;

    // Shows XMA's login and waits until the window is back on an XMA page (true) or the player closes it, the time runs
    // out or the browser closes (false). Whether XMA signed the player in is for the caller to check.
    public Task<bool> SignInAsync(CancellationToken cancellation)
        => RunAsync(window => window.SignInAsync(cancellation), cancellation);

    // Deletes XMA's session from the profile: every cookie but Cloudflare's passed check, and every site's storage.
    public Task SignOutAsync(CancellationToken cancellation)
        => RunAsync(window => window.SignOutAsync(), cancellation);

    private sealed partial class BrowserWindow
    {
        private const string CheckTitle = "Sorcha: XIV Mod Archive check";
        private const string SignInTitle = "Sorcha: sign in to XIV Mod Archive";
        private static readonly Size CheckSize = new(480, 640);
        private static readonly Size SignInSize = new(520, 760);

        // Completed with whether the window came back to XMA; null while no sign-in runs. Window thread only.
        private TaskCompletionSource<bool>? signIn;
        // Set by ShowOnNextPage until the next page starts loading. Window thread only.
        private bool showOnNextPage;

        public async Task<bool> SignInAsync(CancellationToken cancellation)
        {
            var request = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            signIn = request;
            try
            {
                Text = SignInTitle;
                ClientSize = Scaled(SignInSize);
                Core.Navigate($"https://{Host}/login");
                Volatile.Write(ref owner.signInShown, 1);
                ShowOnNextPage();
                var finished = await Task.WhenAny(request.Task, Task.Delay(SignInTimeout, cancellation)).ConfigureAwait(true);
                cancellation.ThrowIfCancellationRequested();
                return finished == request.Task && await request.Task.ConfigureAwait(true);
            }
            finally
            {
                signIn = null;
                showOnNextPage = false;
                Hide();
                Volatile.Write(ref owner.signInShown, 0);
                Text = CheckTitle;
                ClientSize = Scaled(CheckSize);
                if (!Volatile.Read(ref closed))
                {
                    Quietly(() => Core.Stop());
                    await ForgetOtherSitesAsync().ConfigureAwait(true);
                }
            }
        }

        public async Task<bool> SignOutAsync()
        {
            // An empty address asks for every cookie in the profile.
            foreach (var cookie in await Core.CookieManager.GetCookiesAsync(string.Empty).ConfigureAwait(true))
                if (!XmaSignInRules.IsCloudflareCookie(cookie.Name))
                    Core.CookieManager.DeleteCookie(cookie);
            await Core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllDomStorage).ConfigureAwait(true);
            return true;
        }

        // The sign-in is over once a page on XMA's site has loaded, other than /login itself (its Cloudflare check
        // reloads it): XMA's return from Discord, or its home page when XMA already knew the player. A page that failed to
        // load (a 403 check) is not it, nor is the page before /login finishing late (showOnNextPage).
        private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            if (signIn is not { } request || showOnNextPage || !args.IsSuccess
                || !Uri.TryCreate(Core.Source, UriKind.Absolute, out var page) || !IsXmaPage(page)
                || page.AbsolutePath.Equals("/login", StringComparison.OrdinalIgnoreCase))
                return;
            request.TrySetResult(true);
        }

        // The window shows once the page just asked for starts loading, not at once: until then the view still holds
        // the last page the hidden window read, one of XMA's JSON answers, which reads as raw code to a player.
        private void ShowOnNextPage() => showOnNextPage = true;

        // Error pages show too, so a sign-in whose page cannot load still has a window the player can close.
        private void OnContentLoading(object? sender, CoreWebView2ContentLoadingEventArgs args)
        {
            if (!showOnNextPage)
                return;
            showOnNextPage = false;
            Show();
            Activate();
        }

        private bool SignInAllows(Uri uri) => signIn is not null && XmaSignInRules.IsSignInHost(uri);

        private static bool IsDiscordPage(Uri uri) => XmaSignInRules.IsDiscordPage(uri);

        private async Task ForgetOtherSitesAsync()
        {
            await Core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllDomStorage).ConfigureAwait(true);
            await DeleteOtherSitesCookiesAsync(Core).ConfigureAwait(true);
        }

        private static async Task DeleteOtherSitesCookiesAsync(CoreWebView2 core)
        {
            // An empty address asks for every cookie in the profile.
            foreach (var cookie in await core.CookieManager.GetCookiesAsync(string.Empty).ConfigureAwait(true))
                if (!XmaSignInRules.IsXmaDomain(cookie.Domain))
                    core.CookieManager.DeleteCookie(cookie);
        }

        // A form's size in this screen's pixels, so the window is as large on a high-DPI screen as on a 96 DPI one.
        private Size Scaled(Size size)
            => new((int)Math.Round(size.Width * DeviceDpi / 96f), (int)Math.Round(size.Height * DeviceDpi / 96f));
    }
}

// Which hosts the sign-in may reach and which cookies stay, apart from the window so the offline checks need no WinForms.
internal static class XmaSignInRules
{
    // Discord's login and what it loads (its assets, CDN and media hosts, its gateway host) and hCaptcha, which it may
    // show. Matched as the host or a subdomain of it, over https on the default port.
    private static readonly string[] SignInHosts = ["discord.com", "discordapp.com", "discordapp.net", "discord.gg", "hcaptcha.com"];

    // A top-level page the sign-in may show besides XMA's: Discord's own site only.
    public static bool IsDiscordPage(Uri uri)
        => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.Host.Equals("discord.com", StringComparison.OrdinalIgnoreCase);

    public static bool IsSignInHost(Uri uri)
        => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && SignInHosts.Any(host => IsHostOrSubdomain(uri.Host, host));

    // A cookie's domain (".xivmodarchive.com" or a host) on XMA's site.
    public static bool IsXmaDomain(string domain) => IsHostOrSubdomain(domain.TrimStart('.'), "xivmodarchive.com");

    // Cloudflare's own cookies (cf_clearance, __cf_bm, _cfuvid, __cflb), which hold its passed check and say nothing
    // about the player.
    public static bool IsCloudflareCookie(string name)
        => name.StartsWith("cf_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("__cf", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("_cf", StringComparison.OrdinalIgnoreCase);

    private static bool IsHostOrSubdomain(string host, string domain)
        => host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

#if DEBUG
    public static void SelfCheck()
    {
        if (!IsSignInHost(new Uri("https://discord.com/login")) || !IsSignInHost(new Uri("https://cdn.discordapp.com/a.png"))
            || !IsSignInHost(new Uri("https://newassets.hcaptcha.com/x")) || !IsSignInHost(new Uri("https://remote-auth-gateway.discord.gg/"))
            || IsSignInHost(new Uri("https://evildiscord.com/")) || IsSignInHost(new Uri("http://discord.com/"))
            || IsSignInHost(new Uri("https://discord.com:8443/")) || IsSignInHost(new Uri("https://discord.com.example.org/"))
            || IsSignInHost(new Uri("https://user@discord.com/")) || IsSignInHost(new Uri("https://www.xivmodarchive.com/")))
            throw new InvalidOperationException("The sign-in may reach only Discord's and hCaptcha's hosts, over https.");
        if (!IsDiscordPage(new Uri("https://discord.com/oauth2/authorize")) || IsDiscordPage(new Uri("https://cdn.discordapp.com/"))
            || IsDiscordPage(new Uri("https://newassets.hcaptcha.com/")))
            throw new InvalidOperationException("The sign-in's pages may be on discord.com only.");
        if (!IsXmaDomain(".xivmodarchive.com") || !IsXmaDomain("www.xivmodarchive.com") || IsXmaDomain(".discord.com")
            || IsXmaDomain("notxivmodarchive.com") || IsXmaDomain("xivmodarchive.com.example.org"))
            throw new InvalidOperationException("Only cookies on XMA's site may outlive a sign-in.");
        if (!IsCloudflareCookie("cf_clearance") || !IsCloudflareCookie("__cf_bm") || !IsCloudflareCookie("_cfuvid")
            || IsCloudflareCookie("connect.sid") || IsCloudflareCookie("session"))
            throw new InvalidOperationException("Signing out must keep only Cloudflare's own cookies.");
    }
#endif
}
