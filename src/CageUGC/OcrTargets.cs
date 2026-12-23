using System.Drawing;
using System.Text;
using System.Text.Json;

namespace CageUGC;

internal static class OcrTargets
{
    internal sealed record Hit(string Text, int X, int Y);

    internal static string Normalize(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c)));

    internal static Hit? Unique(JsonElement result, string text)
    {
        string target = Normalize(text);
        if (target.Length == 0) throw new CageException("CG351", "OCR 目标不能为空。");
        if (!result.TryGetProperty("recognition", out var rec) || !rec.TryGetProperty("words", out var words))
            return null;
        var rows = words.EnumerateArray().Select((word, index) =>
        {
            var rect = new RectangleF((float)word.GetProperty("x").GetDouble(), (float)word.GetProperty("y").GetDouble(),
                (float)word.GetProperty("width").GetDouble(), (float)word.GetProperty("height").GetDouble());
            return (Text: Normalize(Mcp.Str(word, "text") ?? ""), Rect: rect, Line: Mcp.Num(word, "line") ?? index);
        }).Where(word => word.Text.Length > 0 && word.Rect.Width > 0 && word.Rect.Height > 0).GroupBy(word => word.Line);
        RectangleF? match = null;
        foreach (var row in rows)
        {
            var items = row.ToArray();
            for (int i = 0; i < items.Length; i++)
            {
                string phrase = "";
                var bounds = items[i].Rect;
                for (int j = i; j < items.Length; j++)
                {
                    if (j > i && items[j].Rect.Left - items[j - 1].Rect.Right > 2 * Math.Max(items[j].Rect.Height, items[j - 1].Rect.Height))
                        break;
                    phrase += items[j].Text;
                    if (!target.StartsWith(phrase, StringComparison.OrdinalIgnoreCase)) break;
                    bounds = RectangleF.Union(bounds, items[j].Rect);
                    if (!phrase.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
                    if (match is not null) throw new CageException("CG351", $"OCR 发现多个「{text}」，请缩小 region 后再定位。");
                    match = bounds;
                    break;
                }
            }
        }
        if (match is not { } hit) return null;
        var frame = result.GetProperty("frame");
        double At(string name) => frame.GetProperty(name).GetDouble();
        return new Hit(text, (int)Math.Round(At("x") + (hit.X + hit.Width / 2) * At("sourceWidth") / At("width")),
            (int)Math.Round(At("y") + (hit.Y + hit.Height / 2) * At("sourceHeight") / At("height")));
    }
}
