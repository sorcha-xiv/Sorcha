using System.Net;
using System.Text.Json;

namespace Sorcha;

internal sealed partial class XmaSearch
{
    private const string PageMissing = "XIV Mod Archive could not find this mod page.";
    private const string PageDenied = "XIV Mod Archive denied access to this mod page.";
    private const string PageUnreadable = "Sorcha could not read this XIV Mod Archive mod page.";

    // A transport-level refusal can be a challenge for the whole site. Only an explicit missing page is local.
    private static string ModPageReadProblem(Exception exception)
        => exception is HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone }
            ? PageMissing : ProblemOf(exception);

    // XMA can return a JSON error with HTTP 200. Only a service failure should stop a shared queue.
    // The result also goes to the log, so never include text from the response.
    internal static string? ModPageProblem(string json, string id)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return PageUnreadable;
            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object && error.EnumerateObject().Any())
                return Number(error, "code") switch
                {
                    429 or >= 500 and <= 599 => NotAnswering,
                    403 when error.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String
                        && title.ValueEquals("NSFW Content - Access Denied") => NsfwHidden,
                    401 or 403 => PageDenied,
                    404 or 410 => PageMissing,
                    _ => PageUnreadable,
                };
            if (error.ValueKind == JsonValueKind.String && !error.ValueEquals(string.Empty))
                return error.ValueEquals("Too many requests") ? NotAnswering : PageUnreadable;
            if (root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False
                || !root.TryGetProperty("mod", out var mod) || mod.ValueKind != JsonValueKind.Object)
                return "XIV Mod Archive returned no mod for this page.";
            if (IdText(mod) != id)
                return "XIV Mod Archive did not return the requested mod ID.";
            if (!mod.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                || !mod.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.Number)
                return "The XIV Mod Archive page is missing a valid mod name or type.";
            return null;
        }
        catch (JsonException)
        {
            return PageUnreadable;
        }
    }

#if DEBUG
    private static void CheckModPageResponses(string valid)
    {
        if (ModPageReadProblem(new HttpRequestException(null, null, HttpStatusCode.NotFound)) != PageMissing
            || ModPageReadProblem(new HttpRequestException(null, null, HttpStatusCode.Gone)) != PageMissing
            || ModPageReadProblem(new HttpRequestException(null, null, HttpStatusCode.Forbidden)) != NotAnswering
            || ModPageReadProblem(new TimeoutException()) != NotAnswering)
            throw new InvalidOperationException("A missing page is local, while a transport refusal or timeout can affect the whole site.");
        if (ModPageProblem(valid, "1") is not null || ModPageProblem(valid, "2") is null
            || ModPageProblem("""{ "error": {}, "mod": { "id": 1, "name": "Mod", "type": 2 } }""", "1") is not null
            || ModPageProblem("""{ "mod": { "id": 1 } }""", "1") is null
            || ModPageProblem("""{ "success": false, "mod": { "id": 1, "name": "Mod", "type": 2 } }""", "1") is null
            || ModPageProblem("[]", "1") != PageUnreadable || ModPageProblem("<html>", "1") != PageUnreadable)
            throw new InvalidOperationException("Only a mod's own page may say that it has no one-click file.");
        if (ModPageProblem("""{ "error": { "code": 403, "title": "NSFW Content - Access Denied" } }""", "1") != NsfwHidden
            || ModPageProblem("""{ "error": { "code": 403, "title": "Access Denied" } }""", "1") != PageDenied
            || ModPageProblem("""{ "error": { "code": "404" } }""", "1") != PageMissing
            || ModPageProblem("""{ "error": "Too many requests" }""", "1") != NotAnswering
            || ModPageProblem("""{ "error": { "code": 503 } }""", "1") != NotAnswering)
            throw new InvalidOperationException("XMA can deny a single mod or report a service failure inside a successful HTTP response.");
    }
#endif
}
