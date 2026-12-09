using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud.Plugin.Services;

namespace Sorcha;

// Without this, the first draw of each studio panel after load compiles its code on the render thread: 14 to 24 ms for
// the first mod list and 8 to 18 ms for the saved looks, against at most 1.5 ms on later visits. Compiling Sorcha's
// methods on a background thread at load moves that cost off visible frames. Generic methods are skipped (they compile
// per instantiation); a method that cannot be prepared compiles on first use.
internal static class CodeWarmup
{
    public static Task Start(IPluginLog log, CancellationToken cancellation)
        => Task.Run(() =>
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var prepared = 0;
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var type in typeof(CodeWarmup).Assembly.GetTypes())
            {
                if (type.ContainsGenericParameters)
                    continue;
                foreach (var method in type.GetMethods(all))
                {
                    if (cancellation.IsCancellationRequested)
                        return;
                    if (method.IsAbstract || method.ContainsGenericParameters)
                        continue;
                    try
                    {
                        RuntimeHelpers.PrepareMethod(method.MethodHandle);
                        prepared++;
                    }
                    catch (Exception)
                    {
                        // Left to compile on first use.
                    }
                }
            }
            log.Information("[Warmup] Compiled {Count} methods in {Milliseconds:0} ms.", prepared,
                System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }, cancellation);
}
