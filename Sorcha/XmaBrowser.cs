using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Plugin.Services;
using Microsoft.Web.WebView2.Core;

namespace Sorcha;

// Sorcha's browser could not start: this PC has no Edge WebView2 Runtime (Windows 10 and 11 come with it; Wine and
// stripped Windows installs may not), or the runtime refused to start. A failed read like any other for
// XmaClient.IsReadFailure, with its own text for the player, since trying again cannot help.
internal sealed class XmaBrowserStartException(Exception inner) : HttpRequestException("Sorcha's browser could not start.", inner)
{
    public string PlayerMessage { get; } = inner is WebView2RuntimeNotFoundException
        ? "XIV Mod Archive needs Microsoft's Edge WebView2 Runtime, which this PC does not have. Your installed mods still work."
        : "Sorcha could not start its browser for XIV Mod Archive. Your installed mods still work.";
}

// A real browser for XIV Mod Archive, inside the game process. XMA answers every non-browser client with a Cloudflare
// managed challenge, so its JSON pages (?json=true, sanctioned by its developer) and its package downloads load here,
// in the Edge WebView2 engine that ships with Windows, the way they load in the player's browser.
// Nothing imitates a browser or solves the challenge: Cloudflare's own script runs in a real engine and passes or asks
// the player. When a check stays up, the window shows so the player can answer it (ChallengeShown).
//
// Boundaries: top-level navigation stays on https://www.xivmodarchive.com (a file link may redirect to another
// *.xivmodarchive.com host while a download waits); frames only add Cloudflare's challenge host;
// every request (scripts, pictures, frames, workers) goes to XMA's hosts or Cloudflare's challenge host only, so a page
// cannot reach third parties (IsRequestAllowed); popups, script dialogs, permission and HTTP sign-in prompts, dev tools,
// autofill, host objects and web messages are off; a download is accepted only while DownloadAsync waits for one from
// XMA, into Sorcha's folder, with a size cap. Only while the player signs in to XMA (XmaBrowser.SignIn.cs) may the
// window also show Discord's login and load what it needs, and only while a Heliosphere mod's package is built
// (XmaBrowser.Heliosphere.cs) may the browser load Heliosphere's page and hosts and save the file that page made. The profile lives in its own folder under Sorcha's config
// folder and is never read by Sorcha; its cache, history and every site's storage are cleared at each start, and only
// XMA's cookies carry over (Cloudflare's passed check, and the player's XMA sign-in). The user agent is the engine's
// own plus "Sorcha/<version>", so XMA can tell these requests apart.
//
// Lifetime: the browser starts on the first request (about a second) on its own STA thread with a WinForms message loop,
// and Stop closes it with its browser processes at session end or plugin unload. One request runs at a time. A request
// in flight when the browser closes fails at once (BrowserWindow.Shutdown), and a browser whose processes ended on
// their own is replaced by the next request (Forget).
internal sealed partial class XmaBrowser
{
    private const string ChallengeHost = "challenges.cloudflare.com";
    // Every site's storage goes too: Discord keeps its account token there, and a sign-in cut short by a crash must not
    // leave it for good. XMA's JSON pages and Cloudflare's passed check need only cookies.
    private const CoreWebView2BrowsingDataKinds ClearedAtStart = CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.AllDomStorage
        | CoreWebView2BrowsingDataKinds.DownloadHistory | CoreWebView2BrowsingDataKinds.BrowsingHistory;
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(45);
    // A check still up after this long probably needs the player, so the window shows.
    private static readonly TimeSpan ChallengeShowAfter = TimeSpan.FromSeconds(6);
    // How long the player gets to answer a shown check.
    private static readonly TimeSpan ChallengeAnswerTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    private readonly string profileFolder;
    private readonly string loaderFolder;
    private readonly IPluginLog log;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sync = new();
    private Thread? thread;
    private Task<BrowserWindow>? starting;
    // Guarded by sync. Set by Stop(wait: true): no browser starts while Sorcha's code unloads.
    private bool unloaded;
    private int challengeShown;

    // loaderFolder holds WebView2Loader.dll (Sorcha's own folder; Sorcha.csproj ships it there).
    public XmaBrowser(string profileFolder, string loaderFolder, IPluginLog log)
    {
        this.profileFolder = profileFolder;
        this.loaderFolder = loaderFolder;
        this.log = log;
    }

