using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CageUGC;

// Compatible with BetterUGC's qx-graph-wire-plan v1. Port order is significant:
// GIA indexes the flow and data subsets separately on each side of a node.
internal sealed record GraphPlan(string Name,GraphPlan.Card[] Nodes,GraphPlan.Connection[] Wires,
    GraphPlan.Variable[] Variables,string Sha256)
{
    internal sealed record Pin(string Name,string Type,int Kind,int Index,int Order);
    internal sealed record Card(string Id,string Title,double X,double Y,Pin[] Inputs,Pin[] Outputs,
        Dictionary<string,JsonElement> Constants,int? TypeId)
    {
        internal Pin Input(string name)=>Inputs.SingleOrDefault(p=>p.Name==name)??throw Bad($"输入不存在 {Id}.{name}");
        internal Pin Output(string name)=>Outputs.SingleOrDefault(p=>p.Name==name)??throw Bad($"输出不存在 {Id}.{name}");
    }
    internal sealed record Connection(int Index,string FromId,string FromPin,string ToId,string ToPin,string Type)
    {
        public string Label=>$"{FromId}.{FromPin} → {ToId}.{ToPin}";
    }
    internal sealed record Variable(string Name,string Type,JsonElement Value,bool Exposed);
    internal static CageException Bad(string message)=>new("CG358",message);
    internal Card Get(string id)=>Nodes.SingleOrDefault(n=>n.Id==id)??throw Bad($"方案不存在节点 {id}");
    internal static string Text(JsonElement value,string key,int max=128)
    {
        string s=Mcp.Str(value,key)??"";
        if(string.IsNullOrWhiteSpace(s)||s.Length>max||s.Any(char.IsControl))throw Bad($"请检查字段 {key}。");
        return s;
    }
    internal static GraphPlan Open(Settings settings,JsonElement args)
    {
        if(args.TryGetProperty("plan",out var spec))
        {
            if(args.TryGetProperty("planFile",out _))throw Bad("plan、planFile 只能指定一个。");
            return Parse(Encoding.UTF8.GetBytes(spec.GetRawText()));
        }
        var path=Workspace.ResolveAsset(settings,Text(args,"planFile",420));
        if(!Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase) || new FileInfo(path).Length>4_194_304)
            throw Bad("请使用项目内小于 4 MiB 的方案 JSON。");
        return Parse(File.ReadAllBytes(path));
    }
    internal static GraphPlan Parse(byte[] bytes)
    {
        static JsonElement ArrayOf(JsonElement obj,string key,int limit)
        {
            if(!obj.TryGetProperty(key,out var a)||a.ValueKind!=JsonValueKind.Array || a.GetArrayLength()>limit)
                throw Bad($"{key} 应为不超过 {limit} 项的数组。");
            return a;
        }
        static Pin[] ReadPins(JsonElement obj,string key,bool input)
        {
            if(!obj.TryGetProperty(key,out var pins)||pins.ValueKind!=JsonValueKind.Object)throw Bad("缺少端口定义。");
            int flow=0,data=0;
            var list=new List<Pin>();
            foreach(var pair in pins.EnumerateObject())
            {
                string name=pair.Name;
                if(string.IsNullOrWhiteSpace(name)||name.Length>100||list.Any(p=>p.Name==name)||list.Count>=128)
                    throw Bad("端口名缺失、重名或数量超过限制。");
                string type=Text(pins,name,60);
                if(type is "泛型" or "未定" or "任意" || type.StartsWith("泛型",StringComparison.Ordinal))
                    throw Bad($"需要具体端口类型 {name}。");
                bool exec=type=="流程";
                list.Add(new(name,type,exec?(input?1:2):(input?3:4),exec?flow++:data++,list.Count+1));
            }
            return [..list];
        }
        using var doc=JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)?3:0),
            new JsonDocumentOptions{MaxDepth=32});
        var envelope=doc.RootElement;
        if(envelope.ValueKind!=JsonValueKind.Object || Mcp.Str(envelope,"format")!="qx-graph-wire-plan"||
            Mcp.Num(envelope,"version")!=1||!envelope.TryGetProperty("plan",out var plan)||plan.ValueKind!=JsonValueKind.Object)
            throw Bad("需要 qx-graph-wire-plan 第 1 版，不能直接使用未展开端口的请求。");
        string name=Text(plan,"name");
        var cards=new Dictionary<string,Card>(StringComparer.Ordinal);
        foreach(var n in ArrayOf(plan,"nodes",1024).EnumerateArray())
        {
            string id=Text(n,"id"),title=Text(n,"title");
            var at=Mcp.DoubleArray(n,"at");
            if(at is not {Length:2} || at.Any(p=>!double.IsFinite(p)||Math.Abs(p)>1000000))
                throw Bad($"节点 {id} 需要两个有效坐标。");
            var input=ReadPins(n,"inputs",true);
            var output=ReadPins(n,"outputs",false);
            var constants=new Dictionary<string,JsonElement>();
            if(n.TryGetProperty("constants",out var c))
            {
                if(c.ValueKind!=JsonValueKind.Object)throw Bad("constants 应为按输入名指定的对象。");
                foreach(var item in c.EnumerateObject())
                {
                    if(!input.Any(p=>p.Name==item.Name&&p.Kind==3)||!constants.TryAdd(item.Name,item.Value.Clone()))
                        throw Bad($"常量没有对应的数据输入 {id}.{item.Name}");
                }
            }
            if(!cards.TryAdd(id,new(id,title,at[0],at[1],input,output,constants,Mcp.Num(n,"typeId"))))
                throw Bad($"节点标识重复 {id}。");
        }
        if(cards.Count==0)throw Bad("方案没有节点。");
        var wires=new List<Connection>();
        var targets=new HashSet<(string,string)>();
        var seen=new HashSet<(string,string,string,string)>();
        foreach(var w in ArrayOf(plan,"wires",4096).EnumerateArray())
        {
            string from=Text(w,"fromId"),to=Text(w,"toId"),source=Text(w,"fromPin"),dest=Text(w,"toPin"),type=Text(w,"type",60);
            if(!cards.TryGetValue(from,out var a)||!cards.TryGetValue(to,out var b)||a==b)throw Bad($"节点引用无效 {from} → {to}");
            if(a.Output(source).Type!=type || b.Input(dest).Type!=type)throw Bad($"端口类型不一致 {from}.{source} → {to}.{dest}");
            if(!seen.Add((from,source,to,dest)))throw Bad("方案包含重复连线。");
            if(type!="流程" && (!targets.Add((to,dest))||b.Constants.ContainsKey(dest)))
                throw Bad($"数据输入存在多个来源 {to}.{dest}");
            wires.Add(new(wires.Count,from,source,to,dest,type));
        }
        var variables=new List<Variable>();
        if(plan.TryGetProperty("variables",out _))
        foreach(var item in ArrayOf(plan,"variables",1024).EnumerateArray())
        {
            string key=Text(item,"name");
            if(variables.Any(v=>v.Name==key))throw Bad("变量重名。");
            variables.Add(new(key,Text(item,"type"),item.TryGetProperty("default",out var v)?v.Clone():default,Mcp.Flag(item,"exposed")??false));
        }
        return new(name,[..cards.Values],[..wires],[..variables],Convert.ToHexString(SHA256.HashData(bytes)));
    }

    internal object Review()=>new {Name,Sha256,nodeCount=Nodes.Length,edgeCount=Wires.Length,variables=Variables.Select(v=>new{v.Name,v.Type,v.Exposed}),
        flow=Wires.Count(w=>w.Type=="流程"),data=Wires.Count(w=>w.Type!="流程"),
        nodes=Nodes.Select(n=>new{n.Id,n.Title,n.X,n.Y,inputs=n.Inputs.Length,outputs=n.Outputs.Length}),wires=Wires};
}
