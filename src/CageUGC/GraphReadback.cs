using System.Text.Json;
using static CageUGC.GiaGraph;
using static CageUGC.GraphPlan;

namespace CageUGC;

internal static class GraphReadback
{
    // Calibrated with both the native four-edge and five-stage exports. Unknown
    // node types may be compared against a reference; authoring requires an ID.
    private static readonly Dictionary<string,int> Types=new(StringComparer.Ordinal)
    {
        ["实体创建时"]=71, ["双分支"]=2, ["打印字符串"]=1, ["获取节点图变量"]=337,
        ["加法运算"]=200, ["数值大于等于"]=233
    };
    internal static string TypeName(int type)=>Types.FirstOrDefault(t=>t.Value==type).Key??"节点类型 "+type;
    internal static Dictionary<string,Vertex> Align(GraphPlan plan,GiaGraph graph,bool writing=false)
    {
        if(graph.Nodes.Count!=plan.Nodes.Length)throw Bad($"节点数量不一致，方案 {plan.Nodes.Length}，文件 {graph.Nodes.Count}。");
        double x0=plan.Nodes.Min(n=>n.X),y0=plan.Nodes.Min(n=>n.Y);
        double x1=graph.Nodes.Values.Min(n=>n.X),y1=graph.Nodes.Values.Min(n=>n.Y);
        var result=new Dictionary<string,Vertex>();
        var used=new HashSet<int>();
        foreach(var node in plan.Nodes)
        {
            int? type=node.TypeId;
            if(Types.TryGetValue(node.Title,out var expected))
            {
                if(type!=null && type!=expected)throw Bad($"节点类型和标题不匹配 {node.Title}");
                type=expected;
            }
            if(writing && type==null)throw Bad($"尚未标定节点 {node.Title}，写出前请提供经核实的 typeId。");
            var matches=graph.Nodes.Values.Where(n=>(type==null || n.Type==type) &&
                Math.Abs(n.X-x1-node.X+x0)<=2 && Math.Abs(n.Y-y1-node.Y+y0)<=2).ToArray();
            if(matches.Length!=1||!used.Add(matches[0].Id))
                throw Bad($"节点 {node.Id} 无法按类型和相对位置唯一匹配。");
            result.Add(node.Id,matches[0]);
        }
        return result;
    }
    private static Link Map(GraphPlan plan,Connection w,Dictionary<string,Vertex> ids)
    {
        var pin=plan.Get(w.FromId).Output(w.FromPin);
        var target=plan.Get(w.ToId).Input(w.ToPin);
        return new(new(ids[w.FromId].Id,pin.Kind,pin.Index),new(ids[w.ToId].Id,target.Kind,target.Index));
    }

