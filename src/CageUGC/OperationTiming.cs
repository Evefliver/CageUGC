using System.Diagnostics;
using System.Text.Json;

namespace CageUGC;

// Only the timings and the canonical tool name cross the measurement boundary.
internal sealed class OperationTiming
{
    internal static readonly AsyncLocal<OperationTiming?> Current = new();
    internal string? ActorInstance;
    internal string? ArchiveOwner;
    internal bool Pressure;
    internal long ActivityId;
    internal volatile bool StepDispatched;
    internal int Samples;
    private readonly long started = Stopwatch.GetTimestamp();
    private long capture, recognition, input;
    internal sealed record Stages(double WorkerMs, double CaptureMs, double RecognitionMs, double InputMs);
    private sealed record Sample(string Tool, bool Ok, double QueueMs, double RouteMs, Stages? Stages,
        double ReplyMs, double TotalMs);
    private static readonly Queue<Sample> History = new();

    internal enum Phase { Capture, Recognition, Input }
    internal readonly struct Measurement(Phase phase) : IDisposable
    {
        private readonly long start = Stopwatch.GetTimestamp();
        public void Dispose()
        {
            if (Current.Value is not { } timing) return;
            long ticks = Stopwatch.GetTimestamp() - start;
            switch (phase)
            {
                case Phase.Capture: Interlocked.Increment(ref timing.Samples); Interlocked.Add(ref timing.capture, ticks); break;
                case Phase.Recognition: Interlocked.Add(ref timing.recognition, ticks); break;
                case Phase.Input: Interlocked.Add(ref timing.input, ticks); break;
            }
        }
    }

    private static double Ms(long ticks) => Math.Round(1000d * ticks / Stopwatch.Frequency, 2);
    internal Stages Finish() => new(Ms(Stopwatch.GetTimestamp() - started), Ms(capture), Ms(recognition), Ms(input));

    internal static void Record(string name, ToolResult result, long start, long ready, long routed)
    {
        long end = Stopwatch.GetTimestamp();
        var sample = new Sample(name, result.Succeeded, Ms(ready - start), Ms(routed - ready),
            result.Timing, Ms(end - routed), Ms(end - start));
        lock (History)
        {
            if (History.Count >= 128) History.Dequeue();
            History.Enqueue(sample);
        }
    }

    internal static ToolResult Report(JsonElement args)
    {
        int limit = Math.Clamp(Mcp.Num(args, "limit") ?? 16, 1, 128);
        var tool = Mcp.Str(args, "tool");
        Sample[] recent;
        lock (History)
            recent = History.Where(item => tool == null || item.Tool == tool).TakeLast(limit).ToArray();
        var totals = recent.Select(item => item.TotalMs).Order().ToArray();
        double? Percentile(double p) => totals.Length == 0 ? null : totals[(int)Math.Ceiling(p * totals.Length) - 1];
        return ToolResult.From(new { count = recent.Length, p50Ms = Percentile(.50), p95Ms = Percentile(.95), p99Ms = Percentile(.99), recent });
    }
}
