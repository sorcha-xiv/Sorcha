using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Sorcha;

// Builds a Heliosphere mod's .pmp the way Heliosphere's website does (HeliosphereLink), in Sorcha's browser: the mod's
// page loads, then HeliosphereBuild.Script asks Heliosphere's GraphQL API for the package's variants, finds the site's own package
// builder (a shared worker) among the page's scripts and runs it for the newest version of the requested variant
// (the first by display order when no variant was named). The
// builder hands the page the finished file as a blob, which the script saves through an ordinary download into
// Sorcha's folder (OnDownloadStarting). The builder's file name changes with each Heliosphere release, so the script
// looks for it by its name's stem, following the page's script imports.
//
// Boundaries while a build runs (Pending.Heliosphere): the top-level page may also be on heliosphere.app and requests
// may also reach its subdomains (its file host); localhost stays refused, so the page never reaches Heliosphere's own
// plugin, and every other host stays refused too. Sorcha reads only the script's progress object (window.__sorcha)
// through ExecuteScriptAsync, so web messages stay off. The page goes to about:blank when the build ends, which ends
// the builder; Heliosphere's cookies and storage are deleted at the browser's next start like every site's but XMA's.
internal sealed partial class XmaBrowser
{
    // The builder reports progress for every batch of files it fetches; this long without any is a stalled build.
    private static readonly TimeSpan BuildStallTimeout = TimeSpan.FromSeconds(60);

    // Builds the Heliosphere mod's package into target (through target + ".part", moved into place when whole). Throws
    // like DownloadAsync.
    public Task BuildHeliosphereAsync(HeliosphereLink link, string target, long maxBytes, Action<double>? progress, CancellationToken cancellation)
        => SaveAsync(target, maxBytes, HeliosphereLink.Name,
            part => RunAsync(window => window.BuildHeliosphereAsync(link, part, maxBytes, progress, cancellation), cancellation));

    private sealed partial class BrowserWindow
    {
        // While a Heliosphere build runs: its page and the requests it makes on Heliosphere's hosts.
        private bool BuildAllowsPage(Uri uri) => pending is { Heliosphere: true } && ModSource.IsHttpsOn(uri, HeliosphereLink.Host);

        private bool BuildAllows(Uri uri) => pending is { Heliosphere: true } && HeliosphereLink.IsOnSite(uri);

