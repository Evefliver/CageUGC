using System.IO;
using System.IO.Compression;
using System.Text.Json;
using CageUGC;

internal static class ReleaseUpdateTests
{
    internal static void Run(Action<bool, string> check)
    {
        const string tag = "v1.2.1";
        const string package = "CageUGC-1.2.1-win-x64";
        const string origin = "https://github.com/Evefliver/CageUGC/releases/download/" + tag + "/";
        var assets = new[] { package + ".zip", package + ".zip.sha256" }.Select(name => new
        {
            name, browser_download_url = origin + name
        }).ToArray();
        JsonElement Metadata(bool draft, bool preview) => JsonSerializer.SerializeToElement(new
        {
            tag_name = tag, draft, prerelease = preview, assets
        });
        check(ReleaseUpdate.Parse(Metadata(false, false), "1.1.0+20261227.3")?.Package == package &&
            ReleaseUpdate.Parse(Metadata(false, false), "1.2.0+local")?.Package == package &&
            ReleaseUpdate.Parse(Metadata(false, false), "1.2.1+local") == null &&
            ReleaseUpdate.Parse(Metadata(true, false), "1.1.0") == null &&
            ReleaseUpdate.Parse(Metadata(false, true), "1.1.0") == null,
            "update selects newer stable packages from the official release");
        var hex = new string('a', 64);
        check(!ReleaseUpdate.NewerStable(new Version(1,4,1),"1.5.0-beta.1+20270102.1") &&
            ReleaseUpdate.NewerStable(new Version(1,5,0),"1.5.0-beta.1+20270102.1") &&
            !ReleaseUpdate.NewerStable(new Version(1,5,0),"1.5.0-beta.invalid") &&
            ReleaseUpdate.NewerStable(new Version(1,4,1),"1.4.0+20261230.1"),"stable and beta upgrade ordering");
        foreach(bool previewFlag in new[]{false,true})
            check(ReleaseUpdate.Parse(JsonSerializer.SerializeToElement(new{tag_name="v1.5.0-beta.1",draft=false,prerelease=previewFlag}),"1.4.0+20261230.1")==null,
                "stable updater ignores beta tags with prerelease="+previewFlag);
        check(ReleaseUpdate.ReadChecksum(hex + "  " + package + ".zip", package + ".zip") == hex,
            "update reads the published package checksum");

        string temp = Path.Combine(Path.GetTempPath(), "cage-update-" + Guid.NewGuid().ToString("N"));
        string archive = Path.Combine(temp, "package.zip");
        string staged = Path.Combine(temp, "app");
        string installed = Path.Combine(temp, "installed");
        Directory.CreateDirectory(temp);
        try
        {
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                foreach (string file in new[] { "CageUGC.exe", "CageUGC.dll", "CageUGC.deps.json", "CageUGC.runtimeconfig.json" })
                    using (var writer = new StreamWriter(zip.CreateEntry(package + "/" + file).Open())) writer.Write("new");
            }
            ReleaseUpdate.Extract(archive, staged, package, default);
            Directory.CreateDirectory(Path.Combine(installed, "Data"));
            File.WriteAllText(Path.Combine(installed, "Data", "settings.json"), "local");
            File.WriteAllText(Path.Combine(installed, "CageUGC.exe"), "old");
            string backup = Path.Combine(temp, "backup");
            ReleaseUpdate.ReplaceFiles(staged, installed, backup);
            check(File.ReadAllText(Path.Combine(installed, "CageUGC.exe")) == "new" &&
                File.ReadAllText(Path.Combine(backup, "CageUGC.exe")) == "old" &&
                File.ReadAllText(Path.Combine(installed, "Data", "settings.json")) == "local",
                "update replaces and backs up packaged files, preserving data");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update)) zip.CreateEntry(package + "/../unexpected.txt");
            bool rejected = false;
            try { ReleaseUpdate.Extract(archive, Path.Combine(temp, "bad"), package, default); }
            catch (IOException) { rejected = true; }
            check(rejected && !File.Exists(Path.Combine(temp, "unexpected.txt")), "update refuses entries outside the package");
        }
        finally { Directory.Delete(temp, recursive: true); }
    }
}
