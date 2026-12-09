using System.Text.Json;

namespace Sorcha;

// /sorcha test hosts: a survey of where XIV Mod Archive mods without a one-click file keep their downloads, to tell
// which hosts are worth an adapter. It always passes once it read pages; its result is the counts. It reads at most
// HostSurveyMaxReads mod pages: first the mods
// Sorcha left out of the player's lists (not-one-click-2.json), then the similar mods those pages list without any XMA
// download, which are likely hosted elsewhere too. Mod pages only (robots.txt leaves /modid/ open and closes /search),
// through XmaClient's queue, which spaces requests 1 s apart, plus HostSurveyGap: XMA sees one page every 3 s or more,
// about four minutes for 80 pages. Three failed reads stop it. LinkHosts names each link's site; the trace gives, per
// site, how many mods keep their primary download there and how many link to it at all, with up to three example ids.
// It reads real pages for minutes, so the harness runs it only by name.
internal sealed partial class SorchaWindow
{
    private const int HostSurveyMaxReads = 80;
    private const int HostSurveyMaxFailures = 3;
    private const int HostSurveyExamples = 3;
    private static readonly TimeSpan HostSurveyGap = TimeSpan.FromSeconds(2);

    private Task<HostSurvey>? hostSurvey;

    private sealed record HostSurvey(int Read, int LeftOut, int Similar, int Failed,
        Dictionary<string, List<string>> Primary, Dictionary<string, List<string>> Linked);

    public void StartHostSurveyTest()
    {
        if (!CanStartTest("[Sorcha hosts]", "hosts"))
            return;
        Trace("test.hosts.start", true, $"Reading up to {HostSurveyMaxReads} XIV Mod Archive mod pages, one every 3 s or more.");
        chatGui.Print($"[Sorcha hosts] Reading up to {HostSurveyMaxReads} XIV Mod Archive mod pages, slowly (about four minutes), to count where mods without a one-click file are hosted.");
        hostSurvey = Task.Run(() => SurveyHostsAsync(CancellationToken.None));
    }

    private void AdvanceHostSurveyTest()
    {
        if (hostSurvey is not { IsCompleted: true } survey)
            return;
        hostSurvey = null;
        xma.Stop();
        if (!survey.IsCompletedSuccessfully)
        {
            FinishHostSurveyTest(false, $"The survey stopped: {Describe(survey.Exception)}");
            return;
        }
        var result = survey.Result;
        Trace("test.hosts.primary", true, $"Primary download of {result.Read} mods: {Tally(result.Primary)}.");
        Trace("test.hosts.linked", true, $"Mods linking to each site at all: {Tally(result.Linked)}.");
        FinishHostSurveyTest(result.Read > 0, $"{result.Read} mod pages read ({result.LeftOut} left out of your lists, {result.Similar} similar mods without XMA downloads), "
            + $"{result.Failed} failed.");

        static string Tally(Dictionary<string, List<string>> sites)
            => string.Join("; ", sites.OrderByDescending(site => site.Value.Count).ThenBy(site => site.Key, StringComparer.Ordinal)
                .Select(site => $"{site.Key} {site.Value.Count} (e.g. {string.Join(", ", site.Value.Take(HostSurveyExamples))})"));
    }

    private async Task<HostSurvey> SurveyHostsAsync(CancellationToken cancellation)
    {
        var queue = new Queue<(string Id, bool LeftOut)>(xmaSearch.LeftOutIds().Where(XmaSearch.IsXmaId).Select(id => (id, true)));
        var seen = new HashSet<string>(queue.Select(item => item.Id), StringComparer.Ordinal);
        var primary = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var linked = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        int read = 0, leftOut = 0, similar = 0, failed = 0;
        while (queue.Count > 0 && read + failed < HostSurveyMaxReads && failed < HostSurveyMaxFailures)
        {
            var (id, fromLeftOut) = queue.Dequeue();
            if (read + failed > 0)
                await Task.Delay(HostSurveyGap, cancellation).ConfigureAwait(false);
            LinkHosts.PageLinks page;
            try
            {
                page = LinkHosts.Read(await xma.GetJsonAsync($"/modid/{id}?json=true", cancellation).ConfigureAwait(false));
            }
            catch (Exception exception) when (XmaClient.IsReadFailure(exception)
                || exception is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                failed++;
                continue;
            }
            read++;
            if (fromLeftOut)
                leftOut++;
            else
                similar++;
            Add(primary, page.Primary);
            foreach (var site in page.Sites.Distinct(StringComparer.Ordinal))
                Add(linked, site);
            foreach (var other in page.SimilarWithoutDownloads)
                if (seen.Add(other))
                    queue.Enqueue((other, false));

            void Add(Dictionary<string, List<string>> sites, string site)
            {
                if (!sites.TryGetValue(site, out var ids))
                    sites[site] = ids = [];
                ids.Add(id);
            }
        }
        return new HostSurvey(read, leftOut, similar, failed, primary, linked);
    }

    private void FinishHostSurveyTest(bool passed, string detail)
    {
        Trace("test.hosts.finish", passed, detail);
        chatGui.Print($"[Sorcha hosts] {(passed ? "DONE" : "FAIL")} - {detail} See dalamud.log for the counts.");
    }
}
