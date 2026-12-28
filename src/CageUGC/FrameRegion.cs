using System.Drawing;
using System.Text.Json;

namespace CageUGC;

// Normalized against the whole observation, never the most recent crop.
internal readonly record struct FrameRegion(double X, double Y, double Width, double Height)
{
    internal static FrameRegion? Parse(JsonElement args, string field = "region")
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(field, out var region)) return null;
        if (region.ValueKind != JsonValueKind.Array || region.GetArrayLength() != 4 ||
            region.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out var n) ||
                !double.IsFinite(n) || n < 0 || n > 1))
            throw new CageException("CG304", "region 需要相对整图的 [x,y,宽,高]，每项 0–1。");
        var r = new FrameRegion(region[0].GetDouble(), region[1].GetDouble(), region[2].GetDouble(), region[3].GetDouble());
        if (r.Width <= 0 || r.Height <= 0 || r.X + r.Width > 1.000001 || r.Y + r.Height > 1.000001)
            throw new CageException("CG304", "region 必须有面积且完整落在画面内。");
        return r;
    }

    internal Rectangle Map(int width, int height) => Rectangle.FromLTRB(
        Math.Min(width - 1, (int)Math.Floor(X * width + 1e-9)), Math.Min(height - 1, (int)Math.Floor(Y * height + 1e-9)),
        Math.Min(width, (int)Math.Ceiling((X + Width) * width - 1e-9)), Math.Min(height, (int)Math.Ceiling((Y + Height) * height - 1e-9)));
}
