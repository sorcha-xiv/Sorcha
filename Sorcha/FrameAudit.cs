using System.Diagnostics;
using System.Globalization;
#if DEBUG
using System.Text.RegularExpressions;
#endif
using static System.FormattableString;

namespace Sorcha;

// Where each frame's time goes, in fixed memory and with nothing allocated on an ordinary frame. For every frame: the
// game's whole frame time (the smoothness a player sees), Sorcha's own time in the framework update and in the draw,
// each split into named parts (Lap) with what each allocated. Waits that span frames (opening, a preview, closing) are
// kept as speeds. A window is a named stretch of frames, "studio" for a session and "closed" between sessions; Switch
// ends it and reports its summary. A frame on which Sorcha takes SlowMilliseconds or more is reported at once, with the
// part that took most of it and the last mark (an action or a trace step) before it.
// tools\Invoke-SorchaAudit.ps1 reads these lines from the log; SelfCheck holds their format.
// The update, the draw and commands all run on the game's main thread, so nothing here is synchronized.
internal sealed class FrameAudit
{
    // A noticeable share of a frame, as in SlowStep.
    public const double SlowMilliseconds = 8;
    private const int FramesKept = 5;
    // A window that is slow on every frame says so in its summary's count, not in thousands of lines.
    private const int SlowLinesPerWindow = 20;
    // A mark older than this many frames no longer explains a frame.
    private const long MarkFrames = 300;
    // A frame this many times the median is a stutter at any frame rate: with vertical sync it is a missed refresh.
    private const double StutterRatio = 1.5;

    private sealed class Tally(string name)
    {
        public readonly string Name = name;
        public long Count;
        public double Total;
        public double Max;
        public long Bytes;

        public void Add(double milliseconds, long allocated = 0)
        {
            Count++;
            Total += milliseconds;
            Max = Math.Max(Max, milliseconds);
            Bytes += allocated;
        }
    }

    // A distribution in buckets 2.2 % apart from 0.01 ms to about 10 s, so percentiles need no per-frame memory.
    private sealed class Spread
    {
        private const double Floor = 0.01;
        private const int PerDoubling = 32;
        private const int Buckets = 20 * PerDoubling;
        // Bucket 0 holds everything under Floor; bucket n runs from Floor * 2^((n - 1) / PerDoubling) to Floor * 2^(n / PerDoubling).
        private readonly int[] counts = new int[Buckets + 1];
        private long count;

        public double Max { get; private set; }

        public void Add(double milliseconds)
        {
            count++;
            Max = Math.Max(Max, milliseconds);
            counts[milliseconds < Floor ? 0 : Math.Min(Buckets, 1 + (int)(Math.Log2(milliseconds / Floor) * PerDoubling))]++;
        }

        public void Clear()
        {
            Array.Clear(counts);
            count = 0;
            Max = 0;
        }

        private int BucketAt(double share)
        {
            var rank = Math.Max(1, (long)Math.Ceiling(share * count));
            var seen = 0L;
            for (var bucket = 0; bucket < Buckets; bucket++)
            {
                seen += counts[bucket];
                if (seen >= rank)
                    return bucket;
            }
            return Buckets;
        }

        // The middle of the bucket that share of the samples reaches, never above the largest sample.
        public double Percentile(double share)
        {
            if (count == 0)
                return 0;
            var bucket = BucketAt(share);
            return Math.Min(Max, bucket == 0 ? Floor : Floor * Math.Pow(2, (bucket - 0.5) / PerDoubling));
        }

        // Samples in the buckets that start at ratio times the median's bucket or later.
        public long CountOver(double ratio)
        {
            if (count == 0)
                return 0;
            var over = 0L;
            for (var bucket = BucketAt(0.5) + (int)Math.Ceiling(Math.Log2(ratio) * PerDoubling) + 1; bucket <= Buckets; bucket++)
                over += counts[bucket];
            return over;
        }
    }

    private readonly record struct Frame(double Own, double Update, double Draw, double Interval, double Seconds,
        string Part, double PartMilliseconds, string Mark, long FramesAfterMark);

