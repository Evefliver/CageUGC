using System.Text.Json;

namespace CageUGC;

// Version-specific offline notes. Never show a newer upstream release as if
// it were already installed. No web request or remote markup in this view.
internal static class ReleaseBulletin
{
    internal sealed record Item(string Title,string Text);
    internal sealed record Bulletin(string Version, Item[] Items);
    private static string Receipt=>Path.Combine(Store.Root,"announcement.json");
    private static readonly Lazy<Bulletin> Cached=new(Load);
    internal static Bulletin Current=>Cached.Value;

    private static Bulletin Load()
    {
        string version=Program.Version.Split('+')[0];
        using var input=typeof(ReleaseBulletin).Assembly.GetManifestResourceStream("CageUGC.ReleaseNotes.json");
        if(input!=null&&JsonSerializer.Deserialize<Bulletin>(input,Store.Wire) is {Items.Length:>0} notes&&notes.Version==version)
            return notes;
        return new(version,[new("当前版本","此构建没有随附更新说明。")]);
    }
    private sealed record ReceiptState(string Version,bool Read=true);
    private static ReceiptState? Last()
    {
        try
        {
            return File.Exists(Receipt)&&new FileInfo(Receipt).Length<=1024?
                JsonSerializer.Deserialize<ReceiptState>(File.ReadAllBytes(Receipt),Store.Wire):null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    internal static bool Unread=>Last() is not {Read:true} r||r.Version!=Current.Version;
    internal static bool NeedsPopup(bool existing)
    {
        // Older installations have a usage acknowledgement but no bulletin file.
        // Clean installs already show the usage notice. Leave only a dot there.
        if(Last() is { } last)return last.Version!=Current.Version;
        if(existing)return true;
        Save(false);
        return false;
    }
    internal static void MarkRead()=>Save(true);
    private static void Save(bool read)
    {
        try{AtomicJson.Write(Receipt,new ReceiptState(Current.Version,read));}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){Store.Log("warning","CG850","未能保存公告状态。");}
    }
}
