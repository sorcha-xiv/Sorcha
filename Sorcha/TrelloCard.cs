using System.Net;
using System.Text.Json;

namespace Sorcha;

// Some XMA downloads are public Trello cards. Read only the card's current attachments, never
// its history, description or board. Only a single Mega file can become a package.
internal sealed class TrelloCard
{
    public const string NotAnswering = "Trello or Mega did not answer. Try again later.";
    private const string Host = "trello.com";
    private readonly string shortLink;

    private TrelloCard(string shortLink) => this.shortLink = shortLink;

    public static TrelloCard? Parse(string url)
    {
        if (url.Length > OnlineCatalog.MaxTextLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !ModSource.IsHttpsOn(uri, Host) || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;
        var parts = uri.AbsolutePath.Split('/');
        return parts is ["", "c", { Length: 8 } id, ..] && parts.Length <= 4 && id.All(char.IsAsciiLetterOrDigit)
            ? new TrelloCard(id) : null;
    }

    public async Task<MegaLink?> ReadFileAsync(OnlineWeb web, CancellationToken cancellation)
    {
        var api = new Uri($"https://{Host}/1/cards/{shortLink}?fields=shortLink,closed&attachments=true&attachment_fields=url");
        try
        {
            var json = await web.GetTextAsync(api, uri => ModSource.IsHttpsOn(uri, Host) && uri == api, cancellation).ConfigureAwait(false);
            return FileFrom(json);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return null;
        }
    }

    private MegaLink? FileFrom(string json)
    {
        using var document = JsonDocument.Parse(json);
        var card = document.RootElement;
        if (card.ValueKind != JsonValueKind.Object || !card.TryGetProperty("shortLink", out var id) || id.ValueKind != JsonValueKind.String || !id.ValueEquals(shortLink)
            || !card.TryGetProperty("closed", out var closed) || closed.ValueKind != JsonValueKind.False
            || !card.TryGetProperty("attachments", out var attachments) || attachments.ValueKind != JsonValueKind.Array)
            return null;

        MegaLink? found = null;
        foreach (var attachment in attachments.EnumerateArray())
        {
            if (attachment.ValueKind != JsonValueKind.Object || !attachment.TryGetProperty("url", out var value)
                || value.ValueKind != JsonValueKind.String || MegaLink.Parse(value.GetString()!) is not { } link)
                continue;
            if (link.IsFolder || found is not null)
                return null;
            found = link;
        }
        return found;
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string page = "https://trello.com/c/Abc123YZ";
        if (Parse(page) is not { } card || Parse(page + "/42-ribbon") is null
            || Parse("https://trello.com/b/Abc123YZ") is not null || Parse("https://trello.com.example.org/c/Abc123YZ") is not null
            || Parse("https://name@trello.com/c/Abc123YZ") is not null || Parse("http://trello.com/c/Abc123YZ") is not null
            || Parse("https://trello.com:8443/c/Abc123YZ") is not null || Parse(page + "?token=x") is not null
            || Parse(page + "/another/card") is not null || Parse(page + "1") is not null || Parse("https://trello.com/c/Abc12-YZ") is not null)
            throw new InvalidOperationException("Only public Trello card addresses can select the card to read.");

        var file = new MegaLink(false, "Abcd1234", new string('A', 43));
        var folder = new MegaLink(true, "Abcd1234", new string('A', 22));
        static string Card(params string[] urls) => JsonSerializer.Serialize(new
        {
            shortLink = "Abc123YZ",
            closed = false,
            attachments = urls.Select(url => new { url }),
        });
        var valid = Card("https://trello.com/image.jpg", file.Address);
        if (card.FileFrom(valid) != file || card.FileFrom(Card()) is not null || card.FileFrom(Card(folder.Address)) is not null
            || card.FileFrom(Card(file.Address, folder.Address)) is not null || card.FileFrom(Card(file.Address, file.Address)) is not null
            || card.FileFrom(Card(file.Address.Replace("mega.nz", "mega.nz.example.org"))) is not null
            || card.FileFrom(valid.Replace("Abc123YZ", "Abc123XX")) is not null || card.FileFrom(valid.Replace("false", "true")) is not null
            || card.FileFrom(valid.Replace("attachments", "actions")) is not null || card.FileFrom("null") is not null)
            throw new InvalidOperationException("Only one current Mega file attached to the requested open card can be used.");
    }
#endif
}