        public async Task<string> BuildHeliosphereAsync(HeliosphereLink link, string path, long maxBytes, Action<double>? progress, CancellationToken cancellation)
        {
            var page = new Uri(link.PageUrl);
            var request = new Pending(page, new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously), maxBytes)
            {
                DownloadPath = path,
                Progress = saved => progress?.Invoke(HeliosphereBuild.SavingFraction(saved)),
                Heliosphere = true,
            };
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            // The page asked for before this one, or the blank page a build leaves for, can finish after this one is asked for.
            ulong? navigation = null;
            void OnStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
            {
                if (args.Uri != "about:blank")
                    navigation ??= args.NavigationId;
            }
            void OnLoaded(object? sender, CoreWebView2NavigationCompletedEventArgs args)
            {
                if (args.NavigationId == navigation)
                    loaded.TrySetResult(args.IsSuccess);
            }
            var core = Core;
            pending = request;
            core.NavigationStarting += OnStarting;
            core.NavigationCompleted += OnLoaded;
            try
            {
                core.Navigate(page.AbsoluteUri);
                var first = await Task.WhenAny(loaded.Task, request.Done.Task, Task.Delay(PageTimeout, cancellation)).ConfigureAwait(true);
                cancellation.ThrowIfCancellationRequested();
                if (first == request.Done.Task)
                    return await request.Done.Task.ConfigureAwait(true);
                if (first != loaded.Task)
                    throw new TimeoutException("Heliosphere did not answer in time.");
                if (!loaded.Task.Result)
                    throw new HttpRequestException("Heliosphere's page did not load.");
                await core.ExecuteScriptAsync(HeliosphereBuild.Script(link)).ConfigureAwait(true);
                var lastKey = string.Empty;
                var lastChange = DateTime.UtcNow;
                while (true)
                {
                    var finished = await Task.WhenAny(request.Done.Task, Task.Delay(TimeSpan.FromSeconds(1), cancellation)).ConfigureAwait(true);
                    if (finished == request.Done.Task)
                        return await request.Done.Task.ConfigureAwait(true);
                    cancellation.ThrowIfCancellationRequested();
                    // Once the file is being saved, the download's own stall timer watches it.
                    if (request.Download is not null)
                        continue;
                    var state = HeliosphereBuild.ReadState(await core.ExecuteScriptAsync(HeliosphereBuild.StateScript).ConfigureAwait(true));
                    if (state is { Problem.Length: > 0 })
                    {
                        owner.log.Warning("Sorcha could not build a Heliosphere mod ({Problem}: {Detail}).", state.Problem, state.Detail);
                        throw new InvalidDataException(state.PlayerProblem);
                    }
                    if (state is { Size: > 0 } && state.Size > maxBytes)
                        throw new InvalidDataException($"The file is larger than the {OnlineCatalog.Size(maxBytes)} Sorcha accepts.");
                    if (state is not null && state.Key != lastKey)
                    {
                        lastKey = state.Key;
                        lastChange = DateTime.UtcNow;
                        progress?.Invoke(state.Fraction);
                    }
                    else if (DateTime.UtcNow - lastChange > BuildStallTimeout)
                    {
                        owner.log.Warning("Sorcha's Heliosphere build stalled at {Step}.", state?.Step ?? "no state");
                        throw new TransferCutException("Heliosphere stopped sending the mod's files.");
                    }
                }
            }
            finally
            {
                Quietly(() => core.NavigationStarting -= OnStarting);
                Quietly(() => core.NavigationCompleted -= OnLoaded);
                pending = null;
                if (!request.Done.Task.IsCompleted)
                {
                    Quietly(() => request.Download?.Cancel());
                    request.Done.TrySetCanceled();
                }
                // Leaving the page ends Heliosphere's builder (a shared worker lives while a page uses it) and frees the
                // file it held in memory.
                Quietly(() => core.Navigate("about:blank"));
            }
        }
    }
}

// A Heliosphere build's script and the state it reports, apart from the browser so the offline checks need no WebView2.
internal static class HeliosphereBuild
{
    // Shares of the build's progress bar: the builder's setup, its downloads, its packing; saving takes the rest.
    private const double SetupShare = 0.05;
    private const double DownloadShare = 0.8;
    private const double PackingShare = 0.1;
    private const double BuiltShare = SetupShare + DownloadShare + PackingShare;

    // Reads the script's state, as ReadState takes it.
    public const string StateScript = "JSON.stringify(window.__sorcha ?? null)";

    // The bar while the built file is saved (saved from 0 to 1).
    public static double SavingFraction(double saved) => BuiltShare + (1 - BuiltShare) * Math.Clamp(saved, 0, 1);

    // The script's state, read once a second: setup ("starting", "scripts", "worker"), then "creating", "downloading" and
    // "packing", then "saving"), the builder's counts for that step, the version's download size, and why it stopped
    // (Problem: "missing", "builder", "failed"; Detail is the site's own text, for the log only).
    internal sealed record BuildState(string Step, long Current, long Total, long Size, string Problem, string Detail)
    {
        public string Key => $"{Step}|{Current}|{Total}";

        public double Fraction
        {
            get
            {
                var part = Total > 0 ? Math.Clamp((double)Current / Total, 0, 1) : 0;
                return Step switch
                {
                    "creating" => SetupShare * part,
                    "downloading" => SetupShare + DownloadShare * part,
                    "packing" => SetupShare + DownloadShare + PackingShare * part,
                    "saving" => BuiltShare,
                    _ => 0,
                };
            }
        }

