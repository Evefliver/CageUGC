using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;

namespace CageUGC;

// Anchor-based page recognition: a small screenshot region of a known page/state is matched by
// normalized grayscale difference in ~6-15 ms without OCR or a vision model. Together with the
// flow runner this gives a "SkyDive"-style state machine: known page -> scripted action -> verify page.
internal sealed class AnchorDef
{
    public override string ToString()=>Name;
    public string Name { get; set; } = "";
    public string File { get; set; } = "";
    public string? WindowTitle { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public double Threshold { get; set; } = 0.88;
    public string CreatedAt { get; set; } = "";
    public int Priority { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string ImagePath { get; set; } = "";
}

internal static class Anchors
{
    private static readonly object Gate = new();
    private static string Folder => Path.Combine(Store.Root, "Anchors");
    private static string BuiltInFolder => Path.Combine(AppContext.BaseDirectory, "Anchors");
    private const int SampleW = 48, SampleH = 24;
    private static readonly Dictionary<(string Path, int W, int H), (DateTime Stamp, long Length, double[] Pixels)> Samples = new();

    internal sealed record Hit(string Name, double Score, double Threshold, bool Matched, int Priority = 0, double? CenterY = null);
    internal sealed record State(string Window, string Title, string Process, bool Foreground, bool Occluded,
        int Width, int Height, string? Page, double Score, bool Matched, int AnchorCount, IReadOnlyList<Hit> Pages,
        long TookMs, long MatchMs, string Backend, GameViewport? Viewport = null);
    internal sealed record WaitResult(bool Ok, bool Reached, bool TimedOut, long WaitedMs, State? State, string? CaptureError);

    internal static AnchorDef[] Load()
    {
        var result = new Dictionary<string, AnchorDef>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in new[] { BuiltInFolder, Folder })
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.json").OrderBy(f => f))
            {
                try
                {
                    var def = JsonSerializer.Deserialize<AnchorDef>(File.ReadAllText(file), Store.Wire);
                    if (def is null || string.IsNullOrWhiteSpace(def.Name)) continue;
                    if (string.IsNullOrEmpty(def.File)) def.File = Path.ChangeExtension(Path.GetFileName(file), ".png");
                    def.ImagePath = Path.Combine(folder, Path.GetFileName(def.File));
                    if (File.Exists(def.ImagePath)) result[def.Name] = def;
                }
                catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { }
            }
        }
        return result.Values.ToArray();
    }

