namespace CageUGC;

internal static class PreviewLayout
{
    internal static (int Width, int Height) Fit(int availableWidth, int availableHeight, int remoteWidth,
        int remoteHeight, bool upscale)
    {
        if (availableWidth <= 0 || availableHeight <= 0 || remoteWidth <= 0 || remoteHeight <= 0)
            return (0, 0);
        double scale = Math.Min((double)availableWidth / remoteWidth, (double)availableHeight / remoteHeight);
        if (!upscale) scale = Math.Min(1, scale);
        return (Math.Min(availableWidth, Math.Max(1, (int)Math.Round(remoteWidth * scale))),
            Math.Min(availableHeight, Math.Max(1, (int)Math.Round(remoteHeight * scale))));
    }
}
