using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static CageUGC.GraphPlan;

namespace CageUGC;

// File-only operations. Never open a level, call an editor service or modify
// the reference package. Only a separately confirmed candidate gets written.
internal static class GraphFiles
{
    internal static bool IsLocal(JsonElement args) => Mcp.Str(args,"action")=="graph" &&
        Mcp.Str(args,"operation") is "review" or "readback" or "patch";
    internal static string Approval(GraphPlan plan,GiaGraph reference)=>Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(plan.Sha256+"|"+reference.Sha256)));

    internal static ToolResult Execute(Settings settings,JsonElement args,bool allowed,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        string op=Text(args,"operation");
        if(op=="readback"&&!args.TryGetProperty("plan",out _)&&!args.TryGetProperty("planFile",out _))
        {
            var graph=GiaGraph.Load(settings,Text(args,"file",420));
            return ToolResult.From(new{ok=true,graph=graph.Summary(),nodes=graph.Nodes.Values,edges=graph.Edges,
                variables=graph.Variables.Select(k=>new{name=k.Key,k.Value.Type,k.Value.Exposed}),verifiedPlan=false});
        }
        var plan=GraphPlan.Open(settings,args);
        if(op=="review"&&!args.TryGetProperty("reference",out _))return ToolResult.From(new{ok=true,plan=plan.Review()});
        var baseline=GiaGraph.Load(settings,Text(args,"reference",420));
        if(op=="review")
        {
            var pending=GraphReadback.Compare(plan,baseline,baseline);
            return ToolResult.From(new{ok=true,plan=plan.Review(),reference=baseline.Summary(),
                pending,approval=Approval(plan,baseline),notice="补线需传回 approval、output，新文件不会覆盖原稿。"});
        }
        if(op=="readback")
        {
            var actual=GiaGraph.Load(settings,Text(args,"file",420));
            var report=GraphReadback.Compare(plan,baseline,actual,Mcp.Num(args,"readbackGuid"),Mcp.Str(args,"readbackName"));
            return ToolResult.From(new{ok=report.Passed,verifiedPlan=report.Passed,reference=baseline.Summary(),
                actual=actual.Summary(),report,planSha256=plan.Sha256});
        }
        if(op!="patch")throw Bad("未知文件操作。");
        Flows.RequireInput(allowed);
        if(Mcp.Str(args,"approval")!=Approval(plan,baseline))throw Bad("请先 review 并确认这份方案和草稿。");
        return Write(settings,plan,baseline,Text(args,"output"),stop);
    }

    internal static ToolResult Write(Settings settings,GraphPlan plan,GiaGraph baseline,string output,CancellationToken stop)
    {
        if(Path.GetFileName(output)!=output||output.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           !output.EndsWith(".gia",StringComparison.OrdinalIgnoreCase)||output.Length is <5 or >128 ||
           output.Trim()!=output||string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(output)))
            throw Bad("output 只填项目目录内要新建的 .gia 文件名。");
        var patch=GraphReadback.Patch(plan,baseline);
        if(patch.Added==0)return ToolResult.From(new{ok=true,alreadyConnected=true,patch.Added,written=false,patch.Check});
        string path=Path.Combine(Workspace.Projects(settings),output);
        stop.ThrowIfCancellationRequested();
        DesktopProtection.Recheck.Value?.Invoke();
        try
        {
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                file.Write(patch.Bytes);
                file.Flush(true);
            }
        }
        catch(IOException ex)when(File.Exists(path)){throw new CageException("CG358","无法创建候选，目标已存在或写入中断。请检查文件，不覆盖。",ex);}
        var graph=GiaGraph.Load(settings,output);
        if(graph.Sha256!=Convert.ToHexString(SHA256.HashData(patch.Bytes)))throw Bad("落盘内容发生变化，请检查候选。");
        var check=GraphReadback.Compare(plan,baseline,graph);
        return ToolResult.From(new{ok=check.Passed,output,written=true,patch.Added,graph=graph.Summary(),check,
            planSha256=plan.Sha256,sourceSha256=baseline.Sha256,officialImportVerified=false});
    }
}
