namespace Sorcha;

// A search's results, read for the list one XMA search page at a time (Search's reads, Paginate). XMA's search has a
// three-state nsfw option, like the NSFW button on its own search page: nsfw=false lists SFW mods only, nsfw=true NSFW
// mods only, and no nsfw at all (the button's "?") both kinds in XMA's one order; its search settings then echo nsfw
// as null. Signed in, a female Body search for "rue" had 10 pages without nsfw against 8 with nsfw=true, and the
// unfiltered list held 14 NSFW mods of 15 on its first page. A sign-in should add NSFW mods to the others, so a
// signed-in search (Query.Nsfw) leaves nsfw out, and a signed-out one sends nsfw=false.
// A mod XMA hosts no file of shows as a card at once and its page is read afterwards (CheckAsync).
internal sealed partial class XmaSearch
{
    // The search's read number page (from 1): XMA's search page of that number, as cards.
    private async Task<Page> ReadPageAsync(Query query, int page, CancellationToken cancellation)
    {
        var json = await client.GetJsonAsync(query.Path(page), cancellation).ConfigureAwait(false);
        var (items, totalPages, echoed) = ReadSearch(json, query.Nsfw);
        // XMA echoes the search it ran. A text it did not run would show unrelated mods as search results.
        if (query.Text.Length > 0 && !string.Equals(echoed?.Trim(), query.Text, StringComparison.OrdinalIgnoreCase))
            return new Page([], [], page, TextRefused);
        var (shown, leftOut) = Entries(items, listing: true);
        return new Page(shown, leftOut, Math.Max(totalPages, page), string.Empty);
    }

    // A mod XMA hosts no file of (SearchItem.Hosted) that no earlier read decided at this version is a card at once, with
    // its picture, and its action icon spins (IsChecking) until its page is read: one linking to Heliosphere
    // (HeliosphereLink), to a Mega or Google Drive file or folder or to a public Patreon post holding a package
    // (MegaClient, DriveClient, PatreonClient) then becomes one click, and the others open on XMA for the session and are
    // left out of later ones (not-one-click-5.json). Each such page is read once rather than checked on click, and
    // behind the cards: waiting for those reads before showing a page would make a first visit take about a second per
    // such mod with nothing on screen. A card that turns out to open on XMA keeps its place, so the page does not drift.
    // Only the list page on screen is checked, in card order, after the search pages it needs and before the next page's
    // read ahead (NextWork).

    // Guarded by sync. Cards (Mod.Key) waiting for their check this session.
    private readonly HashSet<string> toCheck = new(StringComparer.Ordinal);
    // A check XMA did not answer stops the others until the player's Try again or the next session: each would wait for
    // its own failure. The cards stay and a click reads their page. Guarded by sync.
    private bool checksStopped;

    // Whether the card's action icon shows the spinner. Asked for every card every frame; allocates nothing.
    public bool IsChecking(OnlineEntry entry)
    {
        lock (sync)
            return !checksStopped && toCheck.Contains(entry.Mod.Key)
                && !(modPages.TryGetValue(entry.Mod.Id, out var read) && read.IsCompleted);
    }

    // Guarded by sync. The first card of the list page waiting for its check, or null.
    private OnlineEntry? NextCheck(IReadOnlyList<OnlineEntry> cards)
        => checksStopped ? null : cards.FirstOrDefault(card => toCheck.Contains(card.Mod.Key));

    // Reads the card's mod page (ModPageAsync, which replaces the card with what it found) or waits for a read a click
    // started. A read that had failed earlier this session (a click's), a mod hidden while NSFW is not shown, or Mega,
    // Drive or Patreon not answering for a mod linking there, is not XMA failing now; the card's click reads it again.
    private async Task CheckAsync(OnlineEntry card, CancellationToken cancellation)
    {
        var read = ModPageAsync(card);
        var readBefore = read.IsCompleted;
        try
        {
            await read.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch (InvalidDataException exception) when (readBefore || exception.Message is NsfwHidden or MegaClient.NotAnswering or DriveClient.NotAnswering
            or PatreonClient.NotAnswering)
        {
        }
        catch (InvalidDataException)
        {
            lock (sync)
                checksStopped = true;
        }
        finally
        {
            lock (sync)
                toCheck.Remove(card.Mod.Key);
        }
    }
}
