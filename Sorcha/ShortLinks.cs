namespace Sorcha;

// Some XMA download links are shortened (bit.ly) and only redirect to the host that holds the file. One request asks the
// shortener where the link leads, without following it: the address it names is then read as if the page linked it
// (XmaSearch.ReadLinkedModAsync), so it still has to be on a host Sorcha downloads from. Neither address is logged.
internal sealed class ShortLinks(OnlineWeb web)
{
    public const string Name = "shortened";
    public const string NotAnswering = "This mod's download link did not answer. Try again later.";
    private const string Host = "bit.ly";
    private const int MaxCode = 64;

    // The short link's https address, else null. Pages of 2019 still link http://bit.ly.
    public static Uri? Parse(string url)
    {
        if (url.Length > OnlineCatalog.MaxTextLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || !string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase))
            return null;
        var code = uri.AbsolutePath[1..];
        return code.Length is > 0 and <= MaxCode && code.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
            ? new Uri($"https://{Host}/{code}") : null;
    }

    // The address the link leads to, or null when it leads nowhere any more. Throws what LinkedFiles.IsReadFailure accepts
    // when the shortener does not answer.
    public Task<string?> ResolveAsync(Uri link, CancellationToken cancellation)
        => web.GetRedirectAsync(link, uri => ModSource.IsHttpsOn(uri, Host), cancellation);

#if DEBUG
    public static void SelfCheck()
    {
        // Mod 7560's link.
        if (Parse("https://bit.ly/2kuEEPB")?.AbsoluteUri != "https://bit.ly/2kuEEPB" || Parse("http://bit.ly/2kuEEPB?x=1#y")?.AbsoluteUri != "https://bit.ly/2kuEEPB")
            throw new InvalidOperationException("A short link must be asked over https, by its code alone.");
        foreach (var refused in new[]
        {
            "https://bit.ly/", "https://bit.ly/a/b", "https://bit.ly.example.org/2kuEEPB", "https://bit.ly:8443/2kuEEPB", "https://name@bit.ly/2kuEEPB",
            "ftp://bit.ly/2kuEEPB", "bit.ly/2kuEEPB", "https://drive.google.com/open?id=1888zQvR0vSy0AVo8Amq2ds8bpueDieuI",
        })
            if (Parse(refused) is not null)
                throw new InvalidOperationException("Only a plain short link on the shortener's own host may be asked where it leads.");
    }
#endif
}
