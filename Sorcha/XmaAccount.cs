using System.Text.Json;
using Dalamud.Plugin.Services;

namespace Sorcha;

// Where the player's XIV Mod Archive sign-in stands. A signed-in player Sorcha has checked this session.
internal enum XmaSignIn
{
    // Never signed in through Sorcha, or signed out.
    SignedOut,
    // Signed in before: XMA's home page is read once a session (or after a sign-in) to see whether it still is.
    Checking,
    // The sign-in window is up.
    SigningIn,
    // Signed in with NSFW Content on: searches and mod pages include NSFW mods.
    SignedIn,
    // Signed in, but NSFW Content is off in the account's Dashboard, so XMA still hides NSFW mods.
    NsfwOff,
    // Signed in before, but XMA no longer knows the session (its cookie ended).
    Expired,
    // The check got no answer it could read; tried again at the next session or the player's Check again.
    CheckFailed,
}

// The player's XIV Mod Archive account in Sorcha: NSFW mods through the player's one-time sign-in. Site facts: XMA's
// only login is Discord's (/login redirects to discord.com/oauth2/authorize); an anonymous NSFW mod page
// (/modid/72978?json=true) answers "NSFW Content - Access Denied: please log in and enable NSFW Content in the
// Dashboard"; and every JSON page carries the visitor's state at its root, "loggedIn" and "user_settings.nsfw_enabled".
//
// The sign-in itself lives in Sorcha's XMA browser (XmaBrowser.SignIn.cs): XMA's session cookie stays in its profile,
// and Discord's data is deleted from it once the sign-in ends. Sorcha never sees a password or a token. What Sorcha
// keeps here is only whether the player signed in (xma-account.json beside the browser profile), so it knows to send XMA's
// requests through that browser, which holds the cookie, and to check the sign-in once a session by reading XMA's home
// page (/?json=true; robots.txt leaves it open). Only a check that finds the player signed in with NSFW Content on
// mixes NSFW mods into searches (IncludesNsfw, XmaSearch.Feed.cs); anything else keeps Sorcha's searches SFW.
internal sealed class XmaAccount
{
    // What the status line says while the sign-in window is up.
    // Discord's page hands the sign-in to the Discord app when it runs on this PC, so the answer may be asked for there
    // rather than in the window.
    internal const string SignInWaiting = "Sign in with Discord in the window Sorcha opened. If the Discord app is open, it may ask you there.";
    internal const string NsfwOffHelp = "NSFW Content is off in your XIV Mod Archive Dashboard, so NSFW mods stay hidden. Turn it on there, then click Check again.";
    internal const string DashboardPage = "https://www.xivmodarchive.com/dashboard";
    private readonly XmaClient client;
    private readonly string file;
    private readonly IPluginLog log;
    private readonly object sync = new();
    // Guarded by sync. remembered: the player signed in through Sorcha and has not signed out (xma-account.json).
    private bool remembered;
    private XmaSignIn state;
    private bool checkedThisSession;
    private Task? work;
    private CancellationTokenSource? session;
    private string problem = string.Empty;
    private int version;

    public XmaAccount(XmaClient client, string file, IPluginLog log)
    {
        this.client = client;
        this.file = file;
        this.log = log;
        remembered = ReadRemembered(file);
        state = remembered ? XmaSignIn.Checking : XmaSignIn.SignedOut;
    }

    public XmaSignIn State
    {
        get { lock (sync) return state; }
    }

    // Whether XMA's requests go through the browser, which holds the sign-in's cookie, even when plain ones would be
    // answered: a plain request is anonymous.
    public bool Remembered
    {
        get { lock (sync) return remembered; }
    }

    // Searches include NSFW mods, and mod pages may show them, only after a check found them allowed.
    public bool IncludesNsfw => State == XmaSignIn.SignedIn;

    // Moves on whenever IncludesNsfw may have changed, so XmaSearch forgets what it read under the other state.
    public int Version
    {
        get { lock (sync) return version; }
    }

    // A line for the part list: the sign-in waiting for the player, or why the last sign-in or check failed.
    public string Status
    {
        get
        {
            lock (sync)
                return state == XmaSignIn.SigningIn ? SignInWaiting : problem;
        }
    }