    // True while the window is up for the player to answer XMA's check.
    public bool ChallengeShown => Volatile.Read(ref challengeShown) != 0;

    private static string Host => ModSources.XivModArchive.Host;

    // One JSON page from XMA: pathAndQuery starts with '/' and asks for json=true. Throws HttpRequestException (status
    // when XMA answered, or the browser could not start), InvalidDataException (not JSON, too large), TimeoutException
    // or OperationCanceledException: what XmaClient.IsReadFailure accepts.
    public async Task<string> GetJsonAsync(string pathAndQuery, long maxBytes, CancellationToken cancellation)
    {
        var uri = new Uri($"https://{Host}{pathAndQuery}");
        if (!pathAndQuery.StartsWith('/') || !IsXmaPage(uri) || !uri.Query.Contains("json=true", StringComparison.Ordinal))
            throw new ArgumentException("Sorcha's browser loads only XIV Mod Archive's JSON pages.", nameof(pathAndQuery));
        return await RunAsync(window => window.LoadJsonAsync(uri, maxBytes, cancellation), cancellation).ConfigureAwait(false);
    }

    // Downloads one XMA file into target (through target + ".part", moved into place when whole). Throws like
    // GetJsonAsync, InvalidDataException with a message for the player for a refused address or size,
    // TransferCutException (the transfer stalled or stopped) or IOException (the file could not be written).
    public Task DownloadAsync(Uri url, string target, long maxBytes, Action<double>? progress, CancellationToken cancellation)
    {
        if (!IsXmaPage(url))
            throw new InvalidDataException(XmaClient.NotOnXma);
        return SaveAsync(target, maxBytes, ModSources.XivModArchive.Name,
            part => RunAsync(window => window.DownloadAsync(url, part, maxBytes, progress, cancellation), cancellation));
    }

