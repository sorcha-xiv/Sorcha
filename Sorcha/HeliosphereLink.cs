using System.Numerics;
using System.Text.RegularExpressions;

namespace Sorcha;

// A mod on Heliosphere (heliosphere.app), where some XIV Mod Archive creators host their mods instead of uploading them
// to XMA; the XMA page then links to the mod's Heliosphere page (XmaSearch.HeliosphereFile). Heliosphere has no package
// file to download: its website builds each .pmp in the browser, with a shared worker that reads the version's file
// list from its GraphQL API and fetches the files in batches from data.heliosphere.app. Sorcha runs that same builder
// in its own browser (XmaBrowser.Heliosphere.cs), so such a mod installs in one click like one XMA hosts. Heliosphere's
// terms ask unofficial clients for a written exception; Sorcha has none, and Heliosphere support is to be removed if
// Heliosphere objects.
//
// A mod's address is https://heliosphere.app/mod/<short id>: 26 characters of lowercase Crockford base32 holding the
// package's UUID shifted left by two bits (n8sqxvkt3s5t5evn9p74npvpp0 is aa337eee-7a1e-4ba2-bb75-4d8e4adb76b0).
internal sealed partial record HeliosphereLink(Guid Package)
{
    public const string Name = "Heliosphere";
    public const string Host = "heliosphere.app";
    private const string Alphabet = "0123456789abcdefghjkmnpqrstvwxyz";
    private const int ShortIdLength = 26;

    public string PageUrl => $"https://{Host}/mod/{Encode(Package)}";

    // The plugin names its installs "[HS] Package (Variant)". All variants advertise the same page.
    public string? Variant { get; init; }

    public static string? SharedVariant(string name)
    {
        name = name.Trim();
        var start = name.LastIndexOf(" (", StringComparison.Ordinal);
        return name.StartsWith("[HS] ", StringComparison.OrdinalIgnoreCase) && start > 5 && name.EndsWith(')')
            && name[(start + 2)..^1].Trim() is { Length: > 0 } variant ? variant : null;
    }

    // The mod of a Heliosphere mod page (https on the default port, Heliosphere's own host, /mod/<short id or UUID>
    // with anything after it), else null.
    public static HeliosphereLink? Parse(string url)
    {
        if (url.Length > OnlineCatalog.MaxTextLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !ModSource.IsHttpsOn(uri, Host))
            return null;
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || segments[0] != "mod")
            return null;
        return Decode(segments[1]) is { } package ? new HeliosphereLink(package)
            : Guid.TryParseExact(segments[1], "D", out var uuid) ? new HeliosphereLink(uuid)
            : null;
    }

    // The Heliosphere mods a text links to, in order, without repeats; a model-only mod's description names its original
    // this way (SorchaWindow.Requirements.cs).
    public static HeliosphereLink[] InText(string text)
        => [.. PageInText().Matches(text).Select(match => Parse(match.Value)).OfType<HeliosphereLink>().Distinct()];

    [GeneratedRegex(@"https://heliosphere\.app/mod/[0-9a-z-]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageInText();

    // A page or resource on Heliosphere's site or a subdomain of it (its file host), over https on the default port.
    public static bool IsOnSite(Uri uri)
        => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && (uri.Host.Equals(Host, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + Host, StringComparison.OrdinalIgnoreCase));

    // A file Heliosphere's page made in the browser (the built package) and hands over as a download.
    public static bool IsBuiltFile(string address) => address.StartsWith($"blob:https://{Host}/", StringComparison.Ordinal);

    private static Guid? Decode(string shortId)
    {
        if (shortId.Length != ShortIdLength)
            return null;
        var value = BigInteger.Zero;
        foreach (var character in shortId)
        {
            var digit = Alphabet.IndexOf(character, StringComparison.Ordinal);
            if (digit < 0)
                return null;
            value = (value << 5) | digit;
        }
        var bytes = (value >> 2).ToByteArray(isUnsigned: true, isBigEndian: true);
        if (bytes.Length > 16)
            return null;
        var padded = new byte[16];
        bytes.CopyTo(padded, 16 - bytes.Length);
        return new Guid(padded, bigEndian: true);
    }

    private static string Encode(Guid package)
    {
        Span<byte> bytes = stackalloc byte[16];
        package.TryWriteBytes(bytes, bigEndian: true, out _);
        var value = new BigInteger(bytes, isUnsigned: true, isBigEndian: true) << 2;
        var characters = new char[ShortIdLength];
        for (var index = ShortIdLength - 1; index >= 0; index--)
        {
            characters[index] = Alphabet[(int)(value & 31)];
            value >>= 5;
        }
        return new string(characters);
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string page = "https://heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp0";
        var serenity = Guid.Parse("aa337eee-7a1e-4ba2-bb75-4d8e4adb76b0");
        if (Parse(page)?.Package != serenity || Parse($"{page}/variant/x?tab=files")?.Package != serenity
            || Parse("https://heliosphere.app/mod/aa337eee-7a1e-4ba2-bb75-4d8e4adb76b0")?.PageUrl != page
            || new HeliosphereLink(serenity).PageUrl != page || new HeliosphereLink(Guid.Empty).PageUrl != "https://heliosphere.app/mod/00000000000000000000000000")
            throw new InvalidOperationException("A Heliosphere mod's short id must be its UUID in Crockford base32, shifted by two bits.");
        foreach (var refused in new[]
        {
            "http://heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp0", "https://heliosphere.app.example.org/mod/n8sqxvkt3s5t5evn9p74npvpp0",
            "https://user@heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp0", "https://heliosphere.app:8443/mod/n8sqxvkt3s5t5evn9p74npvpp0",
            "https://heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp", "https://heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvppu",
            "https://heliosphere.app/user/n8sqxvkt3s5t5evn9p74npvpp0", "https://heliosphere.app/", "heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp0",
        })
            if (Parse(refused) is not null)
                throw new InvalidOperationException("Only https mod pages on Heliosphere's own host may name a Heliosphere mod.");
        if (!IsOnSite(new Uri("https://data.heliosphere.app/files/a")) || !IsOnSite(new Uri("https://heliosphere.app/api/graphql"))
            || IsOnSite(new Uri("https://evilheliosphere.app/")) || IsOnSite(new Uri("http://heliosphere.app/")) || IsOnSite(new Uri("http://localhost:27389/install"))
            || !IsBuiltFile("blob:https://heliosphere.app/0c6f") || IsBuiltFile("blob:https://heliosphere.app.example.org/0c6f") || IsBuiltFile("https://heliosphere.app/a.pmp"))
            throw new InvalidOperationException("A Heliosphere build may reach only Heliosphere's own hosts, and save only a file its page made.");
        // Koneko's Spring Ribbon Rue+ YAS's description, trimmed.
        if (!InText($"Since this is model only, you are required to download the original: https://heliosphere.app/mod/m56exewres66v770qpdq1ywm2w\nAgain {page}. And {page}/x https://ko-fi.com/rifuya")
                .Select(link => link.PageUrl).SequenceEqual(["https://heliosphere.app/mod/m56exewres66v770qpdq1ywm2w", page])
            || InText("https://evilheliosphere.app/mod/m56exewres66v770qpdq1ywm2w http://heliosphere.app/mod/m56exewres66v770qpdq1ywm2w").Length != 0)
            throw new InvalidOperationException("A text's Heliosphere links must be its https mod pages, once each.");
    }
#endif
}
