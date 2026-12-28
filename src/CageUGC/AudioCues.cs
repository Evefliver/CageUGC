using System.Diagnostics;
using System.Text.Json;

namespace CageUGC;

// Only the already authorized 48 kHz stream is examined. No microphone or
// second capture and no persistent audio template. Offsets use PCM frames.
internal static class AudioCues
{
    internal sealed record Settings(int? Offset, int SampleMs, double Similarity, double Level, int LeadMs, int TailMs);
    internal sealed record Hit(int Offset, double Ms, double Db, double? Score, long DetectedAtMs);
    internal sealed record Report(int From, int To, int Rate, int? Reference, IReadOnlyList<Hit> Events, bool Truncated);
    private static readonly double[] Coefficients = new[] { 170, 280, 420, 575, 740, 915, 1100, 1320, 1560, 1850,
        2230, 2730, 3310, 3860, 4590, 5580, 6850, 8200 }.Select(f => 2 * Math.Cos(2 * Math.PI * f / 48000)).ToArray();
    private const int Block = 960;

    internal static Settings Parse(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object) throw new CageException("CG113", "声音条件需要对象。");
        int? offset = args.TryGetProperty("sampleOffset", out _) ?
            CloneAudio.Number(args, "sampleOffset", 0, 0, 5760000) : null;
        int ms = CloneAudio.Number(args, "sampleMs", 160, 60, 800);
        if (ms % 20 != 0) throw new CageException("CG113", "sampleMs 须为 20 毫秒的整数倍。");
        double Read(string name, double initial, double min, double max)
        {
            if (!args.TryGetProperty(name, out _)) return initial;
            if (Mcp.Dbl(args, name) is double n && double.IsFinite(n) && n >= min && n <= max) return n;
            throw new CageException("CG113", $"{name} 应在 {min} 到 {max} 之间。");
        }
        return new(offset, ms, Read("similarity",.88,.5,1), Read("db",-34,-90,0),
            CloneAudio.Number(args, "leadMs", 80, 0, 1500), CloneAudio.Number(args, "tailMs", 240, 0, 2500));
    }

    private static double Level(ReadOnlySpan<short> pcm)
    {
        double energy = 0;
        foreach (int x in pcm) energy += (double)x*x;
        return Math.Round(10 * Math.Log10(Math.Max(1, energy/pcm.Length) / (32768d * 32768)), 1);
    }

    // A sequence of normalized short-window spectral powers. Match changes
    // across time, not waveform polarity or exact playback level.
    private static double[] Bands(ReadOnlySpan<short> pcm)
    {
        var bands = new double[Coefficients.Length];
        double energy = 0;
        for (int j = 0; j < Coefficients.Length; j++)
        {
            double a = 0, b = 0, coef = Coefficients[j];
            foreach (short s in pcm)
            {
                double v = s + coef * a - b;
                b = a; a = v;
            }
            var power = Math.Max(0, a*a + b*b - coef*a*b);
            energy += power;
            bands[j] = Math.Sqrt(power);
        }
        double scale = Math.Sqrt(Math.Max(1,energy));
        for (int i = 0; i < bands.Length; i++) bands[i] /= scale;
        return bands;
    }

    internal static Report Detect(short[] samples, int offset, short[]? reference, Settings settings, long start)
    {
        double[][] target = [];
        if (settings.Offset != null)
        {
            if (reference == null || reference.Length != settings.SampleMs * 48 || Level(reference) < -70)
                throw new CageException("CG364","参考音效还未采集完成，或样本无有效声音。");
            target = Enumerable.Range(0,reference.Length / Block).Select(i => Bands(reference.AsSpan(i*Block,Block))).ToArray();
        }
        int slots = samples.Length / Block;
        var bands = new double[slots][];
        List<Hit> hits = [];
        bool high = false;
        int last = -1000;
        for (int i = 0; i < slots; i++)
        {
            var slice = samples.AsSpan(i*Block,Block);
            var db = Level(slice);
            if (target.Length > 0) bands[i] = Bands(slice);
            int at = i - Math.Max(1, target.Length) + 1;
            if (at < 0 || at - last < Math.Max(target.Length, 4)) continue;
            int position = offset + at*Block;
            if (settings.Offset is int seed && position < seed + target.Length * Block) continue;
            if (db < settings.Level)
            {
                if (db < settings.Level - 4) high = false;
                if (target.Length == 0) continue;
                db = Level(samples.AsSpan(at * Block, target.Length * Block));
                if (db < settings.Level) continue;
            }
            double? similarity = null;
            if (target.Length > 0)
            {
                double sum = 0;
                for (int k = 0; k < target.Length; k++)
                for (int j = 0; j < Coefficients.Length; j++)
                    sum += target[k][j] * bands[at+k][j];
                similarity = Math.Round(sum/target.Length,4);
                if (similarity < settings.Similarity) continue;
            }
            else if (high) continue;
            high = true;
            last = at;
            hits.Add(new(position, position/48d, db, similarity, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds));
            if (hits.Count == 32) return new(offset, offset + samples.Length,48000,settings.Offset,hits,true);
        }
        return new(offset, offset + samples.Length,48000,settings.Offset,hits,false);
    }
}