    // Writes a file through target + ".part" (write) and moves it into place when whole; site names who sent it.
    private static async Task SaveAsync(string target, long maxBytes, string site, Func<string, Task> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var part = target + ".part";
        try
        {
            File.Delete(part);
            await write(part).ConfigureAwait(false);
            var length = new FileInfo(part).Length;
            var limit = Math.Min(maxBytes, ModPackage.MaxPackageBytes);
            if (length == 0)
                throw new InvalidDataException($"{site} sent an empty file. Try again later.");
            if (length > limit)
                throw new InvalidDataException($"The file is larger than the {OnlineCatalog.Size(limit)} Sorcha accepts.");
            File.Move(part, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(part); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    // Closes the browser and its processes; the next request starts it again. Wait blocks until the browser thread has
    // ended (plugin unload, up to 5 s); the studio's Exit does not wait.
    public void Stop(bool wait)
    {
        Task<BrowserWindow>? started;
        Thread? running;
        lock (sync)
        {
            started = starting;
            running = thread;
            starting = null;
            thread = null;
            unloaded |= wait;
        }
        Volatile.Write(ref challengeShown, 0);
        Volatile.Write(ref signInShown, 0);
        if (started is null)
            return;
        if (started.IsCompletedSuccessfully)
            started.Result.Shutdown();
        else
            _ = started.ContinueWith(task => task.Result.Shutdown(), TaskContinuationOptions.OnlyOnRanToCompletion);
        if (wait && running is not null && !running.Join(TimeSpan.FromSeconds(5)))
            log.Warning("Sorcha's XIV Mod Archive browser did not close within 5 s.");
    }

    private async Task<T> RunAsync<T>(Func<BrowserWindow, Task<T>> work, CancellationToken cancellation)
    {
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var window = await StartAsync().WaitAsync(StartTimeout, cancellation).ConfigureAwait(false);
            return await window.Invoke(work).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ArgumentException)
        {
            // WebView2's own failures (a call it refused, a browser process that ended) are failed reads to the callers.
            log.Warning("Sorcha's XIV Mod Archive browser failed a request ({ErrorType}).", exception.GetType().Name);
            throw new HttpRequestException("Sorcha's browser failed.", exception);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task RunAsync(Func<BrowserWindow, Task> work, CancellationToken cancellation)
        => await RunAsync(async window => { await work(window).ConfigureAwait(true); return true; }, cancellation).ConfigureAwait(false);

    private static bool IsXmaPage(Uri uri) => ModSource.IsHttpsOn(uri, Host);

    // A start failure is WebView2's own exception (runtime missing, profile locked); the callers know read failures.
    private static XmaBrowserStartException StartFailure(Exception exception) => new(exception);

    // The window's browser processes ended on their own: the next request starts a new browser.
    private void Forget(BrowserWindow window)
    {
        lock (sync)
        {
            if (starting is not { IsCompletedSuccessfully: true } started || !ReferenceEquals(started.Result, window))
                return;
            starting = null;
            thread = null;
        }
        Volatile.Write(ref challengeShown, 0);
        Volatile.Write(ref signInShown, 0);
    }

    private Task<BrowserWindow> StartAsync()
    {
        lock (sync)
        {
            if (unloaded)
                throw new OperationCanceledException("Sorcha is unloading.");
            if (starting is { IsFaulted: false, IsCanceled: false })
                return starting;
            var ready = new TaskCompletionSource<BrowserWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
            var version = typeof(XmaBrowser).Assembly.GetName().Version?.ToString(3) ?? "0";
            thread = new Thread(() => RunMessageLoop(ready, version)) { IsBackground = true, Name = "Sorcha XMA browser" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            starting = ready.Task;
            return starting;
        }
    }

    private void RunMessageLoop(TaskCompletionSource<BrowserWindow> ready, string version)
    {
        // An exception escaping a WinForms callback would otherwise open WinForms' error dialog over the game.
        Application.ThreadException += OnThreadException;
        using var context = new ApplicationContext();
        BrowserWindow? window = null;
        try
        {
            window = new BrowserWindow(this, context);
            window.BeginInvoke(async () =>
            {
                try
                {
                    await window.InitializeAsync(profileFolder, loaderFolder, version).ConfigureAwait(true);
                    ready.TrySetResult(window);
                }
                catch (Exception exception)
                {
                    log.Warning("Sorcha could not start its XIV Mod Archive browser ({ErrorType}).", exception.GetType().Name);
                    ready.TrySetException(StartFailure(exception));
                    window.Shutdown();
                }
            });
            Application.Run(context);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha's XIV Mod Archive browser stopped ({ErrorType}).", exception.GetType().Name);
            ready.TrySetException(StartFailure(exception));
        }
        finally
        {
            window?.Dispose();
            Application.ThreadException -= OnThreadException;
        }
    }

    private void OnThreadException(object sender, ThreadExceptionEventArgs args)
        => log.Warning("Sorcha's XIV Mod Archive browser hit an error ({ErrorType}).", args.Exception.GetType().Name);

    // The browser's window, owned by the browser thread; every member runs on that thread (Invoke).
    private sealed partial class BrowserWindow : Form
    {
        private readonly XmaBrowser owner;
        private readonly ApplicationContext context;
        private CoreWebView2Controller? controller;
        private Pending? pending;
        private readonly HashSet<string> refusedHosts = new(StringComparer.OrdinalIgnoreCase);
        // Fails the request Invoke is running, and whether Shutdown ran. A continuation posted to this thread after its
        // message loop ended never runs, so Shutdown fails the request itself instead of leaving its caller (and the
        // gates it holds) waiting forever. Written by Invoke's thread and by this one.
        private Action<Exception>? abandon;
        private bool closed;

        // What the current request waits for. Navigation events complete it.
        private sealed class Pending(Uri target, TaskCompletionSource<string> done, long maxBytes)
        {
            public Uri Target { get; } = target;
            public TaskCompletionSource<string> Done { get; } = done;
            public long MaxBytes { get; } = maxBytes;
            public bool Challenged { get; set; }
            // When the current wait began (WaitAsync): the request, the check's window, or the answer's body.
            public DateTime Started { get; set; } = DateTime.UtcNow;
            public string? DownloadPath { get; init; }
            public Action<double>? Progress { get; init; }
            // A Heliosphere build (XmaBrowser.Heliosphere.cs): its page, hosts and built file are allowed.
            public bool Heliosphere { get; init; }
            // The download once it started; its own stall timer watches it from then on.
            public CoreWebView2DownloadOperation? Download { get; set; }
        }

        public BrowserWindow(XmaBrowser owner, ApplicationContext context)
        {
            this.owner = owner;
            this.context = context;
            Text = CheckTitle;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = Scaled(CheckSize);
            TopMost = true;
            // Creates the window handle without showing the window.
            _ = Handle;
        }

        private CoreWebView2 Core => controller?.CoreWebView2 ?? throw new InvalidOperationException("The browser is not ready.");

        public Task<T> Invoke<T>(Func<BrowserWindow, Task<T>> work)
        {
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref abandon, exception => result.TrySetException(exception));
            if (Volatile.Read(ref closed))
            {
                result.TrySetException(new OperationCanceledException("Sorcha's browser closed."));
                return result.Task;
            }
            try
            {
                BeginInvoke(async () =>
                {
                    try
                    {
                        result.TrySetResult(await work(this).ConfigureAwait(true));
                    }
                    catch (Exception exception)
                    {
                        result.TrySetException(exception);
                    }
                });
            }
            catch (InvalidOperationException)
            {
                // The window closed (Stop) between starting and this request.
                result.TrySetException(new OperationCanceledException("Sorcha's browser closed."));
            }
            return result.Task;
        }

        public async Task InitializeAsync(string profileFolder, string loaderFolder, string version)
        {
            // Windows does not search a plugin's folder for native DLLs, so WebView2 is told where its loader is.
            try
            {
                CoreWebView2Environment.SetLoaderDllFolderPath(loaderFolder);
            }
            catch (InvalidOperationException)
            {
                // The loader is already loaded in this process (an earlier Sorcha session or load); it is reused.
            }
            Directory.CreateDirectory(profileFolder);
            var options = new CoreWebView2EnvironmentOptions { Language = "en-US" };
            var environment = await CoreWebView2Environment.CreateAsync(null, profileFolder, options).ConfigureAwait(true);
            controller = await environment.CreateCoreWebView2ControllerAsync(Handle).ConfigureAwait(true);
            controller.Bounds = ClientRectangle;
            controller.IsVisible = Visible;
            var settings = controller.CoreWebView2.Settings;
            settings.AreDevToolsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDefaultScriptDialogsEnabled = false;
            settings.AreHostObjectsAllowed = false;
            settings.IsWebMessageEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.UserAgent = $"{settings.UserAgent} Sorcha/{version}";
            var core = controller.CoreWebView2;
            await core.Profile.ClearBrowsingDataAsync(ClearedAtStart).ConfigureAwait(true);
            await DeleteOtherSitesCookiesAsync(core).ConfigureAwait(true);
            core.PermissionRequested += (_, args) =>
            {
                args.State = CoreWebView2PermissionState.Deny;
                args.Handled = true;
            };
            core.BasicAuthenticationRequested += (_, args) => args.Cancel = true;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, args) =>
            {
                if (!Refuse(args.Request.Uri, uri => IsRequestAllowed(uri) || SignInAllows(uri) || BuildAllows(uri), "request", once: true))
                    return;
                args.Response = environment.CreateWebResourceResponse(null, 403, "Blocked by Sorcha", string.Empty);
            };
            // A file link may redirect to another XMA host while a download waits; any other page stays on XMA's site.
            // Discord's login only while the player signs in, Heliosphere's mod page only while its package is built,
            // and the blank page a build leaves for.
            core.NavigationStarting += (_, args) => args.Cancel = Refuse(args.Uri,
                uri => IsXmaPage(uri) || args.IsRedirected && pending is { DownloadPath: not null } && IsXmaFile(uri)
                    || signIn is not null && IsDiscordPage(uri) || BuildAllowsPage(uri) || uri.AbsoluteUri == "about:blank", "page");
            core.FrameNavigationStarting += (_, args) => args.Cancel = Refuse(args.Uri, uri => IsFrameAllowed(uri) || SignInAllows(uri), "frame");
            core.NavigationCompleted += OnNavigationCompleted;
            core.ContentLoading += OnContentLoading;
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.WebResourceResponseReceived += OnResponse;
            core.DownloadStarting += OnDownloadStarting;
            core.ProcessFailed += (_, args) =>
            {
                owner.log.Warning("Sorcha's XIV Mod Archive browser lost a process ({Kind}).", args.ProcessFailedKind);
                pending?.Done.TrySetException(new HttpRequestException("Sorcha's browser stopped."));
                signIn?.TrySetResult(false);
                if (args.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited)
                    return;
                owner.Forget(this);
                Shutdown();
            };
        }

        // True when the address is not allowed; a refusal is logged with its host only (once per host with once, since a
        // page may ask a refused host for many resources).
        private bool Refuse(string address, Func<Uri, bool> allowed, string kind, bool once = false)
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && allowed(uri))
                return false;
            var host = uri?.Host ?? "an invalid address";
            if (!once || refusedHosts.Add(host))
                owner.log.Warning("Sorcha's XIV Mod Archive browser refused a {Kind} on {Host}.", kind, host);
            return true;
        }

        public async Task<string> LoadJsonAsync(Uri target, long maxBytes, CancellationToken cancellation)
            => await WaitAsync(new Pending(target, new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously), maxBytes), cancellation).ConfigureAwait(true);

        public async Task<string> DownloadAsync(Uri target, string path, long maxBytes, Action<double>? progress, CancellationToken cancellation)
            => await WaitAsync(new Pending(target, new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously), maxBytes)
            {
                DownloadPath = path,
                Progress = progress,
            }, cancellation).ConfigureAwait(true);

