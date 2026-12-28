using System.Text.Json;
using System.Text.RegularExpressions;

namespace CageUGC;

internal static class TextCondition
{
    private static readonly Regex Counter=new(@"^(.+?)[(:：\[]?([0-9]{1,7})/([0-9]{1,7})[)\]]?$",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);

    internal static void Validate(JsonElement spec)
    {
        string? mode=Mcp.Str(spec,"textMatch");
        if(spec.TryGetProperty("textMatch",out _) && mode is not ("exact" or "contains" or "prefix" or "counter"))
            throw new CageException("CG351","textMatch 支持 exact、contains、prefix 或 counter。");
        foreach(string key in new[]{"atLeast","atMost","total"})
            if(spec.TryGetProperty(key,out _)&&(mode!="counter" || Mcp.Num(spec,key) is not (>=0 and <=9999999)))
                throw new CageException("CG351","计数条件需要 textMatch=counter 和非负整数。");
        if(Mcp.Num(spec,"total")==0||Mcp.Num(spec,"atLeast")>Mcp.Num(spec,"atMost")||Mcp.Num(spec,"atLeast")>Mcp.Num(spec,"total"))
            throw new CageException("CG351","计数范围与目标不符。");
    }
    internal sealed record Hit(string Mode,bool Exact,int? Current=null,int? Total=null);

    internal static Hit? Find(IEnumerable<VisualText.Row> labels,JsonElement spec,string target)
    {
        string mode=Mcp.Str(spec,"textMatch")??"exact";
        string seek=OcrTargets.Normalize(target);
        foreach(var row in labels)
        {
            if(row.Confidence is <.60)continue;
            string key=row.Key;
            const StringComparison comparison=StringComparison.OrdinalIgnoreCase;
            bool exact=key.Equals(seek,comparison);
            if(mode=="counter")
            {
                var m=Counter.Match(key);
                if(!m.Success||!m.Groups[1].Value.Equals(seek,comparison)||
                    !int.TryParse(m.Groups[2].Value,out int value)||!int.TryParse(m.Groups[3].Value,out int total)||
                    total<=0||value>total||value<Mcp.Num(spec,"atLeast")||value>Mcp.Num(spec,"atMost")||
                    Mcp.Num(spec,"total") is { } goal&&total!=goal)continue;
                return new(mode,false,value,total);
            }
            if(exact ||mode=="contains"&&key.Contains(seek,comparison)||mode=="prefix"&&key.StartsWith(seek,comparison))return new(mode,exact);
        }
        return null;
    }
}
