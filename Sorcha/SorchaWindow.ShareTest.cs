using System.Diagnostics;

namespace Sorcha;

// /sorcha test share: the shared look on the player's own character, with sharing on (/sorcha share on) and the studio
// closed. It puts the share on again (LookShare.Republish), then checks each link a pair's Sorcha relies on: the carrier
// is written and on the collection, Penumbra serves it for the character's bind-point file when the redraw loads it
// (the event a sync plugin records), and reading the character back (LookShare.ReadFrom, as a recipient reads a pair)
// gives the share. Whether the sync plugin then remembers and sends it is checked outside the game, in its own files.
internal sealed partial class SorchaWindow
{
    private enum ShareTestStep
    {
        Idle,
        WaitingForPublish,
        WaitingForLoad,
    }

    private static readonly TimeSpan ShareTestLimit = TimeSpan.FromSeconds(20);
    private ShareTestStep shareTestStep;
    private long shareTestStarted;
    private IDisposable? shareTestWatch;
    private nint shareTestAddress;
    // Set from Penumbra's loading threads once the character was served the carrier.
    private volatile bool shareTestLoaded;

    public void StartShareTest()
    {
        if (shareTestStep != ShareTestStep.Idle)
            return;
        if (objectTable.LocalPlayer is not { } player)
        {
            Trace("test.share.finish", false, "No character is logged in.");
            return;
        }
        if (!lookShare.Enabled || isOpen)
        {
            Trace("test.share.finish", false, isOpen ? "Close the studio first." : "Sharing is off; turn it on with /sorcha share on.");
            return;
        }
        shareTestAddress = player.Address;
        shareTestLoaded = false;
        shareTestWatch = preview.WatchResolves(OnShareTestResolve);
        lookShare.Republish();
        shareTestStarted = Stopwatch.GetTimestamp();
        shareTestStep = ShareTestStep.WaitingForPublish;
        Trace("test.share.start", true, "Putting the shared look on the character again.");
    }

    private void OnShareTestResolve(nint address, string gamePath, string resolved)
    {
        if (address != shareTestAddress || !gamePath.EndsWith(".eid", StringComparison.OrdinalIgnoreCase) || lookShare.PublishedCarrier is not { } carrier)
            return;
        // Penumbra may prefix a resolved path with its cache tag, |tag|path.
        var file = resolved.StartsWith('|') && resolved.Split('|') is [_, _, var path, ..] ? path : resolved;
        if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(carrier), StringComparison.OrdinalIgnoreCase))
            shareTestLoaded = true;
    }

    private void AdvanceShareTest()
    {
        if (shareTestStep == ShareTestStep.Idle)
            return;
        var waited = Stopwatch.GetElapsedTime(shareTestStarted);
        switch (shareTestStep)
        {
            case ShareTestStep.WaitingForPublish:
                if (lookShare.PublishedCarrier is not { } carrier)
                {
                    if (waited > ShareTestLimit)
                        FinishShareTest(false, $"The shared look was not put on: {lookShare.Status}");
                    return;
                }
                var size = new FileInfo(carrier).Length;
                Trace("test.share.published", true, $"Carrier of {size} bytes on the character's collection, listing {lookShare.SharedModCount} mods.");
                shareTestStep = ShareTestStep.WaitingForLoad;
                return;

            case ShareTestStep.WaitingForLoad:
                if (!shareTestLoaded)
                {
                    if (waited > ShareTestLimit)
                        FinishShareTest(false, "The redraw did not load the carrier for the character's bind-point file.");
                    return;
                }
                Trace("test.share.loaded", true, "Penumbra served the carrier for the character's bind-point file at the redraw.");
                if (objectTable.LocalPlayer is not { } player || lookShare.ReadFrom(player) is not { } shared)
                {
                    FinishShareTest(false, "Reading the character back gave no shared look.");
                    return;
                }
                Trace("test.share.read", shared.Mods.Length == lookShare.SharedModCount,
                    $"Reading the character back gives the shared look: {shared.Mods.Length} mods, {shared.Mods.Count(mod => mod.Website.Length > 0)} with a page.");
                // The player's own share, planned against the player's own library, has nothing to download.
                var plan = SharedLookPlan.For(shared, preview.Mods.Select(mod => (mod.Directory, mod.Name, mod.XmaId)));
                Trace("test.share.plan", plan.Installed == shared.Mods.Length,
                    $"Planned against this library: {plan.Installed} installed, {plan.Downloads.Length} to download, {plan.Unavailable} out of reach.");
                // Its options as a partner's files. Options of group kinds the layout does not read count as unknown, so
                // only files are required.
                var (files, unknown) = preview.SharedLookFiles(plan.Steps.Where(step => step.Route == SharedModRoute.Installed).Select(step => (step.Key, step.Mod)));
                FinishShareTest(shared.Mods.Length == lookShare.SharedModCount && plan.Installed == shared.Mods.Length && files.Count > 0,
                    $"The share's options give a partner {files.Count} files ({PartnerLook.DescribeKinds(files.Keys)}); {unknown} options not read.");
                return;
        }
    }

    private void FinishShareTest(bool passed, string detail)
    {
        shareTestWatch?.Dispose();
        shareTestWatch = null;
        shareTestStep = ShareTestStep.Idle;
        Trace("test.share.finish", passed, detail);
    }
}
