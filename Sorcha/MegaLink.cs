namespace Sorcha;

// A public Mega link (mega.nz), where many XIV Mod Archive creators host their mods instead of uploading them to XMA;
// among XMA mods' external hosts, Mega is second only to Patreon. The XMA page links to a Mega file or folder, and
// Sorcha reads it through Mega's own API and decrypts the files itself (MegaClient, MegaCrypto), so such a mod installs
// in one click like one XMA hosts. MEGA's terms reserve its API for registered developers and approved apps; Sorcha
// uses the public API Mega's web client uses, and if MEGA objects, this source is removed.
//
// The key after '#' decrypts the link's files, so a link is never written to the log (the address is on the creator's
// public XMA page, and files.json keeps it like any listed package). Forms read (Mega's current and legacy links):
//   https://mega.nz/file/<handle>#<file key>           one file; the key is 43 base64url characters (32 bytes)
//   https://mega.nz/folder/<handle>#<folder key>       a folder; the key is 22 base64url characters (16 bytes)
//   .../folder/<handle>#<folder key>/file/<node>       one file inside a folder
//   .../folder/<handle>#<folder key>/folder/<node>     a folder inside a folder
//   https://mega.nz/#!<handle>!<file key>, https://mega.nz/#F!<handle>!<folder key>   legacy, also on mega.co.nz
// Address writes the first four forms, on mega.nz.
internal sealed record MegaLink(bool IsFolder, string Handle, string Key, string Node = "", string Subfolder = "")
{
    public const string Name = "Mega";
    public const string Host = "mega.nz";
    // Mega's API (a JSON command list POSTed to /cs) and the storage servers its download answers name
    // (gfs206n452.userstorage.mega.co.nz).
    private const string ApiHost = "g.api.mega.co.nz";
    private const string StorageSuffix = ".userstorage.mega.co.nz";
    private static readonly string[] LinkHosts = ["mega.nz", "www.mega.nz", "mega.co.nz", "www.mega.co.nz"];
    private const int HandleLength = 8;
    private const int FileKeyLength = 43;
    private const int FolderKeyLength = 22;

    public static readonly Uri Api = new($"https://{ApiHost}/cs");

    public string Address => IsFolder
        ? $"https://{Host}/folder/{Handle}#{Key}{(Node.Length > 0 ? "/file/" + Node : Subfolder.Length > 0 ? "/folder/" + Subfolder : string.Empty)}"
        : $"https://{Host}/file/{Handle}#{Key}";

    // 32 bytes for a file (its AES key, nonce and MAC; MegaCrypto), 16 for a folder (the key of its nodes' keys).
    public byte[] KeyBytes => MegaCrypto.FromBase64Url(Key) ?? throw new InvalidOperationException("A parsed Mega link always has a valid key.");

    // The same folder link pointing at one file inside it.
    public MegaLink WithNode(string node) => this with { Node = node, Subfolder = string.Empty };

    // A Mega file or folder link in one of the forms above, else null.
    public static MegaLink? Parse(string url)
    {
        if (url.Length > OnlineCatalog.MaxTextLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0 || uri.Query.Length > 0
            || !LinkHosts.Contains(uri.Host.ToLowerInvariant()))
            return null;
        var fragment = uri.Fragment.StartsWith('#') ? uri.Fragment[1..] : string.Empty;
        var path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path.Length == 0)
        {
            var legacy = fragment.Split('!');
            return legacy switch
            {
                ["", var handle, var key] => File(handle, key),
                ["F", var handle, var key] => Folder(handle, key, string.Empty, string.Empty),
                _ => null,
            };
        }
        if (path.Length != 2)
            return null;
        var parts = fragment.Split('/');
        return (path[0], parts) switch
        {
            ("file", [var key]) => File(path[1], key),
            ("folder", [var key]) => Folder(path[1], key, string.Empty, string.Empty),
            ("folder", [var key, "file", var node]) => IsHandle(node) ? Folder(path[1], key, node, string.Empty) : null,
            ("folder", [var key, "folder", var subfolder]) => IsHandle(subfolder) ? Folder(path[1], key, string.Empty, subfolder) : null,
            _ => null,
        };
    }

    // Mega's API endpoint, exactly.
    public static bool IsApi(Uri uri) => ModSource.IsHttpsOn(uri, ApiHost) && uri.AbsolutePath == "/cs";

    // A download address Mega's API gave: https on the default port on one of its storage servers.
    public static bool IsStorage(Uri uri)
        => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.Host.Length > StorageSuffix.Length && uri.Host.EndsWith(StorageSuffix, StringComparison.OrdinalIgnoreCase);

    // A node or link handle: 8 base64url characters.
    public static bool IsHandle(string text) => text.Length == HandleLength && text.All(IsBase64UrlCharacter);

    private static MegaLink? File(string handle, string key)
        => IsHandle(handle) && IsKey(key, FileKeyLength, 32) ? new MegaLink(false, handle, key) : null;

    private static MegaLink? Folder(string handle, string key, string node, string subfolder)
        => IsHandle(handle) && IsKey(key, FolderKeyLength, 16) ? new MegaLink(true, handle, key, node, subfolder) : null;

    private static bool IsKey(string key, int length, int bytes)
        => key.Length == length && key.All(IsBase64UrlCharacter) && MegaCrypto.FromBase64Url(key)?.Length == bytes;

    private static bool IsBase64UrlCharacter(char character) => char.IsAsciiLetterOrDigit(character) || character is '-' or '_';

