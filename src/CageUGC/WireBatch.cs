using System.Drawing;
using System.Text.Json;
using static CageUGC.NodeCanvas;
using static CageUGC.GraphPlan;

namespace CageUGC;

// Keep the original header locations, not the current display indices or
// right edge. A card can grow when an input begins displaying its source.
internal static class WireBatch
{
    internal sealed record End(Rectangle Header,string Side,int Ordinal,int Count,string? Title,string? Name)
    {
        internal (Node Card,Port Pin) Locate(Layout layout)
        {
            var nodes=layout.Nodes.Where(n=>Math.Abs(n.Header.X-Header.X)<=4 && Math.Abs(n.Header.Y-Header.Y)<=4 &&
                Math.Abs(n.Header.Height-Header.Height)<=3).ToArray();
            if(nodes.Length!=1)throw Bad("连线目标已移动或不再完整可见。");
            var ports=nodes[0].Ports.Where(p=>p.Side==Side).OrderBy(p=>p.Y).ToArray();
            if(ports.Length!=Count || Ordinal<1 || Ordinal>ports.Length)throw Bad("端口数量或顺序不匹配。");
            return(nodes[0],ports[Ordinal-1]);
        }
    }
    internal sealed record Edge(int Index,string Label,End A,End B,string? Type);
    internal sealed record Status(int Index,string Label,string State,double CurveScore,bool InputFilled,
        bool OutputFilled,bool LabelMatched,string From,string To,double[] Start,double[] End);
    internal static int[] Selection(JsonElement args,int count)
    {
        if(!args.TryGetProperty("only",out var a))
        {
            if(count is <1 or >48)throw Bad("每个视口一次选择 1–48 条连接，用 only 分批。");
            return Enumerable.Range(0,count).ToArray();
        }
        if(a.ValueKind!=JsonValueKind.Array||a.GetArrayLength() is <1 or >48 ||
            a.EnumerateArray().Any(n=>n.ValueKind!=JsonValueKind.Number||!n.TryGetInt32(out int x)||x<0||x>=count))
            throw Bad("only 需要 1–48 个从 0 开始的有效连线序号。");
        var list=a.EnumerateArray().Select(v=>v.GetInt32()).ToArray();
        if(list.Length!=list.Distinct().Count())throw Bad("连线序号不能重复。");
        return list;
    }

