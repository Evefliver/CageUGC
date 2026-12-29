using System.Runtime.InteropServices;

namespace CageUGC;

internal static class AppPaths
{
    private static readonly string Runtime = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    private static readonly bool Portable = Path.GetFileName(Runtime).Equals("Runtime", StringComparison.OrdinalIgnoreCase)
        && File.Exists(Path.Combine(Runtime,"..","CageUGC.exe"));
    internal static readonly string Root = Portable ? Path.GetDirectoryName(Runtime)! + Path.DirectorySeparatorChar : AppContext.BaseDirectory;
    internal static readonly string Modules = Path.Combine(Root,"Modules");
    internal static string Resources => Portable ? Path.Combine(Root,"Resources") : Root;
    internal static string Mcp => Path.Combine(Root,Portable ? "CageUGC.Mcp.exe" : "CageUGC.exe");
    internal static string Ocr => Path.Combine(Portable ? Path.Combine(Modules,"Vision") : Root,"CageUGC.Ocr.exe");
    internal static string Voice => Path.Combine(Portable ? Path.Combine(Modules,"Speech") : Root,"CageUGC.Voice.exe");
    internal static string Capture => Portable ? Path.Combine(Modules,"Capture","CageUGC.Capture.dll") : Path.Combine(Root,"QxWindowCapture.dll");
    internal static string Compute => Path.Combine(Portable ? Path.Combine(Modules,"Compute") : Root,"CageUGC.Compute.dll");

    internal static void BindNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(AppPaths).Assembly,(name,_,_)=>name switch
        {
            "QxWindowCapture.dll" => NativeLibrary.Load(Capture),
            "CageUGC.Compute.dll" => NativeLibrary.Load(Compute),
            _ => IntPtr.Zero
        });
    }
}
