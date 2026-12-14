namespace Sorcha;

// A fixed list of missing mods. The bar counts work done, including unsuccessful searches. Only arrivals
// count as installed. A stopped search leaves the unattempted part of the bar empty.
internal sealed class SharedDownload(SharedTarget target, SharedModStep[] steps, string bodyMod)
{
    public SharedTarget Target { get; } = target;
    public string BodyMod { get; } = bodyMod;
    public SharedModStep[] Steps { get; } = steps;
    public int Next { get; private set; }
    public Task<OnlineEntry>? Resolving { get; set; }
    public bool Installing { get; set; }
    public int Installed { get; private set; }
    public string? LastProblem { get; private set; }
    public bool Finished => Next == Steps.Length || LastProblem is XmaSearch.NotAnswering or XmaSearch.NotUnderstood;
    public string CurrentTitle => title ??= Finished ? string.Empty : OnlineCatalog.DisplayText(Steps[Next].Mod.Name);
    private string? title;

    // Penumbra's install estimate may change when a package needs an update. Keep the bar moving forward.
    private float stepProgress;

    public float Progress(float current)
    {
        if (!Finished)
            stepProgress = Math.Max(stepProgress, Math.Clamp(current, 0f, 1f));
        return (Next + stepProgress) / Steps.Length;
    }

    public void CompleteStep(string? problem)
    {
        if (problem is null)
            Installed++;
        else
            LastProblem = problem;
        Installing = false;
        title = null;
        stepProgress = 0;
        Next++;
    }

#if DEBUG
    internal static void SelfCheck()
    {
        var step = new SharedModStep(new SharedMod("Mod", string.Empty, []), SharedModRoute.XmaByName, "Mod", string.Empty);
        var queue = new SharedDownload(new SharedTarget(null, null), [step, step], string.Empty);
        if (queue.Progress(0) != 0 || queue.Progress(0.5f) != 0.25f || queue.Progress(0.3f) != 0.25f)
            throw new InvalidOperationException("Shared progress must include the current mod without going backwards.");
        queue.CompleteStep("No match");
        if (queue.Finished || queue.Progress(0) != 0.5f || queue.Installed != 0)
            throw new InvalidOperationException("A failed search counts as work, never as an install.");
        queue.CompleteStep(null);
        if (!queue.Finished || queue.Progress(0) != 1 || queue.Installed != 1 || queue.LastProblem != "No match")
            throw new InvalidOperationException("A partial result must keep both the success count and the last failure.");

        var hint = new SharedModStep(step.Mod, SharedModRoute.XmaHint, "143479", string.Empty);
        foreach (var json in new[]
        {
            """{ "success": false, "error": { "code": 403, "title": "Access Denied" } }""",
            """{ "mod": { "id": 2, "name": "Another mod", "type": 1 } }""",
            """{ "mod": { "id": 143479 } }""",
            "{}",
            "not json",
        })
        {
            var retry = new SharedDownload(queue.Target, [hint, step], string.Empty);
            retry.CompleteStep(XmaSearch.ModPageProblem(json, hint.Key));
            if (retry.Finished || retry.Next != 1 || retry.Installed != 0 || retry.LastProblem is null)
                throw new InvalidOperationException("A denied or unreadable mod page must leave the next shared mod queued.");
            retry.CompleteStep(null);
            if (!retry.Finished || retry.Installed != 1 || retry.Progress(0) != 1)
                throw new InvalidOperationException("The mod after a rejected page must still install and finish the queue.");
        }

        var rateLimit = XmaSearch.ModPageProblem("""{ "error": { "code": 429 } }""", hint.Key);
        foreach (var problem in new[] { XmaSearch.NotAnswering, XmaSearch.NotUnderstood, rateLimit })
        {
            var stopped = new SharedDownload(queue.Target, queue.Steps, string.Empty);
            stopped.CompleteStep(problem);
            if (!stopped.Finished || stopped.Progress(1) != 0.5f || stopped.Installed != 0)
                throw new InvalidOperationException("An outage, unreadable search or rate limit must stop before the next request.");
        }
    }
#endif
}
