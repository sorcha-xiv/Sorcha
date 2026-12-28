using System.Net;
using System.Text;

namespace Sorcha;

// A transfer that ended or lost its connection before the whole file arrived: the network's doing, where any other
// IOException of a download is the disk's (full, locked, read-only). The two get different words for the player
// (OnlineLibrary).
internal sealed class TransferCutException(string message, Exception? inner = null) : IOException(message, inner);

// Every plain request Sorcha makes to a mod site goes through here, from a background thread (XIV Mod Archive's pages
// and packages go through XmaClient, which tries here first and else uses a real browser, XmaBrowser). A page must be
// https on the source's own host (ModSource.OwnsPage) and a download https on its download or package host
// (ModSource.OwnsDownload, OwnsPackage); any other address is refused here, whatever a listing or a page says. Mega's
// API calls and file streams (MegaClient) and Google Drive's folder listings, file probes and streams (DriveClient) come
// through PostJsonAsync, GetTextAsync, GetFirstByteAsync and GetStreamAsync with those hosts' own rules.
// Redirects are not followed (a redirect could leave the allowed host; GetRedirectAsync only reports where a short link
// leads, ShortLinks), cookies are not kept, only 200 is accepted
// (206 too for GetFirstByteAsync's one-byte range), and every body is read with a size cap,
// so a hostile or broken answer can cost at most that many bytes. Sorcha names itself in the user agent, so a site
// can tell its requests apart.
internal sealed class OnlineWeb : IDisposable
{
    // The most a page (XMA's ?json=true answers) may weigh, by either route.
    public const long MaxPageBytes = 4L << 20;
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(30);
    // A download may take minutes; it fails only when no data arrives for this long.
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
    private readonly HttpClient client;