        // Navigates to the request's address and waits for its answer. While Cloudflare's check runs the page reloads
        // on its own; when it stays up, the window shows for the player and gets longer to finish.
        private async Task<string> WaitAsync(Pending request, CancellationToken cancellation)
        {
            pending = request;
            try
            {
                Core.Navigate(request.Target.AbsoluteUri);
                while (true)
                {
                    // The limit is for XMA's answer. A download that started may take minutes; its stall timer ends it
                    // when no data arrives (a 45 s total would cut large mods off mid-transfer).
                    var limit = Visible ? ChallengeAnswerTimeout : PageTimeout;
                    var left = request.Download is null ? request.Started + limit - DateTime.UtcNow : TimeSpan.FromSeconds(1);
                    if (left <= TimeSpan.Zero)
                        throw new TimeoutException(request.Challenged ? "XIV Mod Archive's check did not finish." : "XIV Mod Archive did not answer in time.");
                    var step = left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1);
                    var finished = await Task.WhenAny(request.Done.Task, Task.Delay(step, cancellation)).ConfigureAwait(true);
                    if (finished == request.Done.Task)
                        return await request.Done.Task.ConfigureAwait(true);
                    cancellation.ThrowIfCancellationRequested();
                    if (request.Challenged && request.Download is null && !Visible && DateTime.UtcNow - request.Started > ChallengeShowAfter)
                    {
                        // The player answers the check; the clock restarts for them.
                        request.Started = DateTime.UtcNow;
                        ShowForCheck();
                    }
                }
            }
            finally
            {
                pending = null;
                if (Visible)
                    HideAfterCheck();
                if (!request.Done.Task.IsCompleted)
                {
                    // Given up (time limit, cancellation): nothing keeps loading or downloading for a request nobody
                    // awaits, and its stall timer ends at its next tick.
                    Quietly(() => request.Download?.Cancel());
                    Quietly(() => Core.Stop());
                    request.Done.TrySetCanceled();
                }
            }
        }

        // Cleanup calls WebView2 may refuse once its browser is closing or gone.
        private static void Quietly(Action cleanup)
        {
            try
            {
                cleanup();
            }
            catch (Exception exception) when (exception is InvalidOperationException or COMException)
            {
            }
        }

        private void OnResponse(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs args)
        {
            if (pending is not { } request || request.DownloadPath is not null && request.Done.Task.IsCompleted
                || !Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri) || !SameDocument(uri, request.Target))
                return;
            var status = args.Response.StatusCode;
            // A Heliosphere build's target is the mod's page itself; only a refusal of it is decided here.
            if (request.Heliosphere)
            {
                if (status is >= 400)
                    request.Done.TrySetException(new HttpRequestException($"Heliosphere answered {status}.", null, (HttpStatusCode)status));
                return;
            }
            var headers = args.Response.Headers;
            owner.log.Information("[XmaBrowser] {Kind} answered {Status} ({Type}).", request.DownloadPath is null ? "Page" : "File", status,
                args.Response.Headers.Contains("Content-Type") ? args.Response.Headers.GetHeader("Content-Type") : "no type");
            if (headers.Contains("cf-mitigated"))
            {
                request.Challenged = true;
                return;
            }
            if (request.DownloadPath is not null)
            {
                // A download arrives through DownloadStarting; only a refusal or a page instead of the file is decided here.
                if (status is >= 400)
                    request.Done.TrySetException(new HttpRequestException($"XIV Mod Archive answered {status}.", null, (HttpStatusCode)status));
                else if (status == 200 && headers.Contains("Content-Type") && headers.GetHeader("Content-Type").StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
                    request.Done.TrySetException(new InvalidDataException("XIV Mod Archive showed a page instead of the file."));
                return;
            }
            if (status != 200)
            {
                if (status is >= 400)
                    request.Done.TrySetException(new HttpRequestException($"XIV Mod Archive answered {status}.", null, (HttpStatusCode)status));
                return;
            }
            var type = headers.Contains("Content-Type") ? headers.GetHeader("Content-Type") : string.Empty;
            if (!type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            {
                request.Done.TrySetException(new InvalidDataException("XIV Mod Archive did not answer with JSON."));
                return;
            }
            // A check the player answered is over: the window goes before the engine draws the JSON answer in it, and the
            // clock restarts, since the time the player took is past the limit for a page.
            request.Challenged = false;
            request.Started = DateTime.UtcNow;
            if (Visible)
                HideAfterCheck();
            _ = ReadBodyAsync(args.Response, request);
        }

        private static async Task ReadBodyAsync(CoreWebView2WebResourceResponseView response, Pending request)
        {
            try
            {
                await using var stream = await response.GetContentAsync().ConfigureAwait(true)
                    ?? throw new InvalidDataException("The browser kept no copy of XIV Mod Archive's answer.");
                using var memory = new MemoryStream();
                var buffer = new byte[1 << 16];
                int read;
                while ((read = await stream.ReadAsync(buffer).ConfigureAwait(true)) > 0)
                {
                    if (memory.Length + read > request.MaxBytes)
                        throw new InvalidDataException($"The answer is larger than the {OnlineCatalog.Size(request.MaxBytes)} Sorcha accepts.");
                    memory.Write(buffer, 0, read);
                }
                request.Done.TrySetResult(Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length));
            }
            catch (InvalidDataException exception)
            {
                request.Done.TrySetException(exception);
            }
            catch (Exception exception)
            {
                // WebView2's own failure to hand the body over: a failed read like any other.
                request.Done.TrySetException(new HttpRequestException("Sorcha's browser could not read XIV Mod Archive's answer.", exception));
            }
        }

        private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs args)
        {
            var operation = args.DownloadOperation;
            // An XMA file, or the file a Heliosphere build's page made.
            if (pending is not { DownloadPath: { } path } request || request.Done.Task.IsCompleted
                || !(request.Heliosphere ? HeliosphereLink.IsBuiltFile(operation.Uri)
                    : Uri.TryCreate(operation.Uri, UriKind.Absolute, out var uri) && IsXmaFile(uri)))
            {
                owner.log.Warning("Sorcha's XIV Mod Archive browser refused a download from {Host}.",
                    Uri.TryCreate(operation.Uri, UriKind.Absolute, out var refused) ? refused.Host : "an invalid address");
                args.Cancel = true;
                return;
            }
            if (operation.TotalBytesToReceive is { } total && total > (ulong)request.MaxBytes)
            {
                args.Cancel = true;
                request.Done.TrySetException(new InvalidDataException($"The file is larger than the {OnlineCatalog.Size(request.MaxBytes)} Sorcha accepts."));
                return;
            }
            args.ResultFilePath = path;
            args.Handled = true;
            request.Download = operation;
            // A check the player answered is over once the file starts coming; closing its window would stop the download.
            if (Visible)
                HideAfterCheck();
            var lastData = DateTime.UtcNow;
            var stallTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            stallTimer.Tick += (_, _) =>
            {
                if (request.Done.Task.IsCompleted)
                {
                    stallTimer.Dispose();
                    return;
                }
                if (DateTime.UtcNow - lastData > StallTimeout)
                {
                    operation.Cancel();
                    request.Done.TrySetException(new TransferCutException("XIV Mod Archive stopped sending the file."));
                }
            };
            stallTimer.Start();
            operation.BytesReceivedChanged += (_, _) =>
            {
                lastData = DateTime.UtcNow;
                if (operation.BytesReceived > request.MaxBytes)
                {
                    operation.Cancel();
                    request.Done.TrySetException(new InvalidDataException($"The file is larger than the {OnlineCatalog.Size(request.MaxBytes)} Sorcha accepts."));
                    return;
                }
                if (operation.TotalBytesToReceive is > 0 and { } size)
                    request.Progress?.Invoke(Math.Min(1, (double)operation.BytesReceived / size));
            };
            operation.StateChanged += (_, _) =>
            {
                switch (operation.State)
                {
                    case CoreWebView2DownloadState.Completed:
                        request.Progress?.Invoke(1);
                        request.Done.TrySetResult(path);
                        break;
                    case CoreWebView2DownloadState.Interrupted:
                        // The disk's doing (full, locked, a refused name) or the network's.
                        var reason = operation.InterruptReason;
                        request.Done.TrySetException(reason is CoreWebView2DownloadInterruptReason.FileFailed or CoreWebView2DownloadInterruptReason.FileAccessDenied
                            or CoreWebView2DownloadInterruptReason.FileNoSpace or CoreWebView2DownloadInterruptReason.FileNameTooLong
                            or CoreWebView2DownloadInterruptReason.FileTransientError
                            ? new IOException($"The download could not be written ({reason}).")
                            : new TransferCutException($"The download stopped ({reason})."));
                        break;
                }
            };
        }

        // Shown only while a check waits for the player; closing it gives up the current request.
        private void ShowForCheck()
        {
            Volatile.Write(ref owner.challengeShown, 1);
            Show();
            Activate();
        }

        private void HideAfterCheck()
        {
            Hide();
            Volatile.Write(ref owner.challengeShown, 0);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (controller is not null)
                controller.Bounds = ClientRectangle;
        }

        // The engine does not follow its host window's visibility on its own: shown after starting hidden, the window
        // stays the bare form's grey while its page keeps running as a hidden one, unpainted and with throttled timers
        // (test.xma.window checks this). Like WebView2's own WinForms control, the controller is shown and hidden with
        // the window.
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (controller is null)
                return;
            controller.IsVisible = Visible;
            if (Visible)
                controller.NotifyParentWindowPositionChanged();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                pending?.Done.TrySetException(new OperationCanceledException("The XIV Mod Archive check was closed."));
                // The player gave up signing in; SignInAsync hides the window.
                if (signIn?.TrySetResult(false) == true)
                    return;
                HideAfterCheck();
                return;
            }
            base.OnFormClosing(e);
        }

        // Closes the browser processes and ends the message loop; safe from any thread.
        public void Shutdown()
        {
            if (InvokeRequired)
            {
                try { BeginInvoke(Shutdown); }
                catch (InvalidOperationException) { }
                return;
            }
            var closing = new OperationCanceledException("Sorcha's browser closed.");
            pending?.Done.TrySetException(closing);
            signIn?.TrySetResult(false);
            Volatile.Write(ref closed, true);
            Volatile.Read(ref abandon)?.Invoke(closing);
            Quietly(() => controller?.Close());
            controller = null;
            context.ExitThread();
        }

        // XMA serves downloads from its own host or one of its subdomains (static.xivmodarchive.com hosts pictures).
        private static bool IsXmaFile(Uri uri)
            => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
                && (uri.Host.Equals("xivmodarchive.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".xivmodarchive.com", StringComparison.OrdinalIgnoreCase));

        // A resource request: XMA's own hosts or Cloudflare's challenge host over https, or a page-local address
        // (data:, blob:, about:) that leaves the machine for nowhere.
        private static bool IsRequestAllowed(Uri uri)
            => uri.Scheme is "data" or "blob" or "about"
                || IsXmaFile(uri)
                || uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 && string.Equals(uri.Host, ChallengeHost, StringComparison.OrdinalIgnoreCase);

        private static bool IsFrameAllowed(Uri uri)
            => uri.Scheme == Uri.UriSchemeHttps && (IsXmaPage(uri) || string.Equals(uri.Host, ChallengeHost, StringComparison.OrdinalIgnoreCase))
                || uri.Scheme == "about";

        private static bool SameDocument(Uri a, Uri b)
            => string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.AbsolutePath == b.AbsolutePath;
    }
}