    internal static Edge[] Prepare(Layout layout,GraphPlan? plan,JsonElement args)
    {
        var edges=new List<Edge>();
        if(plan==null)
        {
            if(!args.TryGetProperty("wires",out var list) || list.ValueKind!=JsonValueKind.Array || list.GetArrayLength()>256)
                throw Bad("请提供 wires 或 planFile。");
            End Resolve(string key,string side)
            {
                var (node,pin)=layout.Pin(key);
                if(pin.Side!=side)throw Bad("端口方向不符。");
                var ports=node.Ports.Where(p=>p.Side==side).OrderBy(p=>p.Y).ToArray();
                return new(node.Header,side,Array.IndexOf(ports,pin)+1,ports.Length,null,null);
            }
            foreach(int i in Selection(args,list.GetArrayLength()))
            {
                var item=list[i];
                string a=Text(item,"from"),b=Text(item,"to");
                edges.Add(new(i,a+" → "+b,Resolve(a,"out"),Resolve(b,"in"),null));
            }
        }
        else
        {
            if(args.TryGetProperty("wires",out _))throw Bad("命名方案与临时 wires 不可混用。");
            var binding=args.TryGetProperty("bindings",out var bound)?bound:default;
            if(binding.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))throw Bad("bindings 请按方案节点 ID 指定可见节点。");
            var positions=new Dictionary<string,Node>();
            if(args.TryGetProperty("anchor",out var origin))
            {
                var source=plan.Get(Text(origin,"id"));
                var at=layout.Get(Text(origin,"node"));
                double scale=Mcp.Dbl(origin,"scale")??layout.Scale/100d;
                if(!double.IsFinite(scale)||scale<.25 || scale>2.5)throw Bad("画布锚点比例错误。");
                foreach(var c in plan.Nodes)
                {
                    double left=at.Header.X+(c.X-source.X)*scale,top=at.Header.Y+(c.Y-source.Y)*scale;
                    var match=layout.Nodes.Where(n=>Math.Abs(n.Header.X-left)<=6&&Math.Abs(n.Header.Y-top)<=6).ToArray();
                    if(match.Length==1)positions[c.Id]=match[0];
                }
            }
            foreach(var card in plan.Nodes)
            {
                if(Mcp.Str(binding,card.Id) is { } key)positions[card.Id]=layout.Get(key);
            }
            if(positions.Values.Distinct().Count()!=positions.Count)throw Bad("不同方案节点被绑定到同一张卡片。");
            End Resolve(string id,string name,bool input)
            {
                var card=plan.Get(id);
                if(!positions.TryGetValue(id,out var node))throw Bad($"节点 {id} 尚未定位，请提供 bindings 或锚点，必要时先平移。");
                string side=input?"in":"out";
                var pin=input?card.Input(name):card.Output(name);
                int count=input?card.Inputs.Length:card.Outputs.Length;
                if(node.Ports.Count(p=>p.Side==side)!=count)throw Bad($"节点 {id} 的可见端口数与方案不符。");
                return new(node.Header,side,pin.Order,count,card.Title,name);
            }
            foreach(int i in Selection(args,plan.Wires.Length))
            {
                var w=plan.Wires[i];
                edges.Add(new(i,w.Label,Resolve(w.FromId,w.FromPin,false),Resolve(w.ToId,w.ToPin,true),w.Type));
            }
        }
        if(edges.Select(e=>(e.B.Header,e.B.Ordinal)).Distinct().Count()!=edges.Count)
            throw Bad("同一批不能向同一输入重复拖线。");
        foreach(var link in edges)
        {
            var (a,_)=link.A.Locate(layout);var (b,_)=link.B.Locate(layout);
            if(b.Header.Left<=a.Header.Right+5)throw Bad($"请先排开卡片并让输出在左、输入在右。{link.Label}");
        }
        return edges.ToArray();
    }

    internal static async Task<Status> Inspect(Bitmap image,Layout layout,Edge edge,CancellationToken stop)
    {
        var (src,output)=edge.A.Locate(layout);
        var (dst,input)=edge.B.Locate(layout);
        double curve=WireScore(image,src,output,dst,input);
        bool sourceText=false;
        if(input.Filled && edge.Type is not (null or "流程") && edge.A.Title is { } title)
        {
            int h=dst.Header.Height;
            var label=Rectangle.Intersect(dst.Bounds,new(input.X-(int)(.38*h),input.Y+(int)(.41*h),
                dst.Header.Width-h,(int)(.8*h)));
            if(label.Width>20 && label.Height>=8)
            {
                var region=new FrameRegion(label.X/(double)layout.Width,label.Y/(double)layout.Height,
                    label.Width/(double)layout.Width,label.Height/(double)layout.Height);
                var rows=await VisualText.Detect(image,region,"zh-CN",stop,2);
                string seen=string.Concat(rows.Select(r=>r.Key));
                sourceText=seen.Contains(title,StringComparison.Ordinal) && seen.Contains(edge.A.Name!,StringComparison.Ordinal);
            }
        }
        bool paired=input.Filled && output.Filled && (curve>.55 || sourceText && curve>.25);
        string state=WireObscured(layout,src,output,dst,input)?"obscured":
            paired?"connected":input.Filled?"occupied":curve>.83?"obscured":"pending";
        return new(edge.Index,edge.Label,state,curve,input.Filled,output.Filled,sourceText,output.Id,input.Id,
            layout.Point(output.X,output.Y),layout.Point(input.X,input.Y));
    }
}