    // Called whenever the part list wants XMA: a player who signed in before is checked once this session.
    public void EnsureChecked()
    {
        lock (sync)
        {
            if (!remembered || checkedThisSession || work is not null)
                return;
            Begin(XmaSignIn.Checking, token => CheckAsync(token));
        }
    }

    // The account menu's Check again (after turning NSFW Content on, or a failed check).
    public void CheckAgain()
    {
        lock (sync)
        {
            if (work is not null)
                return;
            Begin(XmaSignIn.Checking, token => CheckAsync(token));
        }
    }

    // Opens the sign-in window; the result is checked on XMA's home page whatever the window did.
    public void SignIn()
    {
        lock (sync)
        {
            if (work is not null)
                return;
            Begin(XmaSignIn.SigningIn, token => SignInAsync(token));
        }
    }

    // Forgets XMA's session in the browser and the remembered sign-in.
    public void SignOut()
    {
        lock (sync)
        {
            if (work is not null)
                return;
            Begin(XmaSignIn.Checking, token => SignOutAsync(token));
        }
    }

    // The studio closed (XmaClient.Stop): work in progress stops, and the next session checks again.
    public void EndSession()
    {
        lock (sync)
        {
            session?.Cancel();
            session = null;
            work = null;
            checkedThisSession = false;
            problem = string.Empty;
            Set(remembered ? XmaSignIn.Checking : XmaSignIn.SignedOut);
        }
    }