    private readonly Action<string> report;
    private readonly Spread intervals = new();
    private readonly Spread updates = new();
    private readonly Spread draws = new();
    private readonly Dictionary<string, Tally> parts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Tally> speeds = new(StringComparer.Ordinal);
    // The frames with the most time in Sorcha, and the longest frames whatever caused them, largest first.
    private readonly Frame[] slowest = new Frame[FramesKept];
    private readonly Frame[] longest = new Frame[FramesKept];
    private int slowestCount;
    private int longestCount;
    // Garbage collections of each generation when the window started.
    private readonly int[] collections = new int[3];
    private string window = "closed";
    private long frames;
    private double seconds;
    private long bytes;
    private int slowFrames;
    private string mark = string.Empty;
    private long markFrame;
    // The frame in progress: the costliest part so far, the update's and the draw's time and allocations.
    private string worstPart = string.Empty;
    private double worstPartMilliseconds;
    private double frameUpdate;
    private double frameDraw;
    private long frameBytes;
    private long phaseStarted;
    private long lapStarted;
    private long phaseBytes;
    private long lapBytes;
    private long drawStarted;

    public FrameAudit(Action<string> report)
    {
        this.report = report;
        Restart(window);
    }

    public void BeginUpdate() => BeginPhase(Stopwatch.GetTimestamp());

    public void EndUpdate() => frameUpdate += EndPhase("other update");

    // A frame runs from one draw's start to the next, so it holds the previous draw and the update that followed it.
    public void BeginDraw()
    {
        var now = Stopwatch.GetTimestamp();
        if (drawStarted != 0)
            AddFrame(Milliseconds(now - drawStarted), frameUpdate, frameDraw, frameBytes);
        frameUpdate = frameDraw = 0;
        frameBytes = 0;
        drawStarted = now;
        BeginPhase(now);
    }

    public void EndDraw() => frameDraw += EndPhase("other draw");

    // Names the time since the phase began or the previous lap; what follows the last lap is the phase's "other".
    public void Lap(string part)
    {
        var now = Stopwatch.GetTimestamp();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        AddPart(part, Milliseconds(now - lapStarted), allocated - lapBytes);
        lapStarted = now;
        lapBytes = allocated;
    }

    // An action or step that may explain the frames right after it.
    public void Mark(string name)
    {
        mark = name;
        markFrame = frames;
    }

    public void Speed(string name, double milliseconds) => TallyOf(speeds, name).Add(milliseconds);

    public void SpeedSince(string name, long started) => Speed(name, Stopwatch.GetElapsedTime(started).TotalMilliseconds);

    // Reports the window so far and starts the next one.
    public void Switch(string next)
    {
        foreach (var line in Summary(GC.CollectionCount(0) - collections[0], GC.CollectionCount(1) - collections[1], GC.CollectionCount(2) - collections[2]))
            report(line);
        Restart(next);
    }

    private void Restart(string next)
    {
        window = next;
        frames = 0;
        seconds = 0;
        bytes = 0;
        slowFrames = 0;
        slowestCount = longestCount = 0;
        // The last mark still explains the new window's first frames.
        markFrame = 0;
        intervals.Clear();
        updates.Clear();
        draws.Clear();
        parts.Clear();
        speeds.Clear();
        for (var generation = 0; generation < collections.Length; generation++)
            collections[generation] = GC.CollectionCount(generation);
    }

    private void BeginPhase(long now)
    {
        phaseStarted = lapStarted = now;
        phaseBytes = lapBytes = GC.GetAllocatedBytesForCurrentThread();
    }

    private double EndPhase(string rest)
    {
        var now = Stopwatch.GetTimestamp();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        AddPart(rest, Milliseconds(now - lapStarted), allocated - lapBytes);
        frameBytes += allocated - phaseBytes;
        return Milliseconds(now - phaseStarted);
    }

    private static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private static Tally TallyOf(Dictionary<string, Tally> tallies, string name)
    {
        if (!tallies.TryGetValue(name, out var tally))
            tallies[name] = tally = new Tally(name);
        return tally;
    }

    private void AddPart(string part, double milliseconds, long allocated)
    {
        TallyOf(parts, part).Add(milliseconds, allocated);
        if (milliseconds > worstPartMilliseconds)
        {
            worstPart = part;
            worstPartMilliseconds = milliseconds;
        }
    }

    private void AddFrame(double interval, double update, double draw, long allocated)
    {
        var marked = mark.Length > 0 && frames - markFrame <= MarkFrames;
        var frame = new Frame(update + draw, update, draw, interval, seconds, worstPart, worstPartMilliseconds,
            marked ? mark : string.Empty, frames - markFrame);
        worstPart = string.Empty;
        worstPartMilliseconds = 0;
        frames++;
        seconds += interval / 1000;
        bytes += allocated;
        intervals.Add(interval);
        updates.Add(update);
        draws.Add(draw);
        Keep(slowest, ref slowestCount, frame, byInterval: false);
        Keep(longest, ref longestCount, frame, byInterval: true);
        if (frame.Own < SlowMilliseconds)
            return;
        slowFrames++;
        if (slowFrames <= SlowLinesPerWindow)
            report(Invariant($"[Frame] {Cost(frame)} in a {frame.Interval:0.0} ms frame{After(frame)}."));
    }

