namespace CageUGC;

// Resolves the effective appearance for this window from the settings shared by main and clone.
internal static class AppearanceMode
{
    internal const string Light = "light";
    internal const string Dark = "dark";

    internal static string Normalize(string? value) => value == Dark ? Dark : Light;

    internal static string Resolve(Settings settings, bool worker) =>
        Normalize(worker && !settings.FollowMainAppearance ? settings.WorkerAppearance : settings.Appearance);

    internal static string Label(string value) => value == Dark ? "深色" : "浅色";
}