        // What the player reads when the build stopped.
        public string PlayerProblem => Problem switch
        {
            "missing" => "This mod is no longer on Heliosphere.",
            "variant" => "Heliosphere does not have a unique download for this shared variant.",
            "builder" => "Heliosphere's website changed, so Sorcha cannot build this mod's file until Sorcha is updated.",
            _ => "Heliosphere could not build this mod's file. Try again later.",
        };
    }

    // ExecuteScriptAsync's answer to StateScript: the JSON text of the string JSON.stringify made, or null before the
    // script ran. Null when there is no state yet.
    public static BuildState? ReadState(string answer)
    {
        try
        {
            using var outer = JsonDocument.Parse(answer);
            if (outer.RootElement.ValueKind != JsonValueKind.String)
                return null;
            using var document = JsonDocument.Parse(outer.RootElement.GetString()!);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            string Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
            long Number(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;
            return new BuildState(Text("step"), Number("current"), Number("total"), Number("size"), Text("problem"), Text("detail"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The script that runs the build in the mod's page and keeps its state in window.__sorcha. Heliosphere's website
    // starts the same builder with the same message (its download button), and saves the blob of the
    // builder's "download" answer through a link the same way.
    public static string Script(HeliosphereLink link)
        => $$"""
            (() => {
              if (window.__sorcha) return;
              const state = window.__sorcha = { step: 'starting', current: 0, total: 0, size: 0 };
              const stop = (problem, detail) => {
                if (!state.problem) { state.problem = problem; state.detail = String(detail ?? '').slice(0, 200); }
              };
              const findBuilder = async () => {
                const root = location.origin + '/_app/immutable/';
                const queue = performance.getEntriesByType('resource').map(entry => entry.name)
                  .concat([...document.querySelectorAll('script[src], link[rel=modulepreload]')].map(element => element.src || element.href));
                const seen = new Set();
                while (queue.length > 0 && seen.size < 800) {
                  const url = queue.shift().split('#')[0].split('?')[0];
                  if (!url.startsWith(root) || !url.endsWith('.js') || url.includes('/workers/') || seen.has(url)) continue;
                  seen.add(url);
                  state.current = seen.size;
                  const answer = await fetch(url);
                  if (!answer.ok) continue;
                  const text = await answer.text();
                  const builder = text.match(/["'`]([^"'`]*pmpDownloader\.worker-[\w-]+\.js)["'`]/);
                  if (builder) return new URL(builder[1], url).href;
                  for (const found of text.matchAll(/["'`](\.{1,2}\/[\w./-]+\.js)["'`]/g)) queue.push(new URL(found[1], url).href);
                }
                return null;
              };
              (async () => {
                const answer = await fetch('/api/graphql', {
                  method: 'POST',
                  headers: { 'content-type': 'application/json' },
                  body: JSON.stringify({
                    query: 'query SorchaPackage($id: UUID!) { package(id: $id) { variants { id name displayOrder versions { id downloadSize createdAt } } } }',
                    variables: { id: '{{link.Package:D}}' },
                  }),
                });
                if (!answer.ok) return stop('failed', 'GraphQL answered ' + answer.status);
                const found = (await answer.json())?.data?.package;
                const variants = (found?.variants ?? []).filter(candidate => candidate.versions?.length > 0);
                if (variants.length === 0) return stop('missing');
                const requested = {{JsonSerializer.Serialize(link.Variant)}};
                const matches = requested === null ? variants.sort((a, b) => a.displayOrder - b.displayOrder)
                  : variants.filter(candidate => candidate.name === requested);
                if (requested !== null && matches.length !== 1) return stop('variant');
                const variant = matches[0];
                const version = [...variant.versions].sort((a, b) => String(b.createdAt).localeCompare(String(a.createdAt)))[0];
                state.size = Number(version.downloadSize) || 0;
                state.step = 'scripts';
                const builder = await findBuilder();
                if (!builder) return stop('builder', 'no builder script');
                state.step = 'worker';
                state.current = 0;
                // The previous page's worker can still be alive on the next build. Its port no longer
                // has a listener, so keep each build and its replies on a fresh worker.
                const id = crypto.randomUUID();
                const worker = new SharedWorker(builder, { type: 'module', name: 'sorcha-' + id });
                window.addEventListener('pagehide', () => worker.port.close(), { once: true });
                worker.onerror = () => stop('builder', 'the builder did not start');
                worker.port.onmessage = event => {
                  const message = event.data ?? {};
                  if (message.kind === 'progress') {
                    state.step = String(message.step ?? '');
                    state.current = Number(message.progress?.current) || 0;
                    state.total = Number(message.progress?.total) || 0;
                  } else if (message.kind === 'error') {
                    stop('failed', message.data?.message ?? message.data);
                  } else if (message.kind === 'download' && message.data instanceof Blob) {
                    worker.port.close();
                    state.step = 'saving';
                    const save = document.createElement('a');
                    save.href = URL.createObjectURL(message.data);
                    save.download = 'heliosphere.pmp';
                    document.body.append(save);
                    save.click();
                  }
                };
                worker.port.postMessage({ kind: 'download', id, data: { versionId: version.id } });
              })().catch(error => stop('failed', error?.message ?? error));
            })();
            """;

#if DEBUG
    public static void SelfCheck()
    {
        static string Answer(string state) => JsonSerializer.Serialize(state);
        if (ReadState("null") is not null || ReadState(Answer("null")) is not null || ReadState("{") is not null
            || ReadState(Answer("""{"step":"downloading","current":3,"total":12,"size":6145625}""")) is not
            { Step: "downloading", Current: 3, Total: 12, Size: 6145625, Problem.Length: 0 } downloading
            || Math.Abs(downloading.Fraction - (SetupShare + DownloadShare * 0.25)) > 1e-9
            || ReadState(Answer("""{"step":"starting","problem":"builder","detail":"no builder script"}""")) is not { Problem: "builder" } broken
            || !broken.PlayerProblem.Contains("changed", StringComparison.Ordinal)
            || new BuildState("packing", 6, 6, 0, string.Empty, string.Empty).Fraction >= 1
            || new BuildState("creating", 9, 6, 0, string.Empty, string.Empty).Fraction != SetupShare
            || new BuildState("starting", 1, 0, 0, string.Empty, string.Empty).Fraction != 0
            || SavingFraction(0) != BuiltShare || SavingFraction(1) != 1)
            throw new InvalidOperationException("A Heliosphere build's state must read back from the page and fill the bar in order.");
        var link = new HeliosphereLink(Guid.Parse("aa337eee-7a1e-4ba2-bb75-4d8e4adb76b0"));
        var variant = link with { Variant = "Extra\"</script>" };
        if (Script(variant).Contains("</script>", StringComparison.Ordinal)
            || XmaSearch.OriginalMod(variant) is not { File.HeliosphereVariant: "Extra\"</script>" } extra
            || !OnlineCatalog.IsSafeId(extra.Id) || extra.Id == XmaSearch.OriginalMod(link).Id
            || extra.Id == XmaSearch.OriginalMod(link with { Variant = "Base" }).Id)
            throw new InvalidOperationException("A shared variant must be a script literal with its own safe package cache key.");
        var script = Script(link);
        if (!script.Contains("variables: { id: 'aa337eee-7a1e-4ba2-bb75-4d8e4adb76b0' }", StringComparison.Ordinal)
            || !script.Contains("kind: 'download'", StringComparison.Ordinal) || script.Contains("{{", StringComparison.Ordinal))
            throw new InvalidOperationException("The build script must ask for the mod's own package.");
    }
#endif
}
