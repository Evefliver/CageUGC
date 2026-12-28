using System.Security.Cryptography;
using System.Text.Json;
using static CageUGC.GraphPlan;

namespace CageUGC;

internal sealed class GiaGraph
{
    internal readonly record struct Terminal(int Node,int Kind,int Index);
    internal sealed record Link(Terminal Source,Terminal Destination)
    {
        internal Terminal Parent=>Source.Kind==2?Source:Destination;
        internal Terminal Remote=>Source.Kind==2?Destination:Source;
    }
    internal sealed record Vertex(int Id,int Type,double X,double Y);
    internal sealed record GraphVariable(int Type,bool Exposed,string Fingerprint,GiaWire Value);
    internal readonly string Name,Version,Mode,Sha256;
    internal readonly int Guid;
    internal readonly Dictionary<int,Vertex> Nodes=[];
    internal readonly Dictionary<string,GraphVariable> Variables=new(StringComparer.Ordinal);
    internal readonly Dictionary<Terminal,GiaWire> Ports=[];
    internal readonly List<Link> Edges=[];
    private readonly GiaWire root;
    private readonly byte[] raw;
    internal static GiaGraph Load(Settings settings,string file)
    {
        var path=Workspace.ResolveAsset(settings,file);
        if(!file.EndsWith(".gia",StringComparison.OrdinalIgnoreCase)||new FileInfo(path).Length>16*1024*1024)
            throw Bad("请选择项目内的单图 .gia 文件。");
        return new(File.ReadAllBytes(path));
    }
    internal GiaGraph(byte[] bytes)
    {
        raw=bytes;
        Sha256=Convert.ToHexString(SHA256.HashData(bytes));
        root=GiaWire.Open(bytes);
        var asset=root.Child(1);
        var graph=asset.Child(13).Child(1).Child(1);
        if(root.All(2).Any() || asset.Int(5)!=9 || graph.Child(1).Int(2)!=20000)
            throw Bad("此处仅支持单张服务器实体节点图。");
        Version=root.One(5).Text();
        Name=graph.One(2).Text();
        Guid=graph.Child(1).Int(5);
        if(Version.Length is 0 or >60 || Name.Length is 0 or >160||Guid<=0)throw Bad("图名、版本或编号异常。");
        Mode=root.Optional(4)?.NumberValue() switch {1=>"classic",null=>"overlimit",_=>throw Bad("不支持此模式标记。")};
        foreach(var entry in graph.All(3))
        {
            var node=entry.Message();
            int id=node.One(1).NumberValue(),type=node.Child(2).One(5).NumberValue();
            if(Nodes.Count>=1024||!Nodes.TryAdd(id,new(id,type,node.Position(5),node.Position(6))))throw Bad("节点过多或编号重复。");
            foreach(var port in node.All(4))
            {
                var p=port.Message();
                var local=Pin(id,p.Child(1));
                if(!Ports.TryAdd(local,p)||Ports.Count>32768)throw Bad("端口标识重复或数量超限。");
                foreach(var field in p.All(5))
                {
                    var remote=field.Message();
                    var t=Pin(remote.Int(1),remote.Child(2));
                    if(remote.Optional(3) is { } paired && Pin(t.Node,paired.Message())!=t)
                        throw Bad("端口副本不一致，拒绝写出。");
                    if(Edges.Count>=4096)throw Bad("超过 4096 条边。");
                    Edges.Add((local.Kind,t.Kind) switch
                    {
                        (2,1)=>new(local,t),
                        (3,4)=>new(t,local),
                        _=>throw Bad("连线方向或端口类别不支持。")
                    });
                }
            }
        }
        if(Nodes.Count==0 || Edges.Any(e=>!Nodes.ContainsKey(e.Source.Node)||!Nodes.ContainsKey(e.Destination.Node)))
            throw Bad("缺少节点或存在悬空连线。");
        foreach(var item in graph.All(6))
        {
            var v=item.Message();
            string name=v.One(2).Text();
            var value=v.One(4);
            if(!Variables.TryAdd(name,new(v.One(3).NumberValue(),v.Int(5)!=0,
                Convert.ToHexString(SHA256.HashData(value.Body.Span)),value.Message())))throw Bad("图变量重名。");
        }
    }
    private static Terminal Pin(int node,GiaWire pin)=>new(node,pin.Int(1),pin.Int(2));

    // Preserve all original bytes outside the paths to the new wire fields.
    // No replacement of occupied inputs, no changes to node IDs or constants.
    internal byte[] Add(IEnumerable<Link> additions)
    {
        var pending=additions.GroupBy(x=>x.Parent).ToDictionary(g=>g.Key,g=>g.ToArray());
        if(pending.Count==0)return raw.ToArray();
        foreach(var pair in pending)
        {
            if(!Ports.ContainsKey(pair.Key))throw Bad("草稿缺少要写入的端口，请使用保留全部端口的未接线草稿。");
            foreach(var link in pair.Value)
            {
                if(!Ports.ContainsKey(link.Remote))throw Bad("草稿没有完整的来源或目标端口。");
                if(link.Destination.Kind==3 && (pair.Value.Length>1 || Edges.Any(e=>e.Destination==link.Destination)))
                    throw Bad("拒绝替换已有数据来源。");
            }
        }
        byte[] AddPort(int node,GiaWire.Field field)
        {
            var port=field.Message();
            if(!pending.Remove(Pin(node,port.Child(1)),out var links))return field.Body.ToArray();
            using var result=new MemoryStream();
            result.Write(field.Body.Span);
            foreach(var link in links)
            {
                var t=link.Remote;
                byte[] address=t.Index==0?GiaWire.Scalar(1,t.Kind):[..GiaWire.Scalar(1,t.Kind),..GiaWire.Scalar(2,t.Index)];
                byte[] payload=[..GiaWire.Scalar(1,t.Node),..GiaWire.Block(2,address),..GiaWire.Block(3,address)];
                result.Write(GiaWire.Block(5,payload));
            }
            return result.ToArray();
        }
        byte[] AddNode(GiaWire.Field field)
        {
            var v=field.Message();
            return v.Map(4,p=>AddPort(v.Int(1),p));
        }
        var body=root.Map(1,asset=>asset.Message().Map(13,graph=>graph.Message().Map(1,
            value=>value.Message().Map(1,model=>model.Message().Map(3,AddNode)))));
        if(pending.Count!=0)throw Bad("有待接端口尚未找到。");
        return GiaWire.Wrap(body);
    }
    internal object Summary()=>new{ Name,Guid,Version,Mode,Sha256,nodeCount=Nodes.Count,edgeCount=Edges.Count,variableCount=Variables.Count,
        flow=Edges.Count(e=>e.Source.Kind==2),data=Edges.Count(e=>e.Source.Kind==4)};
}