    private static string SafeName(string name) => new(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.').ToArray());

    internal static async Task<object> Save(string? windowSpec, string name, double[] region, double? threshold, CancellationToken stop)
    {
        ValidateRegion(name,region);
        using var grab=await WindowCapture.GrabAsync(windowSpec,1280,stop,preferVisible:true);
        return SavePicture(grab.Image,grab.Title,name,region,threshold,false);
    }

    private static string ValidateRegion(string name,double[] region)
    {
        string clean = SafeName(name.Trim());
        if (clean.Length is < 1 or > 48 || clean != name.Trim())
            throw new CageException("CG350", "锚点名须为 1–48 位字母/数字/中文/-/_/.。");
        if (region.Length != 4 || region.Any(v => double.IsNaN(v) || v < 0 || v > 1) || region[2] <= 0 || region[3] <= 0 ||
            region[0] + region[2] > 1.0001 || region[1] + region[3] > 1.0001)
            throw new CageException("CG350", "region 必须是相对坐标 [x, y, w, h]，每项 0..1，且不越界。");
        return clean;
    }
    internal static object SavePicture(Bitmap image,string title,string name,double[] region,double? threshold,bool onlyNew=true)
    {
        string clean=ValidateRegion(name,region);
        lock(Gate)
        {
            if(onlyNew && (Load().Any(a=>a.Name.Equals(clean,StringComparison.OrdinalIgnoreCase)) ||
                File.Exists(Path.Combine(Folder,clean+".png"))||File.Exists(Path.Combine(Folder,clean+".json"))))
                throw new CageException("CG350","该锚点名称已存在，请换一个名称。");
            int rx = (int)Math.Floor(region[0] * image.Width), ry = (int)Math.Floor(region[1] * image.Height);
            int rw = Math.Max(8, (int)Math.Ceiling(region[2] * image.Width)), rh = Math.Max(8, (int)Math.Ceiling(region[3] * image.Height));
            rx = Math.Clamp(rx, 0, image.Width - 1); ry = Math.Clamp(ry, 0, image.Height - 1);
            rw = Math.Clamp(rw, 1, image.Width - rx); rh = Math.Clamp(rh, 1, image.Height - ry);
            Directory.CreateDirectory(Folder);
            string file = clean + ".png";
            using (var crop = image.Clone(new Rectangle(rx, ry, rw, rh), PixelFormat.Format32bppRgb))
                crop.Save(Path.Combine(Folder, file), ImageFormat.Png);
            var def = new AnchorDef { Name = clean, File = file, ImagePath=Path.Combine(Folder,file), WindowTitle = title, X = (double)rx / image.Width,
                Y = (double)ry / image.Height, W = (double)rw / image.Width, H = (double)rh / image.Height,
                Threshold = Math.Clamp(threshold ?? 0.88, 0.3, 0.9999), CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
            File.WriteAllText(Path.Combine(Folder, clean + ".json"), JsonSerializer.Serialize(def, Store.Wire));
            return new { ok = true, anchor = def, window = title, captureSize = new { width = image.Width, height = image.Height } };
        }
    }

    internal static object List()
    {
        var all = Load();
        return new { anchors = all.Select(a => new { a.Name, a.WindowTitle, region = new[] { a.X, a.Y, a.W, a.H }, a.Threshold, a.CreatedAt,
            builtIn = Path.GetDirectoryName(a.ImagePath) == BuiltInFolder }).ToArray(), count = all.Length };
    }

    internal static bool Delete(string name)
    {
        string clean = SafeName(name);
        if (clean.Length == 0 || clean != name) return false;
        bool removed = false;
        foreach (var ext in new[] { ".json", ".png" })
        {
            string path = Path.Combine(Folder, clean + ext);
            if (File.Exists(path)) { File.Delete(path); removed = true; }
        }
        return removed;
    }

    internal static async Task<State> PageState(string? windowSpec, CancellationToken stop, AnchorDef[]? definitions = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        if (windowSpec != null && LiveFeed.Current.Value != null)
        {
            using var lease = await LiveFeed.Capture(windowSpec, System.Diagnostics.Stopwatch.GetTimestamp(), stop);
            return Identify(lease.Value, definitions);
        }
        // Calibrate game templates once from native client pixels. Shrinking
        // a captioned window to 960 first creates a second resampling step
        // and can lose the menu strokes at high desktop resolutions.
        bool game=definitions?.Any(d=>d.Name.StartsWith("yx.",StringComparison.Ordinal)||
            d.Name.StartsWith("genshin.",StringComparison.Ordinal))!=false;
        using var grab = await WindowCapture.GrabAsync(windowSpec, game?3840:960, stop, preferVisible: true);
        return Identify(grab, definitions, watch);
    }

    internal static State Identify(LiveFeed.Frame live, AnchorDef[]? definitions = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var frame = live.Sample;
        using var grab = new WindowCapture.NativeGrab
        {
            Image = live.Bitmap(), Hwnd = frame.Hwnd, Process = live.Process,
            Backend = live.Backend, Foreground = frame.Foreground, Occluded = frame.Occluded,
            Pid = frame.Pid, Title = frame.Title, Frame = frame.Area, Area = frame.Area, Client = live.Client
        };
        return Identify(grab, definitions, watch);
    }

    internal static State Identify(WindowCapture.NativeGrab grab, AnchorDef[]? definitions, System.Diagnostics.Stopwatch watch, Bitmap? calibrated=null)
    {
        using var measured = new OperationTiming.Measurement(OperationTiming.Phase.Recognition);
        var matchClock = System.Diagnostics.Stopwatch.StartNew();
        var defs = (definitions ?? Load()).Where(d => string.IsNullOrEmpty(d.WindowTitle) || grab.Title.Contains(d.WindowTitle, StringComparison.OrdinalIgnoreCase));
        GameViewport? viewport = grab.Process is "YuanShen" or "GenshinImpact" ? GameViewport.From(grab) : null;
        var templates = defs.ToArray();
        bool BuiltIn(AnchorDef def) => Path.GetDirectoryName(def.ImagePath) == BuiltInFolder &&
            (def.Name.StartsWith("yx.") || def.Name.StartsWith("genshin."));
        var scored = new List<Hit>();
        if (viewport?.Supported == true && templates.Any(BuiltIn))
        {
            using var fallback = calibrated==null ? viewport.Normalize(grab.Image) : null;
            var game=calibrated??fallback!;
            var installed = templates.Where(BuiltIn).ToArray();
            scored.AddRange(Score(game, installed));
            GenshinNavigation.Refine(game, installed, scored);
            scored.AddRange(Score(grab.Image,templates.Where(d=>!BuiltIn(d))));
        }
        else scored.AddRange(Score(grab.Image,templates));
        var best = Best(scored);
        return new State(grab.Hwnd.ToInt64().ToString("X"), grab.Title, grab.Process, grab.Foreground, grab.Occluded,
            grab.Image.Width, grab.Image.Height, best?.Matched == true ? best.Name : null, best?.Score ?? 0,
            best?.Matched == true, scored.Count, scored, watch.ElapsedMilliseconds, matchClock.ElapsedMilliseconds, grab.Backend, viewport);
    }

    internal static List<Hit> Score(Bitmap frame, IEnumerable<AnchorDef> defs)
    {
        var scored = new List<Hit>();
        foreach (var def in defs)
        {
            double score;
            try { score = Match(frame, def); }
            catch (Exception error) when (error is IOException or ArgumentException or System.Runtime.InteropServices.ExternalException) { score = 0; }
            scored.Add(new(def.Name, Math.Round(score, 4), def.Threshold, score >= def.Threshold, def.Priority));
        }
        return scored;
    }

    internal static Hit? Best(IEnumerable<Hit> hits) =>
        hits.OrderByDescending(hit => hit.Matched).ThenByDescending(hit => hit.Matched ? hit.Priority : 0)
            .ThenByDescending(hit => hit.Score).FirstOrDefault();

    internal static async Task<WaitResult> Wait(string? windowSpec, string[] wanted, int timeoutMs, CancellationToken stop,
        bool requireBest = false, AnchorDef[]? definitions = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int timeout = Math.Clamp(timeoutMs, 100, 60000);
        definitions ??= Load();
        State? last = null;
        string? captureError = null;
        int polls = 0;
        while (true)
        {
            try
            {
                last = await PageState(windowSpec, stop, definitions);
                captureError = null;
                bool matched = wanted.Length == 0 ? last.Matched :
                    requireBest ? wanted.Contains(last.Page, StringComparer.OrdinalIgnoreCase) :
                    last.Pages.Any(p => p.Matched && wanted.Contains(p.Name, StringComparer.OrdinalIgnoreCase));
                if (matched) return new(true, true, false, watch.ElapsedMilliseconds, last, null);
            }
            catch (CageException error) when (error.Code is "CG330" or "CG301")
            {
                captureError = error.Message;
            }
            int remaining = timeout - (int)watch.ElapsedMilliseconds;
            if (remaining <= 0) return new(false, false, true, watch.ElapsedMilliseconds, last, captureError);
            int delay = VisionPace.Interval((int)(last?.TookMs ?? 0), polls++ / 2, OperationTiming.Current.Value?.Pressure == true);
            await Task.Delay(Math.Min(delay, remaining), stop);
        }
    }

    internal static double Match(Bitmap frame, AnchorDef def)
    {
        int x = Math.Clamp((int)Math.Round(def.X * frame.Width), 0, frame.Width - 1);
        int y = Math.Clamp((int)Math.Round(def.Y * frame.Height), 0, frame.Height - 1);
        int w = Math.Clamp((int)Math.Round(def.W * frame.Width), 1, frame.Width - x);
        int h = Math.Clamp((int)Math.Round(def.H * frame.Height), 1, frame.Height - y);
        var region = new Rectangle(x, y, w, h);
        int gw = Math.Min(SampleW, Math.Max(4, w)), gh = Math.Min(SampleH, Math.Max(4, h));
        var pixels = ReferencePixels(def, gw, gh);
        if (pixels == null) return 0;
        Span<double> a = stackalloc double[gw * gh];
        Fill(frame, region, a, gw, gh);
        double sum = 0;
        for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - pixels[i]);
        return 1 - sum / (a.Length * 255.0);
    }

    private static double[]? ReferencePixels(AnchorDef def, int gw, int gh)
    {
        var file = new FileInfo(def.ImagePath);
        if (!file.Exists) return null;
        double[] pixels;
        lock (Gate)
        {
            var key = (file.FullName, gw, gh);
            if (!Samples.TryGetValue(key, out var cached) || cached.Stamp != file.LastWriteTimeUtc || cached.Length != file.Length)
            {
                using var sample = new Bitmap(file.FullName);
                pixels = new double[gw * gh];
                Fill(sample, new Rectangle(0, 0, sample.Width, sample.Height), pixels, gw, gh);
                if (Samples.Count >= 256) Samples.Clear();
                Samples[key] = (file.LastWriteTimeUtc, file.Length, pixels);
            }
            else pixels = cached.Pixels;
        }
        return pixels;
    }

    // Scan a single fixed column of the Paimon menu. One lock and one
    // template lookup for all offsets, even while the list is scrolling.
    internal static (double Score, double CenterY)? LocateRow(Bitmap image, AnchorDef def)
    {
        int x = (int)Math.Round(def.X * image.Width);
        int w = (int)Math.Round(def.W * image.Width);
        int h = (int)Math.Round(def.H * image.Height);
        int y0 = (int)(image.Height * .34);
        int rows = (int)(image.Height * .98) - y0;
        if (x < 0 || x + w > image.Width || w < 10 || h < 10 || rows < h) return null;
        var reference = ReferencePixels(def, SampleW, SampleH);
        if (reference == null) return null;
        var column = new double[rows * SampleW];
        Fill(image, new Rectangle(x, y0, w, rows), column, SampleW, rows);
        double minScore = Math.Max(.958, def.Threshold);
        double best = 0;
        int bestRow = 0;
        for (int offset = 0; offset <= rows - h; offset++)
        {
            double difference = 0;
            for (int j = 0; j < SampleH; j++)
            {
                int pos = (offset + (int)((j + .5) * h / SampleH)) * SampleW;
                for (int i = 0; i < SampleW; i++)
                    difference += Math.Abs(column[pos + i] - reference[j * SampleW + i]);
                if (difference > (1 - minScore) * 255 * reference.Length) break;
            }
            double score = 1 - difference / (255 * reference.Length);
            if (score < minScore) continue;
            if (best > 0 && offset - bestRow > h / 2) return null;
            if (score > best) { best = score; bestRow = offset; }
        }
        return best > 0 ? (best, (y0 + bestRow + h * .5) / image.Height) : null;
    }

    private static void Fill(Bitmap bitmap, Rectangle region, Span<double> target, int gw, int gh)
    {
        var bits = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* basePtr = (byte*)bits.Scan0;
                for (int gy = 0; gy < gh; gy++)
                for (int gx = 0; gx < gw; gx++)
                {
                    int sx = region.X + (int)((gx + 0.5) * region.Width / gw);
                    int sy = region.Y + (int)((gy + 0.5) * region.Height / gh);
                    byte* p = basePtr + sy * bits.Stride + sx * 4;
                    target[gy * gw + gx] = (p[2] * 0.3 + p[1] * 0.59 + p[0] * 0.11);
                }
            }
        }
        finally { bitmap.UnlockBits(bits); }
    }
}