    internal sealed record Report(bool Passed,int NodeCount,int EdgeCount,int VariableCount,bool ExactEdges,bool RelativeLayout,
        string[] Missing,string[] Unexpected,string[] Variables,string[] Constants,string[] NodeTypes);
    internal static Report Compare(GraphPlan plan,GiaGraph reference,GiaGraph actual,int? id=null,string? name=null)
    {
        if(reference.Mode!=actual.Mode || reference.Version!=actual.Version)throw Bad("版本或经典/超限模式不一致。");
        if(reference.Name!=plan.Name || actual.Name!=(name??plan.Name) || id!=null && actual.Guid!=id)
            throw Bad("方案名、回读图名或编号不符。转存后可指定 readbackGuid 和 readbackName。");
        var initial=Align(plan,reference);
        var found=Align(plan,actual);
        var ids=found.ToDictionary(item=>item.Value.Id,item=>item.Key);
        var pending=actual.Edges.GroupBy(x=>x).ToDictionary(g=>g.Key,g=>g.Count());
        var missing=new List<string>();
        foreach(var wire in plan.Wires)
        {
            var edge=Map(plan,wire,found);
            if(!pending.TryGetValue(edge,out int count)||count==0)missing.Add(wire.Label);
            else pending[edge]=count-1;
        }
        string Label(Terminal term,bool output)
        {
            string key=ids[term.Node];
            var n=plan.Get(key);
            var pin=(output?n.Outputs:n.Inputs).SingleOrDefault(p=>p.Kind==term.Kind&&p.Index==term.Index);
            return key+"."+(pin?.Name??$"#{term.Kind}/{term.Index}");
        }
        string[] extra=pending.Where(p=>p.Value>0).SelectMany(p=>Enumerable.Repeat(
            Label(p.Key.Source,true)+" → "+Label(p.Key.Destination,false),p.Value)).ToArray();
        var badVariables=reference.Variables.Keys.Union(actual.Variables.Keys).Union(plan.Variables.Select(v=>v.Name)).Where(key=>
        {
            var v=plan.Variables.SingleOrDefault(n=>n.Name==key);
            if(v==null || !reference.Variables.TryGetValue(key,out var original) || !actual.Variables.TryGetValue(key,out var val) ||
               original.Fingerprint!=val.Fingerprint || original.Type!=val.Type || original.Exposed!=val.Exposed ||
               val.Exposed!=v.Exposed)return true;
            int expected=v.Type switch{"整数"=>3,"布尔值"=>4,"浮点数"=>5,"字符串"=>6,_=>0};
            if(expected>0 && val.Type!=expected)return true;
            return v.Value.ValueKind!=JsonValueKind.Undefined && !ConstantMatches(val.Value,v.Value);
        }).ToArray();
        var badConstants=new List<string>();
        var badTypes=new List<string>();
        foreach(var node in plan.Nodes)
        {
            if(found[node.Id].Type!=initial[node.Id].Type)badTypes.Add(node.Id);
            foreach(var (key,value) in node.Constants)
            {
                var pin=node.Input(key);
                bool Ok(GiaGraph graph,Vertex v)=>graph.Ports.TryGetValue(new(v.Id,pin.Kind,pin.Index),out var p) &&
                    p.Optional(3) is {} wrapped && ConstantMatches(wrapped.Message(),value);
                if(!Ok(reference,initial[node.Id])||!Ok(actual,found[node.Id]))badConstants.Add(node.Id+"."+key);
            }
        }
        bool exact=missing.Count+extra.Length==0;
        return new(exact&&badVariables.Length+badConstants.Count+badTypes.Count==0,found.Count,actual.Edges.Count,
            actual.Variables.Count,exact,true,[..missing],extra,badVariables,[..badConstants],[..badTypes]);
    }

    private static bool ConstantMatches(GiaWire body,JsonElement expected)
    {
        if(body.Optional(110) is {} generic)body=generic.Message().Child(2);
        switch(expected.ValueKind)
        {
            case JsonValueKind.String:
                return body.Optional(105) is {} text && (text.Message().Optional(1)?.Text()??"")==expected.GetString();
            case JsonValueKind.True:case JsonValueKind.False:
                return body.Optional(106) is {} b && b.Message().Int(1)==(expected.GetBoolean()?1:0);
            case JsonValueKind.Number:
                if(body.Optional(102) is {} i && expected.TryGetInt64(out var n))
                    return unchecked((long)(i.Message().Optional(1)?.Value??0))==n;
                if(body.Optional(104) is {} f)return Math.Abs(f.Message().Position(1)-expected.GetDouble())<.00001;
                return false;
            default:return false;
        }
    }

    internal static (byte[] Bytes,Report Check,int Added) Patch(GraphPlan plan,GiaGraph input)
    {
        var before=Compare(plan,input,input);
        if(before.Unexpected.Length+before.Constants.Length+before.Variables.Length+before.NodeTypes.Length!=0)
            throw Bad("存在额外连线、变量或常量差异。不会删除旧边或替换原值。");
        var nodes=Align(plan,input,true);
        var wanted=plan.Wires.Select(w=>Map(plan,w,nodes)).Except(input.Edges).ToArray();
        byte[] encoded=input.Add(wanted);
        var check=Compare(plan,input,new GiaGraph(encoded));
        if(!check.Passed)throw Bad("候选文件回读不符，取消写出。");
        return(encoded,check,wanted.Length);
    }
}