    private static void Keep(Frame[] kept, ref int count, in Frame frame, bool byInterval)
    {
        var key = byInterval ? frame.Interval : frame.Own;
        var at = count;
        while (at > 0 && (byInterval ? kept[at - 1].Interval : kept[at - 1].Own) < key)
            at--;
        if (at >= kept.Length)
            return;
        count = Math.Min(count + 1, kept.Length);
        Array.Copy(kept, at, kept, at + 1, count - at - 1);
        kept[at] = frame;
    }

    private static string Cost(in Frame frame)
        => Invariant($"{frame.Own:0.0} ms in Sorcha (update {frame.Update:0.0}, draw {frame.Draw:0.0}{Mostly(frame)})");

    private static string Mostly(in Frame frame)
        => frame.Part.Length > 0 ? Invariant($", mostly {frame.Part} {frame.PartMilliseconds:0.0}") : string.Empty;

    private static string After(in Frame frame)
        => frame.Mark.Length > 0 ? Invariant($", {frame.FramesAfterMark} {(frame.FramesAfterMark == 1 ? "frame" : "frames")} after {frame.Mark}") : string.Empty;

    private static string Percentiles(Spread spread, string format)
        => string.Join(' ',
            "p50", spread.Percentile(0.5).ToString(format, CultureInfo.InvariantCulture),
            "p95", spread.Percentile(0.95).ToString(format, CultureInfo.InvariantCulture),
            "p99", spread.Percentile(0.99).ToString(format, CultureInfo.InvariantCulture),
            "max", spread.Max.ToString(format, CultureInfo.InvariantCulture), "ms");

    private static Tally[] Sorted(Dictionary<string, Tally> tallies, Comparison<Tally> order)
    {
        var sorted = new Tally[tallies.Count];
        tallies.Values.CopyTo(sorted, 0);
        Array.Sort(sorted, order);
        return sorted;
    }

