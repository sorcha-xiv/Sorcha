using MegaFile = Sorcha.MegaClient.MegaFile;

namespace Sorcha;

// A creator archive can hold unrelated mods and repeat the same name under different years. Select by name,
// but keep the folder's actual identity for the second listing when the player downloads a bundle.
internal sealed record MegaFolder(string Handle, string Name)
{
    public static LinkedPick? Choose(MegaLink link, IReadOnlyList<MegaFile> files, string title)
    {
        title = title.Trim();
        if (title.Length > 0 && link.Node.Length == 0)
        {
            var matches = Named(files, title);
            var dash = title.IndexOf(" - ", StringComparison.Ordinal);
            if (matches.Length == 0 && dash > 0
                && (title.EndsWith(" - Bonus", StringComparison.OrdinalIgnoreCase) || title.EndsWith(" Collection", StringComparison.OrdinalIgnoreCase)))
                matches = Named(files, title[..dash].TrimEnd());

            if (matches is [var folder])
            {
                files = [.. files.Where(file => file.Folders.Contains(folder))];
                link = link with { Subfolder = folder.Handle };
                // A base mod can sit beside prints, a body conversion or an OLD subfolder. Those are not
                // interchangeable versions. Only a single explicitly named base pack can win over its siblings.
                var primary = files.Where(file => file.Folders[^1] == folder && IsBasePack(file, folder.Name.Trim())).Take(2).ToArray();
                if (primary.Length == 1)
                    files = primary;
            }
            else if (matches.Length > 1 || files.Any(file => file.Folders is [var first, ..]
                && first.Name.Length == 4 && first.Name.All(char.IsAsciiDigit)))
            {
                // Never turn an ambiguous match or a missing title in a year archive into the entire archive.
                return null;
            }
        }

        return LinkedFiles.Choose(files) switch
        {
            null => null,
            [var one] => new LinkedPick(one.Name, one.Size, link.WithNode(one.Handle).Address, false),
            var several => new LinkedPick(string.Empty, several.Sum(file => file.Size), link.Address, true),
        };
    }

    // A folder unpacked inside an identically named folder is one tree. Siblings with the same name are distinct.
    private static MegaFolder[] Named(IReadOnlyList<MegaFile> files, string title)
    {
        var updated = title + " UPDATED";
        return files.Select(file => file.Folders.FirstOrDefault(folder =>
                folder.Name.Trim().Equals(title, StringComparison.OrdinalIgnoreCase)
                || folder.Name.Trim().Equals(updated, StringComparison.OrdinalIgnoreCase)))
            .OfType<MegaFolder>().DistinctBy(folder => folder.Handle).Take(2).ToArray();
    }

    private static bool IsBasePack(MegaFile file, string title)
    {
        if (!LinkedFiles.IsModpack(file) || LegacyTexToolsPack.IsName(file.Name))
            return false;
        var stem = Path.GetFileNameWithoutExtension(file.Name).Trim();
        if (stem.EndsWith("_dt", StringComparison.OrdinalIgnoreCase))
            stem = stem[..^3];
        if (stem.EndsWith(" - Main", StringComparison.OrdinalIgnoreCase))
            stem = stem[..^7];
        return stem.Equals(title, StringComparison.OrdinalIgnoreCase) || stem.EndsWith(" - " + title, StringComparison.OrdinalIgnoreCase);
    }

#if DEBUG
    public static void SelfCheck()
    {
        var link = new MegaLink(true, "ROOTROOT", new string('A', 22));
        var year = new MegaFolder("YEARAAAA", "2022");
        var folder = new MegaFolder("FOLDERA1", "Silk");
        var nested = new MegaFolder("FOLDERA2", "Silk");
        var sibling = new MegaFolder("FOLDERB1", "Silken");
        static MegaFile File(string handle, string name, params MegaFolder[] folders) => new(handle, name, 10, [], folders);
        var other = File("UNWANTED", "Other.pmp", year, sibling);
        var first = File("FIRSTAAA", "Short.ttmp2", year, folder);
        var second = File("SECONDBB", "Long.ttmp2", year, folder);
        var bundle = Choose(link, [other, first, second], " silk ");
        if (bundle is not { IsBundle: true, Bytes: 20 }
            || MegaLink.Parse(bundle.Url) != (link with { Subfolder = folder.Handle })
            || Choose(link, [second, first, other], "Silk") != bundle
            || Choose(link, [other, first, second], "") is not { IsBundle: true, Bytes: 30 } all || all.Url != link.Address
            || Choose(link, [first with { Size = ModPackage.MaxPackageBytes }, second], "Silk") is not null)
            throw new InvalidOperationException("A named Mega bundle must keep only its subfolder through the download link.");

        var main = File("MAINFILE", "Studio - Silk - Main.ttmp2", year, folder);
        var copy = File("DUPLCOPY", main.Name, year, folder, nested);
        var legacy = File("OUTDATED", "Silk.pmp", year, folder, new MegaFolder("ARCHIVED", "OLD"));
        var current = File("UPTODATE", "Studio - Silk_dt.ttmp2", year, folder);
        var updated = File("UPDATEAA", "Silk UPDATED.pmp", year, new MegaFolder("LATESTAA", "Silk UPDATED"));
        if (Choose(link, [copy, other], "Silk")?.Url != link.WithNode(copy.Handle).Address
            || Choose(link, [copy, main, first, other], "Silk - The Spring Collection")?.Url != link.WithNode(main.Handle).Address
            || Choose(link, [legacy, current, first], "Silk")?.Url != link.WithNode(current.Handle).Address
            || Choose(link, [other, updated], "Silk")?.Url != link.WithNode(updated.Handle).Address
            || Choose(link, [first, other], "Silk - Bonus")?.Url != link.WithNode(first.Handle).Address
            || Choose(link, [File("MAINFILE", "Studio - Silk.pmp", folder), File("RECOLORA", "White Silk.pmp", folder)], "Silk")?.Url
                != link.WithNode("MAINFILE").Address)
            throw new InvalidOperationException("A titled archive must prefer the base package over copies, patches and older versions.");

        if (Choose(link, [other], "Silk") is not null || Choose(link, [other], "2022/Silken") is not null
            || Choose(link, [first, File("OTHERAAA", "Other.pmp", year, nested)], "Silk") is not null
            || Choose(link, [first, File("OTHERBBB", "Other.pmp", new MegaFolder("YEARBBBB", "2023"), nested)], "Silk") is not null
            || Choose(link, [], "Silk") is not null)
            throw new InvalidOperationException("An absent or ambiguous mod must not select the creator's entire Mega archive.");
    }
#endif
}
