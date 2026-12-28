using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using static CageUGC.QxScene;
using static CageUGC.NodeCanvas;

namespace CageUGC;

internal sealed partial class QxCommand
{
    internal static async Task<string> NodeTitle(Bitmap image,Node node,CancellationToken stop)
    {
        var r=node.Header;
        var box=Rectangle.FromLTRB(r.Left+(int)(r.Height*.82),r.Top+(int)(r.Height*.12),
            r.Right-Math.Max(1,r.Height/15),r.Bottom-(int)(r.Height*.11));
        if(LocalOcr.Available)
        {
            try
            {
                var word=await LocalOcr.Line(image,box,stop);
                if(word.Confidence>.82 && word.Text.Length>0)return OcrTargets.Normalize(word.Text);
            }
            catch(CageException error) when(error.Code=="CG307"){}
        }
        var focus=new FrameRegion(box.X/(double)image.Width,box.Y/(double)image.Height,box.Width/(double)image.Width,box.Height/(double)image.Height);
        return string.Concat((await VisualText.Detect(image,focus,"zh-CN",stop,3)).Select(r=>r.Key));
    }

    private async Task CheckGraphName(QxScene scene,GraphPlan plan)
    {
        var tab=FrameRegion.Parse(args,"tab");
        if(tab==null)throw Invalid("命名方案须用 tab 框出当前激活的图名。");
        var r=tab.Value.Map(scene.Raw.Image.Width,scene.Raw.Image.Height);
        if(r.Height<8||r.Top>scene.Raw.Image.Height*.22 || r.Width>scene.Raw.Image.Width*.68)
            throw Invalid("请只圈定顶部激活的图名。");
        var rows=await scene.Text(tab.Value,stop,2);
        if(!rows.Any(row=>ArchiveGrid.Same(row.Text.TrimEnd('×','✕'),plan.Name)))
            throw Invalid("未核实标签上的图名，已停止。");
    }

    private async Task<ToolResult> Batch(QxScene first,Layout layout,FrameRegion? zone,string op)
    {
        GraphPlan? plan=args.TryGetProperty("planFile",out _)||args.TryGetProperty("plan",out _)?
            GraphPlan.Open(settings,args):null;
        var edges=WireBatch.Prepare(layout,plan,args);
        if(plan!=null)await CheckGraphName(first,plan);
        var statuses=new List<WireBatch.Status>();
        foreach(var endpoint in edges.SelectMany(w=>new[]{w.A,w.B}).DistinctBy(t=>t.Header))
        {
            if(endpoint.Title==null)continue;
            var actual=await NodeTitle(first.Raw.Image,endpoint.Locate(layout).Card,stop);
            if(!ArchiveGrid.Same(actual,endpoint.Title))throw Invalid($"卡片标题复核失败，预期「{endpoint.Title}」，读到「{actual}」。");
        }
        foreach(var edge in edges)statuses.Add(await WireBatch.Inspect(first.Raw.Image,layout,edge,stop));
        var identity=string.Join("|",statuses.Select(w=>$"{w.Index}:{w.From}>{w.To}"));
        var approval=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{pid}/{window}/{layout.Revision}/{plan?.Sha256}/{identity}")));
        var blocked=statuses.Where(s=>s.State is "occupied" or "obscured").ToArray();
        if(op!="batch")
            return Report(op=="batchPlan" || statuses.All(s=>s.State=="connected"),new
            {
                layout.Revision,approval,planSha256=plan?.Sha256,wires=statuses,blocked=blocked.Length,
                skipped=statuses.Count(s=>s.State=="connected"),pending=statuses.Count(s=>s.State=="pending"),
                verifiedExport=false
            });
        if(Mcp.Str(args,"approval")!=approval || Mcp.Str(args,"revision")!=layout.Revision)
            throw Invalid("请先 batchPlan 核对当前视口和端口，再传回当前 revision 和 approval。");
        if(blocked.Length>0)throw Invalid($"存在被占用或遮挡的端口，未执行。{blocked[0].Label}");
        int performed=0,skipped=0;
        string revision=layout.Revision;
        for(int index=0;index<edges.Length;index++)
        {
            var edge=edges[index];
            try
            {
                stop.ThrowIfCancellationRequested();
                if(time.ElapsedMilliseconds>95000)throw Invalid("批次接近超时，请从剩余步骤继续。");
                using var current=await Scene();
                var map=NodeCanvas.Read(current.Raw.Image,zone);
                if(map.Revision!=revision || current.Raw.Area!=first.Raw.Area)
                    throw Invalid("画布或卡片状态发生变化。");
                if(plan!=null)await CheckGraphName(current,plan);
                var item=await WireBatch.Inspect(current.Raw.Image,map,edge,stop);
                if(item.State=="connected")
                {
                    log.Add(new {edge.Index,edge.Label,action="skip",verifiedVisible=true});
                    skipped++;
                    continue;
                }
                if(item.State!="pending")throw Invalid("目标端口不可用。");
                var start=time.ElapsedMilliseconds;
                await Send(current,new {action="drag",point=item.Start,toPoint=item.End,holdMs=64,
                    durationMs=CloneAudio.Number(args,"durationMs",330,170,2200),releaseDelayMs=60},item.Label);
                await ClearHover(current);
                bool verified=false;
                WireBatch.Status? check=null;
                for(int pass=0;pass<3;pass++)
                {
                    if(pass>0)await Task.Delay(175,stop);
                    using var updated=await Scene();
                    var next=NodeCanvas.Read(updated.Raw.Image,zone);
                    if(updated.Raw.Area!=first.Raw.Area || next.Nodes.Length!=map.Nodes.Length ||
                        map.Nodes.Any(n=>At(next,n.Header)==null))throw Invalid("节点数或位置变化，未继续接线。");
                    check=await WireBatch.Inspect(updated.Raw.Image,next,edge,stop);
                    revision=next.Revision;
                    if(check.State=="connected"){verified=true;break;}
                }
                if(!verified)throw Invalid("拖线后未证实目标已接通。不会自动重发。");
                log.Add(new{edge.Index,edge.Label,action="verified",evidence=check,ms=time.ElapsedMilliseconds-start});
                performed++;
            }
            catch(CageException error)
            {
                return Report(false,new{error.Code,error.Message,edge.Index,edge.Label,performed,skipped,verifiedExport=false,
                    remaining=edges.Skip(index).Select(x=>x.Index),recovery="先 inspect 取得当前节点和 revision，再用 remaining 作为 only 重新 batchPlan。"});
            }
        }
        return Report(true,new{revision,performed,skipped,verifiedVisible=true,verifiedExport=false});
    }
}
