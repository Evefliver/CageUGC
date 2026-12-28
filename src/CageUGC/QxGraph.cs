using System.Drawing;
using System.Text.Json;
using static CageUGC.QxScene;

namespace CageUGC;

internal sealed partial class QxCommand
{
    private async Task<ToolResult> Graph()
    {
        var op=Mcp.Str(args,"operation")??"inspect";
        using var before=await Scene();
        if (!before.Sandbox || before.Raw.Title!="千星沙箱")throw Invalid("请先在独立千星沙箱中打开节点图。");
        var zone=FrameRegion.Parse(args);
        var layout=NodeCanvas.Read(before.Raw.Image,zone);
        if(op=="inspect")
        {
            var nodes=new List<object>();
            foreach(var n in layout.Nodes)
            {
                string? title=null;
                if (Mcp.Flag(args,"readText")==true && nodes.Count<32)
                {
                    title=await NodeTitle(before.Raw.Image,n,stop);
                }
                nodes.Add(new{n.Id,title,x=n.Header.X,y=n.Header.Y,width=n.Header.Width,height=n.Bounds.Height,
                    header=layout.Point(n.TitleX,n.TitleY),ports=n.Ports.Select(p=>new{p.Id,point=layout.Point(p.X,p.Y),p.Filled,p.Color})});
            }
            return Report(true,new{layout.Revision,layout.Width,layout.Height,estimatedZoom=layout.Scale,nodes,
                notice="只列出完整可见的标题条及候选端口。画布移动后请刷新 revision。"},
                Mcp.Flag(args,"includeImage")==true?VisualText.Encode(before.Raw.Image):null);
        }
        if(op is "batchPlan" or "verifyVisible" or "batch")return await Batch(before,layout,zone,op);
        if(op!="plan" && Required(args,"revision")!=layout.Revision)
            throw Invalid("节点布局或端口状态已变动，旧 revision 不能继续使用。");
        if(op=="add")return await AddGraphNode(before,layout,zone);
        if(layout.Nodes.Length==0)throw Invalid("画布中未定位到完整节点，请调整缩放或视野。");
        if(op=="connect")
        {
            var (a,output)=layout.Pin(Required(args,"from"));
            var (b,input)=layout.Pin(Required(args,"to"));
            if (a==b || output.Side!="out" || input.Side!="in" || input.Filled)
                throw Invalid("连线要求不同节点的输出和空闲输入端口。");
            if (NodeCanvas.WireObscured(layout,a,output,b,input))
                throw Invalid("端口遮挡或目标位于左侧，请先排列节点并预留连线空间。");
            await Send(before,new {action="drag",point=layout.Point(output.X,output.Y),toPoint=layout.Point(input.X,input.Y),
                holdMs=85,durationMs=CloneAudio.Number(args,"durationMs",430,170,2200),releaseDelayMs=85},"节点连线");
            await ClearHover(before);
            using var after=await Scene();
            var updated=NodeCanvas.Read(after.Raw.Image,zone);
            var from=At(updated,a.Header);
            var to=At(updated,b.Header);
            var newOutput=from?.Ports.FirstOrDefault(p=>p.Side=="out" && Math.Abs(output.Y-p.Y)<5);
            var newInput=to?.Ports.FirstOrDefault(p=>p.Side=="in" && Math.Abs(input.Y-p.Y)<5);
            double score=from!=null && to!=null && newOutput!=null && newInput!=null ?
                NodeCanvas.WireScore(after.Raw.Image,from,newOutput,to,newInput) : 0;
            bool visible=newInput?.Filled==true && newOutput?.Filled==true && score>.55 &&
                !NodeCanvas.WireObscured(updated,from!,newOutput,to!,newInput);
            return Report(visible,new{updated.Revision,wireScore=score,verifiedVisible=visible,verifiedExport=false,
                message=visible?"已检测到端口填充及可见连线。":"已拖线，结果未核实。请复查，勿盲目重复连接。"});
        }
        if(op is "arrange" or "plan" or "move")
        {
            NodeCanvas.Move[] moves;
            if(op=="move")
            {
                var n=layout.Get(Required(args,"node"));
                var to=Pair(args,"toPoint");
                var dest=new Rectangle((int)Math.Round(to[0]*layout.Width)-n.Header.Width/2,
                    (int)Math.Round(to[1]*layout.Height)-n.Header.Height/2,n.Bounds.Width,n.Bounds.Height);
                if(!(zone??new FrameRegion(.005,.12,.99,.78)).Map(layout.Width,layout.Height).Contains(dest))throw Invalid("落点超出画布。");
                moves=[new(n.Id,layout.Point(n.TitleX,n.TitleY),to,dest)];
            }
            else
            {
                var ids=Mcp.StringArray(args,"nodes");
                moves=NodeCanvas.Arrange(layout,FrameRegion.Parse(args,"destination")??new(.02,.16,.96,.71),
                    ids.Length>0?ids:layout.Nodes.Select(n=>n.Id).ToArray(), CloneAudio.Number(args,"columns",3,1,12),
                    CloneAudio.Number(args,"gap",24,8,180));
            }
            if(op=="plan")return Report(true,new{layout.Revision,moves});
            var pending=moves.Where(m=>Math.Abs(m.From[0]-m.To[0])*layout.Width>3 ||
                Math.Abs(m.From[1]-m.To[1])*layout.Height>3).ToList();
            var table=layout;
            while(pending.Count>0)
            {
                if(time.ElapsedMilliseconds>70000)throw Invalid("本轮排列达到时间上限，请检查剩余节点。");
                var item=pending.FirstOrDefault(m=>table.Nodes.All(other=>
                    !m.Bounds.IntersectsWith(other.Bounds)||Matches(other.Header,layout.Get(m.Id).Header)));
                if(item==null)throw Invalid("目标位置相互占用，已停止。请选择另一块空白区域。");
                var original=layout.Get(item.Id);
                using var screen=await Scene();
                if(NodeCanvas.Read(screen.Raw.Image,zone).Revision!=table.Revision || At(table,original.Header)==null)
                    throw Invalid("画布发生意外变化，已停止排列。");
                int countBefore=table.Nodes.Length;
                await Send(screen,new{action="drag",point=item.From,toPoint=item.To,holdMs=100,durationMs=400,releaseDelayMs=55},"移动节点 "+item.Id);
                await ClearHover(screen);
                table=await StableGraph(zone);
                if(table.Nodes.Length!=countBefore || At(table,item.Bounds)==null)throw Invalid("节点未出现在预期位置，请复查画布。");
                pending.Remove(item);
            }
            return Report(true,new{table.Revision,verifiedPositions=moves.Length});
        }
        if(op is "pan" or "zoom")
        {
            var from=Pair(args,"point");
            if (op=="pan")
            {
                if(layout.Nodes.Any(n=>n.Bounds.Contains((int)(from[0]*layout.Width),(int)(from[1]*layout.Height))))
                    throw Invalid("平移起点应位于画布空白处。");
                await Send(before,new {action="drag",button="right",point=from,toPoint=Pair(args,"toPoint"),
                    holdMs=100,durationMs=430,releaseDelayMs=80},"平移画布");
            }
            else
            {
                int delta=CloneAudio.Number(args,"delta",120,-960,960);
                if(delta==0)throw Invalid("缩放量不能为零。");
                await Send(before,new {action="scroll",point=from,delta},"缩放画布");
            }
            await ClearHover(before);
            using var screen=await Scene();
            var after=NodeCanvas.Read(screen.Raw.Image,zone);
            bool changed=after.Revision!=layout.Revision && (op=="pan"?PanConfirmed(layout,after,from,Pair(args,"toPoint")):layout.Scale!=after.Scale);
            return Report(changed,new{after.Revision,estimatedZoom=after.Scale,changed});
        }
        throw Invalid("graph 支持 inspect、add、plan、arrange、connect、move、pan 和 zoom。");
    }