    public OnlineWeb()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var version = typeof(OnlineWeb).Assembly.GetName().Version?.ToString(3) ?? "0";
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"Sorcha/{version} (Dalamud plugin)");
    }

    // One page from the source's own site, as text. PathAndQuery starts with '/'. Throws HttpRequestException (with the
    // status code when the site answered), InvalidDataException (too large) or OperationCanceledException.
    public async Task<string> GetPageAsync(ModSource source, string pathAndQuery, CancellationToken cancellation)
    {
        var url = $"https://{source.Host}{pathAndQuery}";
        if (!pathAndQuery.StartsWith('/') || !source.OwnsPage(url))
            throw new ArgumentException("A page request must stay on the source's own host.", nameof(pathAndQuery));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(PageTimeout);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        return await ReadTextAsync(response, timeout.Token).ConfigureAwait(false);
    }

    // One page as text from an address the caller's host rule allows (Google Drive's folder listing). Throws like
    // GetPageAsync, or ArgumentException for a refused address.
    public async Task<string> GetTextAsync(Uri address, Func<Uri, bool> allowed, CancellationToken cancellation)
    {
        if (!allowed(address))
            throw new ArgumentException("The address is not one this request may reach.", nameof(address));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(PageTimeout);
        using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        return await ReadTextAsync(response, timeout.Token).ConfigureAwait(false);
    }

    // Downloads a listed file from the source's download host to target. It is written to target + ".part" first
    // and moved into place only when complete, so a file at target is always whole. Throws InvalidDataException with
    // a message for the player for a refused address or size, HttpRequestException, TransferCutException, IOException
    // (the file could not be written) or OperationCanceledException (also when the site stops answering) otherwise.
    public async Task DownloadAsync(ModSource source, string url, string target, long maxBytes, Action<double>? progress, CancellationToken cancellation)
    {
        if (!source.OwnsDownload(url) && !source.OwnsPackage(url))
            throw new InvalidDataException($"This file is not on {source.Name}'s own download server, so Sorcha does not download it.");
        using var response = await GetHeadersAsync(url, cancellation).ConfigureAwait(false);
        EnsureOk(response);
        var length = response.Content.Headers.ContentLength;
        if (length > maxBytes)
            throw new InvalidDataException($"The file is larger than the {OnlineCatalog.Size(maxBytes)} Sorcha accepts.");

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var part = target + ".part";
        try
        {
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            await using (var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false))
                await CopyLimitedAsync(body, file, maxBytes, length, progress, cancellation).ConfigureAwait(false);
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

    // Where an address the caller's host rule allows redirects to, without going there; null when it redirects nowhere (a
    // link that is gone, or a page of its own). The caller checks the address it gets. Throws HttpRequestException for any
    // other answer, ArgumentException for a refused address, or OperationCanceledException.
    public async Task<string?> GetRedirectAsync(Uri address, Func<Uri, bool> allowed, CancellationToken cancellation)
    {
        if (!allowed(address))
            throw new ArgumentException("The address is not one this request may reach.", nameof(address));
        using var response = await GetHeadersAsync(address.AbsoluteUri, cancellation).ConfigureAwait(false);
        if (response.StatusCode is >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest)
            return response.Headers.Location is { IsAbsoluteUri: true } target ? target.AbsoluteUri : null;
        if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Gone))
            EnsureOk(response);
        return null;
    }

    // One JSON API call (Mega's), POSTed to an address the caller's host rule allows; the answer as text. Throws like
    // GetPageAsync, or ArgumentException for a refused address.
    public async Task<string> PostJsonAsync(Uri address, string json, Func<Uri, bool> allowed, CancellationToken cancellation)
    {
        if (!allowed(address))
            throw new ArgumentException("The address is not one this request may reach.", nameof(address));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(PageTimeout);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = content };
        // Headers first, so ReadTextAsync's size cap applies as the body arrives.
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        return await ReadTextAsync(response, timeout.Token).ConfigureAwait(false);
    }

    // A file's answer to a request for its first byte only, for its headers (name, type, the whole size in Content-Range):
    // 206, or 200 from a server that ignores ranges. The caller reads the headers and disposes the answer without reading
    // the body. Throws like GetStreamAsync.
    public async Task<HttpResponseMessage> GetFirstByteAsync(Uri address, Func<Uri, bool> allowed, CancellationToken cancellation)
    {
        if (!allowed(address))
            throw new ArgumentException("The address is not one this request may reach.", nameof(address));
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stall.CancelAfter(StallTimeout);
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent)
            return response;
        response.Dispose();
        throw new HttpRequestException($"The site answered {(int)response.StatusCode}.", null, response.StatusCode);
    }

    // A file's answer up to its headers, from an address the caller's host rule allows, for a caller that reads the body
    // itself with ReadSomeAsync (Mega's files are decrypted as they arrive). Throws HttpRequestException (with the status
    // when it is not 200), ArgumentException for a refused address, or OperationCanceledException.
    public async Task<HttpResponseMessage> GetStreamAsync(Uri address, Func<Uri, bool> allowed, CancellationToken cancellation)
    {
        if (!allowed(address))
            throw new ArgumentException("The address is not one this request may reach.", nameof(address));
        var response = await GetHeadersAsync(address.AbsoluteUri, cancellation).ConfigureAwait(false);
        try
        {
            EnsureOk(response);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    // Reads what has arrived, failing with OperationCanceledException when nothing arrives for StallTimeout, or with
    // TransferCutException when the connection is lost.
    public static async Task<int> ReadSomeAsync(Stream source, Memory<byte> buffer, CancellationToken cancellation)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stall.CancelAfter(StallTimeout);
        try
        {
            return await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
        }
        catch (IOException exception) when (exception is not TransferCutException)
        {
            throw new TransferCutException("The connection was lost before the whole file arrived.", exception);
        }
    }

    public void Dispose() => client.Dispose();

    // A download's answer, up to its headers, within StallTimeout. The client itself has no time limit (a download may
    // take minutes), so a connection that died after the request was sent would otherwise wait forever, and with it
    // one of OnlineLibrary's few picture fetch slots.
    private async Task<HttpResponseMessage> GetHeadersAsync(string url, CancellationToken cancellation)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stall.CancelAfter(StallTimeout);
        return await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
    }

    private static void EnsureOk(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"The site answered {(int)response.StatusCode}.", null, response.StatusCode);
    }

    // A page cut short is a site that could not be reached, which every caller of a page expects.
    private static async Task<string> ReadTextAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        EnsureOk(response);
        using var memory = new MemoryStream();
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            await CopyLimitedAsync(body, memory, MaxPageBytes, null, null, cancellation).ConfigureAwait(false);
        }
        catch (TransferCutException exception)
        {
            throw new HttpRequestException(exception.Message, exception);
        }
        return Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
    }

    // Copies at most maxBytes, and exactly the announced length when there is one (a shorter body is a cut transfer).
    // Every body Sorcha reads itself goes through here or ReadSomeAsync, so none waits past StallTimeout.
    internal static async Task CopyLimitedAsync(Stream source, Stream target, long maxBytes, long? length, Action<double>? progress, CancellationToken cancellation)
    {
        var buffer = new byte[1 << 16];
        long done = 0;
        while (true)
        {
            var read = await ReadSomeAsync(source, buffer, cancellation).ConfigureAwait(false);
            if (read == 0)
                break;
            done += read;
            if (done > maxBytes)
                throw new InvalidDataException($"The answer is larger than the {OnlineCatalog.Size(maxBytes)} Sorcha accepts.");
            await target.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
            if (length > 0)
                progress?.Invoke(Math.Min(1, (double)done / length.Value));
        }
        if (length is { } expected && done != expected)
            throw new TransferCutException("The transfer ended before the whole file arrived.");
        progress?.Invoke(1);
    }

#if DEBUG
    public static void SelfCheck()
    {
        if (Failure(new BrokenStream(), Stream.Null) is not TransferCutException)
            throw new InvalidOperationException("A connection lost during a download is a cut transfer, not a disk that refused the file.");
        if (Failure(new MemoryStream([1]), new BrokenStream()) is not IOException or TransferCutException)
            throw new InvalidOperationException("A disk that refuses the file is not a cut transfer.");
        using var page = new HttpResponseMessage { Content = new StreamContent(new BrokenStream()) };
        if (Thrown(ReadTextAsync(page, CancellationToken.None)) is not HttpRequestException)
            throw new InvalidOperationException("A connection lost during a page is a site that could not be reached.");

        static Exception? Failure(Stream source, Stream target) => Thrown(CopyLimitedAsync(source, target, 10, null, null, CancellationToken.None));

        static Exception? Thrown(Task task)
        {
            try
            {
                task.GetAwaiter().GetResult();
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }
    }

    private sealed class BrokenStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("Lost.");

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("Full.");
    }
#endif
}
