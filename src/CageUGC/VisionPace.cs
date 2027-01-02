using System.Diagnostics;
using System.Drawing;

namespace CageUGC;

// The caller serializes captures. Pace from the start of the previous
// capture, so time spent in OCR or in the client counts towards the interval.
internal sealed class VisionPace
{
    private long started;
    private int costMs;
    private ulong? signature;
    private int unchanged;

    internal static int Interval(int captureMs, int stableFrames, bool pressure)
    {
        int baseMs = Math.Clamp(captureMs, 12, 150) * (pressure ? 4 : 1);
        int backoff = 1 << Math.Clamp(stableFrames, 0, 3);
        return Math.Clamp(Math.Max(baseMs, pressure ? 100 : 30) * backoff, 30, pressure ? 750 : 240);
    }

    internal async Task Begin(bool pressure, CancellationToken stop)
    {
        bool protect = MediaCenter.Worker && GameGuard.Active;
        if (started != 0)
        {
            int gap = Interval(costMs, unchanged, pressure || protect);
            if (protect) gap = Math.Max(gap, 1000 / GameGuard.LiveRate(30,true,MediaCenter.High));
            int delay = gap - (int)Math.Min(1000, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (delay > 0) await Task.Delay(delay, stop);
        }
        started = Stopwatch.GetTimestamp();
    }

    internal void Complete(Bitmap bitmap)
    {
        // Small luminance samples affect cadence only, never action validation.
        ulong hash = 14695981039346656037UL;
        for (int y = 1; y <= 8; y++)
        for (int x = 1; x <= 8; x++)
        {
            var pixel = bitmap.GetPixel(x * bitmap.Width / 9, y * bitmap.Height / 9);
            hash = unchecked((hash ^ (uint)((pixel.R + pixel.G + pixel.B) / 24)) * 1099511628211UL);
        }
        unchanged = signature == hash ? Math.Min(3, unchanged + 1) : 0;
        signature = hash;
        costMs = (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }
}