    // Guarded by sync.
    private void Begin(XmaSignIn during, Func<CancellationToken, Task> run)
    {
        problem = string.Empty;
        Set(during);
        session ??= new CancellationTokenSource();
        var token = session.Token;
        work = Task.Run(async () =>
        {
            try
            {
                await run(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // The studio closed; EndSession already reset the state.
            }
            catch (Exception exception)
            {
                // Whatever failed, the account must not stay Checking forever: the part list waits on it.
                log.Warning("Sorcha's XIV Mod Archive sign-in step failed ({ErrorType}).", exception.GetType().Name);
                Finish(token, XmaSignIn.CheckFailed, exception is XmaBrowserStartException start ? start.PlayerMessage : XmaSearch.NotAnswering);
            }
        });
    }

    private async Task CheckAsync(CancellationToken token)
    {
        var (found, failure) = await ReadHomeAsync(token).ConfigureAwait(false);
        Finish(token, found, found == XmaSignIn.Expired ? "Your XIV Mod Archive sign-in ended. Sign in again to see NSFW mods." : failure);
    }

    private async Task SignInAsync(CancellationToken token)
    {
        var returned = await client.SignInAsync(token).ConfigureAwait(false);
        var (found, failure) = await ReadHomeAsync(token).ConfigureAwait(false);
        if (found is XmaSignIn.SignedIn or XmaSignIn.NsfwOff)
        {
            Remember(true);
            log.Information("Sorcha signed in to XIV Mod Archive (NSFW Content {Nsfw}).", found == XmaSignIn.SignedIn ? "on" : "off");
            Finish(token, found, string.Empty);
            return;
        }
        if (found == XmaSignIn.CheckFailed)
        {
            Finish(token, found, failure);
            return;
        }
        // Not signed in: closed early, Discord refused, or XMA did not keep the session.
        Finish(token, Remembered ? XmaSignIn.Expired : XmaSignIn.SignedOut,
            returned ? "XIV Mod Archive did not sign you in. Try again." : "The sign-in window closed before you signed in.");
    }

    private async Task SignOutAsync(CancellationToken token)
    {
        await client.SignOutAsync(token).ConfigureAwait(false);
        Remember(false);
        log.Information("Sorcha signed out of XIV Mod Archive.");
        Finish(token, XmaSignIn.SignedOut, string.Empty);
    }

    // XMA's home page as the browser sees it: whether XMA knows the session and allows NSFW. A failed read is
    // CheckFailed with what to tell the player rather than an exception, so a sign-in that worked still says what went
    // wrong after it.
    private async Task<(XmaSignIn Found, string Failure)> ReadHomeAsync(CancellationToken token)
    {
        const string noCheck = "Sorcha could not check your XIV Mod Archive sign-in.";
        string json;
        try
        {
            json = await client.GetJsonAsync("/?json=true", token, withSignIn: true).ConfigureAwait(false);
        }
        catch (Exception exception) when (XmaClient.IsReadFailure(exception) && !token.IsCancellationRequested)
        {
            log.Warning("Sorcha could not check its XIV Mod Archive sign-in ({ErrorType}).", exception.GetType().Name);
            return (XmaSignIn.CheckFailed, exception is XmaBrowserStartException start ? start.PlayerMessage : noCheck);
        }
        var found = ReadSignIn(json);
        if (found == XmaSignIn.CheckFailed)
            log.Warning("Sorcha did not find the sign-in state on XIV Mod Archive's home page.");
        return (found, found == XmaSignIn.CheckFailed ? noCheck : string.Empty);
    }

    // A result for a session that ended is dropped. A failure of a player who never signed in leaves them signed out.
    private void Finish(CancellationToken token, XmaSignIn result, string message)
    {
        lock (sync)
        {
            if (token.IsCancellationRequested)
                return;
            work = null;
            checkedThisSession = true;
            problem = message;
            Set(result == XmaSignIn.CheckFailed && !remembered ? XmaSignIn.SignedOut : result);
        }
    }

    // Guarded by sync.
    private void Set(XmaSignIn value)
    {
        if ((state == XmaSignIn.SignedIn) != (value == XmaSignIn.SignedIn))
            version++;
        state = value;
    }

    private void Remember(bool value)
    {
        lock (sync)
        {
            remembered = value;
            client.BrowserOnly = value;
        }
        try
        {
            if (!value)
            {
                File.Delete(file);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + ".tmp";
            File.WriteAllText(temporary, """{ "signedIn": true }""");
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // This session still knows; the next one asks the player to sign in again (signed in) or checks (signed out).
            log.Warning("Sorcha could not record its XIV Mod Archive sign-in ({ErrorType}).", exception.GetType().Name);
        }
    }

    private static bool ReadRemembered(string file)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("signedIn", out var signedIn) && signedIn.ValueKind == JsonValueKind.True;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    // A JSON page's visitor state: "loggedIn" at its root and "user_settings.nsfw_enabled". CheckFailed when either is
    // missing (an error body, a changed layout), so an unreadable answer never turns NSFW on.
    internal static XmaSignIn ReadSignIn(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("loggedIn", out var loggedIn)
                || loggedIn.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return XmaSignIn.CheckFailed;
            if (loggedIn.ValueKind == JsonValueKind.False)
                return XmaSignIn.Expired;
            return root.TryGetProperty("user_settings", out var settings) && settings.ValueKind == JsonValueKind.Object
                && settings.TryGetProperty("nsfw_enabled", out var nsfw) && nsfw.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? nsfw.ValueKind == JsonValueKind.True ? XmaSignIn.SignedIn : XmaSignIn.NsfwOff
                : XmaSignIn.CheckFailed;
        }
        catch (JsonException)
        {
            return XmaSignIn.CheckFailed;
        }
    }

#if DEBUG
    public static void SelfCheck()
    {
        // The home page's opening as an anonymous visitor gets it, and the signed-in variants.
        const string anonymous = """{ "system_alert": null, "loggedIn": false, "user_settings": { "xma_id": 0, "nsfw_enabled": false, "logged_in": false, "anonymous": true } }""";
        var signedIn = anonymous.Replace("\"loggedIn\": false", "\"loggedIn\": true", StringComparison.Ordinal);
        if (ReadSignIn(anonymous) != XmaSignIn.Expired
            || ReadSignIn(signedIn) != XmaSignIn.NsfwOff
            || ReadSignIn(signedIn.Replace("\"nsfw_enabled\": false", "\"nsfw_enabled\": true", StringComparison.Ordinal)) != XmaSignIn.SignedIn
            || ReadSignIn("""{ "loggedIn": true }""") != XmaSignIn.CheckFailed
            || ReadSignIn("""{ "loggedIn": "true", "user_settings": { "nsfw_enabled": true } }""") != XmaSignIn.CheckFailed
            || ReadSignIn("""{ "error": { "title": "NSFW Content - Access Denied", "code": 403 }, "success": false }""") != XmaSignIn.CheckFailed
            || ReadSignIn("not json") != XmaSignIn.CheckFailed || ReadSignIn("[]") != XmaSignIn.CheckFailed)
            throw new InvalidOperationException("Only a page saying the visitor is logged in with NSFW Content on may turn NSFW on.");
    }
#endif
}
