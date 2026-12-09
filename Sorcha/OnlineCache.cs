namespace Sorcha;

// Keeps the files under online\<site> (OnlineLibrary's layout) from growing without end. Everything there is a copy Sorcha
// can fetch again: a mod Penumbra installed lives in Penumbra's own folder, a deleted package is downloaded again on the
// next click, and a deleted picture is fetched again when its card is drawn (the tryout record and pictures.json keep
// only addresses, and tolerate a missing file).
// - Packages: each packages\<id> folder and each cache\unpacked\<id>-<identity> folder (a modpack taken out of a bundle)
//   is one item. Items not written for PackageMaxAge go, then the oldest until the rest fit PackageBudget.
// - Pictures: each file under images\ and cache\thumbs\ is one item, kept within PictureBudget, oldest first.
// An item written in the last BusyWindow always stays, since a download or an unpack may be writing it. Prune runs once
// per plugin load, in the library's first background load (at the first studio open), before the player can click.
// The browser's own cache is cleared at each browser start instead (XmaBrowser).
internal static class OnlineCache
{
    public const long PackageBudget = 4L << 30;
    public static readonly TimeSpan PackageMaxAge = TimeSpan.FromDays(30);
    public const long PictureBudget = 256L << 20;
    private static readonly TimeSpan BusyWindow = TimeSpan.FromHours(1);

    // Never follows a link out of Sorcha's folder while measuring.
    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
    };

    internal sealed record Item(string Path, long Bytes, DateTime Written, bool IsFolder);

    // What Prune did; FailureType names the last error's type when an item could not be deleted. The caller logs it, so
    // this class stays free of Dalamud types for the offline checks.
    internal sealed record Result(int Removed, long Freed, int Failed, string? FailureType);

    // The items to delete, oldest first: those older than maxAge (when set), then the oldest until the rest fit budget.
    internal static IReadOnlyList<Item> Plan(IEnumerable<Item> items, long budget, TimeSpan? maxAge, DateTime now)
    {
        var doomed = new List<Item>();
        long kept = 0;
        foreach (var item in items.OrderByDescending(item => item.Written))
        {
            var busy = now - item.Written < BusyWindow;
            if (!busy && (now - item.Written > maxAge || kept + item.Bytes > budget))
                doomed.Add(item);
            else
                kept += item.Bytes;
        }
        doomed.Reverse();
        return doomed;
    }

    public static Result Prune(string root)
    {
        if (!Directory.Exists(root))
            return new Result(0, 0, 0, null);
        var now = DateTime.UtcNow;
        long freed = 0;
        var removed = 0;
        var failed = 0;
        string? failureType = null;
        foreach (var site in Directory.EnumerateDirectories(root))
        {
            var packages = Folders(Path.Combine(site, "packages")).Concat(Folders(Path.Combine(site, "cache", "unpacked")));
            var pictures = Files(Path.Combine(site, "images")).Concat(Files(Path.Combine(site, "cache", "thumbs")));
            foreach (var item in Plan(packages, PackageBudget, PackageMaxAge, now).Concat(Plan(pictures, PictureBudget, null, now)))
            {
                try
                {
                    if (item.IsFolder)
                        Directory.Delete(item.Path, true);
                    else
                        File.Delete(item.Path);
                    freed += item.Bytes;
                    removed++;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    failureType = exception.GetType().Name;
                }
            }
        }
        return new Result(removed, freed, failed, failureType);
    }

    private static IEnumerable<Item> Folders(string parent)
        => Directory.Exists(parent)
            ? new DirectoryInfo(parent).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }).Select(folder =>
            {
                var files = folder.EnumerateFiles("*", Walk).ToArray();
                return new Item(folder.FullName, files.Sum(file => file.Length),
                    files.Length == 0 ? folder.LastWriteTimeUtc : files.Max(file => file.LastWriteTimeUtc), true);
            }).ToArray()
            : [];

    private static IEnumerable<Item> Files(string parent)
        => Directory.Exists(parent)
            ? new DirectoryInfo(parent).EnumerateFiles("*", Walk).Select(file => new Item(file.FullName, file.Length, file.LastWriteTimeUtc, false)).ToArray()
            : [];

#if DEBUG
    public static void SelfCheck()
    {
        var now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        Item Old(string name, long bytes, double days) => new(name, bytes, now - TimeSpan.FromDays(days), true);
        const long gigabyte = 1L << 30;
        var plan = Plan([Old("new", 3 * gigabyte, 1), Old("middle", 2 * gigabyte, 2), Old("stale", 1, 40), Old("small", 1, 3), new("busy", gigabyte / 2, now.AddMinutes(-5), true)],
            PackageBudget, PackageMaxAge, now).Select(item => item.Path).ToArray();
        // busy and new fill 3.5 of the 4 GB, so middle does not fit and small does; stale is past the age limit.
        if (!plan.SequenceEqual(["stale", "middle"])
            || Plan([new("huge busy", 9 * gigabyte, now.AddMinutes(-1), true)], PackageBudget, PackageMaxAge, now).Count != 0)
            throw new InvalidOperationException("Old packages must go first by age, then oldest first until the rest fit the budget, never a busy one.");
        if (Plan([Old("a", 100, 400), Old("b", 100, 500)], PictureBudget, null, now).Count != 0
            || Plan([Old("a", PictureBudget, 2), Old("b", 1, 3)], PictureBudget, null, now).Select(item => item.Path).Single() != "b")
            throw new InvalidOperationException("Pictures must have no age limit and keep the newest within their budget.");

        var root = Path.Combine(Path.GetTempPath(), $"sorcha-cache-{Guid.NewGuid():N}");
        try
        {
            var site = Path.Combine(root, "xma");
            var stalePackage = Path.Combine(site, "packages", "1");
            var freshPackage = Path.Combine(site, "packages", "2");
            Directory.CreateDirectory(stalePackage);
            Directory.CreateDirectory(freshPackage);
            File.WriteAllText(Path.Combine(stalePackage, "a.pmp"), "x");
            File.SetLastWriteTimeUtc(Path.Combine(stalePackage, "a.pmp"), DateTime.UtcNow.AddDays(-45));
            File.WriteAllText(Path.Combine(freshPackage, "b.pmp"), "x");
            Directory.CreateDirectory(Path.Combine(site, "images"));
            File.WriteAllText(Path.Combine(site, "images", "1.jpg"), "x");
            if (Prune(root) is not { Removed: 1, Failed: 0 } || Directory.Exists(stalePackage) || !File.Exists(Path.Combine(freshPackage, "b.pmp")) || !File.Exists(Path.Combine(site, "images", "1.jpg")))
                throw new InvalidOperationException("Pruning must remove a stale package folder and keep fresh files.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
#endif
}
