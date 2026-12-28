using System.Text.Json;

namespace CageUGC;

internal static partial class ComputerUse
{
    internal static string Scope(JsonElement args) => Mcp.Str(args,"scope") switch
    {
        null or "all"=>"all","controls"=>"controls","focus"=>"focus",
        _=>throw new CageException("CG321","scope 支持 all、controls 或 focus。")
    };

    private static Node[] Select(Snapshot snap,string scope)
    {
        if(scope=="controls")return snap.Nodes.Where(n=>n.Actions.Length>0||n.Focused).ToArray();
        if(scope!="focus")return snap.Nodes;
        var focused=snap.Nodes.FirstOrDefault(n=>n.Focused);
        if(focused==null)return [];
        return snap.Nodes.Where(n=>n==focused || n.Role!="Window" && n.W>0 && n.H>0 &&
            n.X<focused.X+focused.W+180 && n.X+n.W>focused.X-180 && n.Y<focused.Y+focused.H+60 && n.Y+n.H>focused.Y-60)
            .OrderByDescending(n=>n.Focused).ThenBy(n=>Math.Abs(n.Y-focused.Y)+Math.Abs(n.X-focused.X)).Take(20).ToArray();
    }

    private static object View(Snapshot snap,string scope)
    {
        if(scope=="all")return SnapshotView(snap);
        var selected=Select(snap,scope);
        return new {snap.Rev,window=snap.WindowHex,snap.Title,process=snap.ProcessName,snap.Pid,snap.Foreground,
            count=selected.Length,total=snap.Nodes.Length,snap.Truncated,snap.TookMs,scope,elements=selected.Select(NodeView)};
    }

    internal static object Diff(string? window,int? rev,string scope)
    {
        lock(Sync)
        {
            var source=RequireRevision(window,rev);
            var current=CaptureLocked(source.WindowHex);
            return Difference(source,current,scope);
        }
    }

    internal static int Baseline(string window,int? rev)
    {
        lock(Sync)
        {
            if(rev is not null)return checked((int)RequireRevision(window,rev).Rev);
            return checked((int)CaptureLocked(window).Rev);
        }
    }

    private static Snapshot RequireRevision(string? window,int? rev)
    {
        var source=SnapshotByRev(rev)??throw Stale("控件版本已失效，请重新观察");
        if(window!=null && ResolveWindow(window)!=source.Hwnd)throw Stale("前后窗口不同");
        _=GetWindowThreadProcessId(source.Hwnd,out var pid);
        if(source.Pid!=pid || source.Owner!=OperationTiming.Current.Value?.ActorInstance)throw Stale("版本属于其他进程或连接");
        return source;
    }

    private static object Difference(Snapshot a,Snapshot b,string scope)
    {
        if(a.Hwnd!=b.Hwnd || a.Pid!=b.Pid || a.Owner!=b.Owner)throw Stale("窗口或连接已更换");
        var earlier=Select(a,scope).ToList();
        var newer=Select(b,scope).ToList();
        var pairs=new List<(Node Old,Node Now)>();
        void Match(Func<Node,string?> identity)
        {
            static Dictionary<string,Node> Unique(IEnumerable<Node> items,Func<Node,string?> key)=>
                items.GroupBy(key).Where(g=>g.Key!=null && g.Count()==1).ToDictionary(g=>g.Key!,g=>g.Single());
            var oldKeys=Unique(earlier,identity);
            var newKeys=Unique(newer,identity);
            foreach(var (key,old) in oldKeys)
            {
                if(!newKeys.TryGetValue(key,out var now))continue;
                pairs.Add((old,now));
                earlier.Remove(old);
                newer.Remove(now);
            }
        }
        Match(n=>string.IsNullOrEmpty(n.AutomationId)?null:n.Role+"\0"+n.AutomationId);
        Match(n=>string.IsNullOrEmpty(n.Name)?null:n.Role+"\0"+n.Name);
        Match(n=>n.W>0&&n.H>0?$"{n.Role}|{n.X:F0}|{n.Y:F0}|{n.W:F0}|{n.H:F0}":null);
        var updated=new List<object>();
        var remapped=new Dictionary<string,string>();
        foreach(var (old,now) in pairs)
        {
            var left=NodeView(old);
            var right=NodeView(now);
            var fields=left.Keys.Union(right.Keys).Where(k=>k!="ref" &&
                JsonSerializer.Serialize(left.GetValueOrDefault(k))!=JsonSerializer.Serialize(right.GetValueOrDefault(k))).ToArray();
            if(fields.Length!=0)updated.Add(new {from=old.Ref,fields,element=right});
            else if(old.Ref!=now.Ref)remapped.Add(old.Ref,now.Ref);
        }
        return new
        {
            rev=b.Rev,afterRev=a.Rev,window=b.WindowHex,b.Pid,b.Title,b.Foreground,scope,
            changed=a.Title!=b.Title||a.Foreground!=b.Foreground||updated.Count+earlier.Count+newer.Count!=0||remapped.Count>0,
            truncated=a.Truncated||b.Truncated,complete=!a.Truncated&&!b.Truncated&&scope=="all",
            added=newer.Select(NodeView).ToArray(),removed=earlier.Select(n=>n.Ref).ToArray(),updated,remapped,b.TookMs
        };
    }
}