#if DEBUG
    public static void SelfCheck()
    {
        const string folder = "https://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA";
        const string fileKey = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQ";
        if (Parse(folder) is not { IsFolder: true, Handle: "BbsXkRRD", Key: "_hsF-gsqWhDxhHloIlzCSA", Node: "", Subfolder: "" } parsed
            || parsed.Address != folder || parsed.KeyBytes.Length != 16
            || Parse($"{folder}/file/ESl2kRgJ") is not { Node: "ESl2kRgJ" } inFolder || inFolder.Address != $"{folder}/file/ESl2kRgJ"
            || Parse($"{folder}/folder/ta0z0CDK") is not { Subfolder: "ta0z0CDK", Node: "" } sub || sub.WithNode("ESl2kRgJ").Address != $"{folder}/file/ESl2kRgJ"
            || Parse($"https://mega.nz/file/ESl2kRgJ#{fileKey}") is not { IsFolder: false, Handle: "ESl2kRgJ" } file || file.KeyBytes.Length != 32
            || Parse($"https://mega.co.nz/#!ESl2kRgJ!{fileKey}")?.Address != $"https://mega.nz/file/ESl2kRgJ#{fileKey}"
            || Parse("https://www.mega.nz/#F!BbsXkRRD!_hsF-gsqWhDxhHloIlzCSA")?.Address != folder)
            throw new InvalidOperationException("A Mega link must name its file or folder, its key and any node inside it.");
        foreach (var refused in new[]
        {
            "http://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA", "https://mega.nz.example.org/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA",
            "https://user@mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA", "https://mega.nz:8443/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA",
            "https://mega.nz/folder/BbsXkRRD", "https://mega.nz/folder/BbsXkRR#_hsF-gsqWhDxhHloIlzCSA", "https://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCS",
            "https://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCS=", $"https://mega.nz/file/ESl2kRgJ#{fileKey[..^1]}",
            $"https://mega.nz/folder/ESl2kRgJ#{fileKey}", "https://mega.nz/file/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA",
            "https://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA/file/../x", "https://mega.nz/folder/BbsXkRRD?x=1#_hsF-gsqWhDxhHloIlzCSA",
            "https://mega.nz/x", "https://mega.io/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA", "mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA",
        })
            if (Parse(refused) is not null)
                throw new InvalidOperationException("Only an https Mega link with a well-formed handle and key may name a Mega file.");
        if (!IsApi(Api) || IsApi(new Uri("https://g.api.mega.co.nz/other")) || IsApi(new Uri("http://g.api.mega.co.nz/cs"))
            || !IsStorage(new Uri("https://gfs206n452.userstorage.mega.co.nz/dl/abc")) || IsStorage(new Uri("http://gfs206n452.userstorage.mega.co.nz/dl/abc"))
            || IsStorage(new Uri("https://gfs206n452.userstorage.mega.co.nz:8080/dl/abc")) || IsStorage(new Uri("https://userstorage.mega.co.nz/dl/abc"))
            || IsStorage(new Uri("https://evil.example/.userstorage.mega.co.nz")) || IsStorage(new Uri("https://gfs.userstorage.mega.co.nz.evil.example/dl")))
            throw new InvalidOperationException("Sorcha may reach only Mega's API and its storage servers, over https.");
    }
#endif
}
