using System.Net;
using Dalamud.Plugin.Services;

namespace Sorcha;

// The one way Sorcha reaches XIV Mod Archive's pages and package files. XMA challenges plain clients, and its developer
// is considering letting Sorcha's ?json=true requests through, so each session tries
// one plain request of each kind (pages, files) through OnlineWeb first and keeps using plain requests while they are
// answered. A challenged one (403) or a redirect (a file link redirects to another of XMA's hosts, which OnlineWeb
// does not follow) switches that kind to the browser (XmaBrowser) until Stop; no release is needed when XMA's answer
// changes. Pictures are not fetched here: they come from XMA's picture server, which answers plain
// requests (OnlineLibrary, through OnlineWeb). One request at a time, at least Pause apart, whichever route.
// A player signed in to XMA through Sorcha (XmaAccount) has every request go through the browser, which holds the
// sign-in's cookie: a plain request is anonymous, so it would hide NSFW mods even once XMA lets plain requests through.
internal sealed class XmaClient : IDisposable
{
    // Shown to the player when a package address is not XMA's (XmaBrowser refuses it too).
    internal const string NotOnXma = "This file is not on XIV Mod Archive, so Sorcha does not download it.";
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);
    private static readonly ModSource Source = ModSources.XivModArchive;
    private readonly OnlineWeb web;
    private readonly XmaBrowser browser;
    private readonly IPluginLog log;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Route pages = new("XIV Mod Archive challenged or redirected a plain page request; Sorcha reads its pages through its browser this session.");
    private readonly Route files = new("XIV Mod Archive challenged or redirected a plain download; Sorcha downloads its files through its browser this session.");
    // Guarded by gate.
    private DateTime nextRequest = DateTime.MinValue;

    // accountFile: where XmaAccount remembers that the player signed in.
    public XmaClient(OnlineWeb web, string browserProfileFolder, string accountFile, string pluginFolder, IPluginLog log)
    {
        this.web = web;
        this.log = log;
        browser = new XmaBrowser(browserProfileFolder, pluginFolder, log);
        Mega = new MegaClient(web);
        Drive = new DriveClient(web);
        Patreon = new PatreonClient(web, Mega, Drive);
        ShortLinks = new ShortLinks(web);
        Account = new XmaAccount(this, accountFile, log);
        BrowserOnly = Account.Remembered;
    }

    public XmaAccount Account { get; }

    // Mega, where some XMA mods' downloads are (XmaSearch reads what a Mega link holds when it reads the mod's page).
    public MegaClient Mega { get; }

    // Google Drive, likewise (XmaSearch reads what a Drive link holds when it reads the mod's page).
    public DriveClient Drive { get; }

    // Patreon posts' attachments, likewise.
    public PatreonClient Patreon { get; }

    // Where a shortened download link leads, usually to one of the hosts above.
    public ShortLinks ShortLinks { get; }

    // Set by XmaAccount while the player is signed in (or was, until a check says otherwise).
    public volatile bool BrowserOnly;

    // True while the browser window is up for the player to answer XMA's check.
    public bool ChallengeShown => browser.ChallengeShown;

    // XMA's Discord sign-in in the browser's window (XmaBrowser.SignIn.cs); XmaAccount checks the result. Waits for a
    // request in progress, and the requests after it wait for the sign-in.
    public async Task<bool> SignInAsync(CancellationToken cancellation)
    {
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await PaceAsync(cancellation).ConfigureAwait(false);
            return await browser.SignInAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            nextRequest = DateTime.UtcNow + Pause;
            gate.Release();
        }
    }

    // Live test only: whether the browser's window draws its page when shown (XmaBrowser.WindowCheck.cs).
    public async Task<XmaBrowser.WindowDrawing> CheckBrowserWindowDrawsAsync(CancellationToken cancellation)
    {
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            return await browser.CheckWindowDrawsAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SignOutAsync(CancellationToken cancellation)
    {
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await browser.SignOutAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    // What a failed read of XMA throws, by either route: XmaSearch shows it as a problem instead of a result.
    internal static bool IsReadFailure(Exception exception)
        => exception is HttpRequestException or InvalidDataException or TimeoutException or OperationCanceledException;

    // One JSON page (pathAndQuery starts with '/' and asks for json=true). Throws what IsReadFailure accepts. withSignIn:
    // through the browser whatever the route, since the page must be read as the signed-in player (XmaAccount's checks,
    // which run before BrowserOnly is set by a first sign-in).
    public Task<string> GetJsonAsync(string pathAndQuery, CancellationToken cancellation, bool withSignIn = false)
        => SendAsync(pages,
            () => web.GetPageAsync(Source, pathAndQuery, cancellation),
            () => browser.GetJsonAsync(pathAndQuery, OnlineWeb.MaxPageBytes, cancellation),
            cancellation, withSignIn);

    // Downloads a listed package (ModSource.OwnsPackage) to target, whole or not at all: one XMA hosts, one Sorcha
    // builds from Heliosphere in the browser, or one on Mega, Google Drive or Patreon (the last four not paced, since
    // they ask nothing of XMA).
    // Throws like OnlineWeb.DownloadAsync, or TimeoutException.
    public Task DownloadAsync(OnlineFile file, string target, long maxBytes, Action<double>? progress, CancellationToken cancellation)
    {
        var url = file.Url;
        if (!Source.OwnsPackage(url))
            throw new InvalidDataException(NotOnXma);
        if (HeliosphereLink.Parse(url) is { } heliosphere)
            return browser.BuildHeliosphereAsync(heliosphere with { Variant = file.HeliosphereVariant }, target, maxBytes, progress, cancellation);
        if (MegaLink.Parse(url) is { } mega)
            return Mega.DownloadAsync(mega, target, maxBytes, progress, cancellation);
        if (DriveLink.Parse(url) is { } drive)
            return Drive.DownloadAsync(drive, target, maxBytes, progress, cancellation);
        if (PatreonLink.Parse(url) is { } patreon)
            return Patreon.DownloadAsync(patreon, target, maxBytes, progress, cancellation);
        return SendAsync(files,
            async () => { await web.DownloadAsync(Source, url, target, maxBytes, progress, cancellation).ConfigureAwait(false); return true; },
            async () => { await browser.DownloadAsync(new Uri(url), target, maxBytes, progress, cancellation).ConfigureAwait(false); return true; },
            cancellation, throughBrowserOnly: false);
    }

    // Once the studio and any shared queue finish, close the browser without waiting. The next session starts plain.
    public void Stop()
    {
        Account.EndSession();
        browser.Stop(wait: false);
        pages.ThroughBrowser = false;
        files.ThroughBrowser = false;
    }

    // Plugin unload: the browser thread must end before Sorcha's code is unloaded.
    public void Dispose()
    {
        Account.EndSession();
        browser.Stop(wait: true);
    }

    // One request at a time, paced: plain while the route is and the player is not signed in, else (or after a
    // challenge) through the browser.
    private async Task<T> SendAsync<T>(Route route, Func<Task<T>> plain, Func<Task<T>> throughBrowser, CancellationToken cancellation, bool throughBrowserOnly)
    {
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (!route.ThroughBrowser && !BrowserOnly && !throughBrowserOnly)
            {
                await PaceAsync(cancellation).ConfigureAwait(false);
                try
                {
                    return await plain().ConfigureAwait(false);
                }
                catch (HttpRequestException exception) when (NeedsBrowser(exception.StatusCode))
                {
                    route.ThroughBrowser = true;
                    log.Information(route.Challenged);
                }
                finally
                {
                    nextRequest = DateTime.UtcNow + Pause;
                }
            }
            await PaceAsync(cancellation).ConfigureAwait(false);
            return await throughBrowser().ConfigureAwait(false);
        }
        finally
        {
            nextRequest = DateTime.UtcNow + Pause;
            gate.Release();
        }
    }

    // A challenge, or a redirect only a browser follows within XMA's hosts.
    private static bool NeedsBrowser(HttpStatusCode? status)
        => status is HttpStatusCode.Forbidden or >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest;

    private async Task PaceAsync(CancellationToken cancellation)
    {
        var wait = nextRequest - DateTime.UtcNow;
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, cancellation).ConfigureAwait(false);
    }

    // Which way one kind of request (pages, files) goes this session. Stop resets it without waiting for the gate, so
    // it must not wait behind a download.
    private sealed class Route(string challenged)
    {
        public volatile bool ThroughBrowser;

        // Logged once, when XMA does not answer this kind's plain request itself.
        public string Challenged { get; } = challenged;
    }
}
