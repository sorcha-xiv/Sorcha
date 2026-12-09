using System.Diagnostics;
using Dalamud.Plugin.Services;

namespace Sorcha;

// Times a blocking plugin call on the framework thread and logs it when it takes a noticeable share of a frame,
// so a Dalamud "[HITCH] Long Sorcha..." line can be traced to the call behind it (tools\Get-SorchaLog.ps1 -Filter Slow).
// Logs only the step name and duration.
internal static class SlowStep
{
    private const double ThresholdMilliseconds = 8;

    public static T Measure<T>(IPluginLog log, string step, Func<T> action)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            return action();
        }
        finally
        {
            Report(log, step, started);
        }
    }

    // For draw code that cannot be wrapped in a delegate (ImGui calls in a loop): pass Stopwatch.GetTimestamp()
    // taken before it.
    public static void Report(IPluginLog log, string step, long started)
    {
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (elapsed >= ThresholdMilliseconds)
            log.Information("[Slow] {Step} took {Milliseconds:0.0} ms", step, elapsed);
    }

    public static void Measure(IPluginLog log, string step, Action action)
        => Measure(log, step, () =>
        {
            action();
            return true;
        });
}