    // The window's lines, none for a window without frames. Parts are listed costliest first as mean per frame and
    // largest single frame, and those that never took 0.1 ms are left out; so are parts allocating under 0.1 KB a frame.
    private List<string> Summary(int generation0, int generation1, int generation2)
    {
        var lines = new List<string>();
        if (frames == 0)
            return lines;
        lines.Add(Invariant($"[Audit] {window}: {frames} frames in {seconds:0.0} s; frame {Percentiles(intervals, "0.0")}, {intervals.CountOver(StutterRatio)} over {StutterRatio:0.0} times the median; update {Percentiles(updates, "0.00")}; draw {Percentiles(draws, "0.00")}; {slowFrames} at {SlowMilliseconds:0} ms or more in Sorcha; {bytes / 1024.0 / frames:0.0} KB allocated per frame; collections {generation0}/{generation1}/{generation2}."));

        var costly = new List<string>();
        foreach (var part in Sorted(parts, (left, right) => right.Total.CompareTo(left.Total)))
        {
            if (part.Max >= 0.1)
                costly.Add(Invariant($"{part.Name} {part.Total / frames:0.00}/{part.Max:0.00}"));
        }
        if (costly.Count > 0)
            lines.Add($"[Audit] {window} parts (mean/max ms): {string.Join(", ", costly)}");

        var allocating = new List<string>();
        foreach (var part in Sorted(parts, (left, right) => right.Bytes.CompareTo(left.Bytes)))
        {
            if (part.Bytes / 1024.0 / frames >= 0.1)
                allocating.Add(Invariant($"{part.Name} {part.Bytes / 1024.0 / frames:0.0}"));
        }
        if (allocating.Count > 0)
            lines.Add($"[Audit] {window} allocations (KB per frame): {string.Join(", ", allocating)}");

        var waits = new List<string>();
        foreach (var speed in Sorted(speeds, (left, right) => string.CompareOrdinal(left.Name, right.Name)))
            waits.Add(Invariant($"{speed.Name} {speed.Count}x {speed.Total / speed.Count:0.0}/{speed.Max:0.0}"));
        if (waits.Count > 0)
            lines.Add($"[Audit] {window} speeds (times, mean/max ms): {string.Join(", ", waits)}");

        var slow = new List<string>();
        for (var index = 0; index < slowestCount; index++)
        {
            if (slowest[index].Own >= 1)
                slow.Add(Invariant($"{Cost(slowest[index])} at {slowest[index].Seconds:0.0} s{After(slowest[index])}"));
        }
        if (slow.Count > 0)
            lines.Add($"[Audit] {window} slowest: {string.Join("; ", slow)}");

        var stutter = intervals.Percentile(0.5) * StutterRatio;
        var stutters = new List<string>();
        for (var index = 0; index < longestCount; index++)
        {
            var frame = longest[index];
            if (frame.Interval >= stutter)
                stutters.Add(Invariant($"{frame.Interval:0.0} ms frame (Sorcha {frame.Own:0.0}{(frame.Own >= 1 ? Mostly(frame) : string.Empty)}) at {frame.Seconds:0.0} s{After(frame)}"));
        }
        if (stutters.Count > 0)
            lines.Add($"[Audit] {window} longest: {string.Join("; ", stutters)}");
        return lines;
    }

#if DEBUG
    internal static void SelfCheck()
    {
        var lines = new List<string>();
        var audit = new FrameAudit(lines.Add);
        audit.window = "studio";
        // A thousand frames at 60 fps; two frames after a preview, one where reading the files on screen takes 44 ms.
        for (var index = 0; index < 1000; index++)
        {
            if (index == 500)
                audit.Mark("preview");
            if (index == 502)
            {
                audit.AddPart("visible-files", 44, 0);
                audit.AddPart("list", 1.2, 2048);
                audit.AddFrame(50, 44.9, 1.2, 4096);
            }
            else
            {
                audit.AddPart("list", 0.8, 2048);
                audit.AddFrame(16.6, 0.1, 1.0, 4096);
            }
        }
        audit.Speed("preview", 3);
        audit.Speed("open", 1840);
        audit.Speed("preview", 9);
        lines.AddRange(audit.Summary(3, 2, 1));

        var head = Regex.Match(lines.Count == 7 ? lines[1] : string.Empty,
            @"^\[Audit\] studio: 1000 frames in 16\.6 s; frame p50 (?<frame>[\d.]+) p95 [\d.]+ p99 [\d.]+ max 50\.0 ms, 1 over 1\.5 times the median; update p50 (?<update>[\d.]+) p95 [\d.]+ p99 [\d.]+ max 44\.90 ms; draw p50 (?<draw>[\d.]+) p95 [\d.]+ p99 [\d.]+ max 1\.20 ms; 1 at 8 ms or more in Sorcha; 4\.0 KB allocated per frame; collections 3/2/1\.$");
        static bool Near(Group text, double expected)
            => Math.Abs(double.Parse(text.Value, CultureInfo.InvariantCulture) - expected) <= expected * 0.03;
        if (!head.Success || !Near(head.Groups["frame"], 16.6) || !Near(head.Groups["update"], 0.1) || !Near(head.Groups["draw"], 1.0))
            throw new InvalidOperationException("A window's summary must give its frames, percentiles within a bucket, stutters, slow frames, allocations and collections.");
        if (lines[0] != "[Frame] 46.1 ms in Sorcha (update 44.9, draw 1.2, mostly visible-files 44.0) in a 50.0 ms frame, 2 frames after preview."
            || lines[2] != "[Audit] studio parts (mean/max ms): list 0.80/1.20, visible-files 0.04/44.00"
            || lines[3] != "[Audit] studio allocations (KB per frame): list 2.0"
            || lines[4] != "[Audit] studio speeds (times, mean/max ms): open 1x 1840.0/1840.0, preview 2x 6.0/9.0"
            || !lines[5].StartsWith("[Audit] studio slowest: 46.1 ms in Sorcha (update 44.9, draw 1.2, mostly visible-files 44.0) at 8.3 s, 2 frames after preview; 1.1 ms in Sorcha (update 0.1, draw 1.0, mostly list 0.8) at 0.0 s", StringComparison.Ordinal)
            || lines[6] != "[Audit] studio longest: 50.0 ms frame (Sorcha 46.1, mostly visible-files 44.0) at 8.3 s, 2 frames after preview")
            throw new InvalidOperationException("A slow frame must be reported at once and in the summary with its costliest part and the mark before it, and each part with its time and allocations.");

        audit.Restart("closed");
        if (audit.Summary(0, 0, 0).Count != 0)
            throw new InvalidOperationException("A window without frames has nothing to report.");
    }
#endif
}