    private async Task<NodeCanvas.Layout> StableGraph(FrameRegion? zone)
    {
        long started=time.ElapsedMilliseconds;
        string? prior=null;
        do
        {
            await Task.Delay(110,stop);
            using var frame=await Scene();
            var current=NodeCanvas.Read(frame.Raw.Image,zone);
            if(current.Revision==prior && time.ElapsedMilliseconds-started>=190)return current;
            prior=current.Revision;
        }while(time.ElapsedMilliseconds-started<1550);
        throw Invalid("节点仍在变化，已暂停排列。请重新观察。");
    }

    internal static bool PanConfirmed(NodeCanvas.Layout before,NodeCanvas.Layout after,double[] from,double[] to)
    {
        int dx=(int)Math.Round((to[0]-from[0])*before.Width),dy=(int)Math.Round((to[1]-from[1])*before.Height);
        if(Math.Abs(dx)+Math.Abs(dy)<4 || before.Width!=after.Width || before.Height!=after.Height)return false;
        int seen=0;
        foreach(var node in before.Nodes)
        {
            var header=node.Header;
            header.Offset(dx,dy);
            if(At(after,header) is { } actual && Math.Abs(actual.Header.Width-header.Width)<5)seen++;
        }
        return seen>=Math.Min(2,before.Nodes.Length) && seen>0;
    }

    private static bool Matches(Rectangle a,Rectangle b) => Math.Abs(a.X-b.X)<=5 && Math.Abs(a.Y-b.Y)<=5;
    private static NodeCanvas.Node? At(NodeCanvas.Layout layout, Rectangle position) =>
        layout.Nodes.FirstOrDefault(n=>Matches(n.Header,position));
}
