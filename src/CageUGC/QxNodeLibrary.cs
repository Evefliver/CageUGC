using System.Drawing;
using static CageUGC.QxScene;

namespace CageUGC;

internal sealed partial class QxCommand
{
    private async Task ClearHover(QxScene source)
    {
        await Task.Delay(105,stop);
        DesktopProtection.Recheck.Value?.Invoke();
        if(!DesktopTools.SameForeground(window,(uint)pid) || WindowCapture.VisibleArea(window)!=source.Raw.Area)
            throw Invalid("操作后画布或焦点已更换，请检查实际结果。");
        var point=WindowCapture.MapPoint(source.Raw.Area,.50,.022);
        await DesktopTools.FlowInput(window,"move",null,point.X,point.Y,null,stop,source.Raw.Area);
        await Task.Delay(180,stop);
    }

    private async Task<ToolResult> AddGraphNode(QxScene before,NodeCanvas.Layout layout,FrameRegion? zone)
    {
        string name=Required(args,"target");
        if(name.Length>64)throw Invalid("节点库名称最长 64 字。");
        var xy=Pair(args,"point");
        int x=(int)Math.Round(xy[0]*layout.Width),y=(int)Math.Round(xy[1]*layout.Height);
        var canvas=(zone??new FrameRegion(.01,.125,.98,.73)).Map(layout.Width,layout.Height);
        if(!canvas.Contains(x,y) || layout.Nodes.Any(n=>Rectangle.Inflate(n.Bounds,8,8).Contains(x,y)))
            throw Invalid("新增节点需要画布空白位置，避开标题、端口和工具栏。");
        if(layout.Nodes.Length==0)
        {
            var items=await before.Text(new(.15,.84,.7,.155),stop);
            if(!items.Any(t=>t.Key.EndsWith('%')&&t.Key.Any(char.IsDigit)))
                throw Invalid("未确认节点画布和缩放栏，未打开节点库。");
        }
        await Send(before,new{action="longpress",button="right",point=xy,durationMs=65},"打开节点库");
        var deadline=time.ElapsedMilliseconds+3000;
        (string Window,uint Pid,string Process) popup;
        do
        {
            await Task.Delay(105,stop);
            popup=DesktopTools.ForegroundTarget();
        }while(popup.Window==window && time.ElapsedMilliseconds<deadline);
        if(popup.Window==window || popup.Pid!=pid || popup.Process!="BeyondEditor")
            throw Invalid("未观察到同进程节点库，不向其他窗口输入。");
        var library=new QxCommand(popup.Window,pid,args,settings,allowed,stop);
        using(var scene=await library.Scene())
        {
            var size=scene.Raw.Area.Size;
            if(scene.Raw.Title!="" || size.Width is <260 or >940 || size.Height/(double)size.Width is <.9 or >1.9)
                throw Invalid("节点库外观或尺寸不符。");
            var caption=await scene.Text(new(.045,.03,.53,.09),stop);
            if(!caption.Any(row=>row.Key=="节点库"))throw Invalid("未核实节点库标题，已停止。");
            await library.Click(scene,new Target("搜索节点",[.39,.168],"library"));
            await library.Send(scene,new {action="text",value=name},"输入节点名");
        }
        bool picked=false;
        long until=time.ElapsedMilliseconds+4000;
        Target? match=null;
        do
        {
            await Task.Delay(235,stop);
            using var scene=await library.Scene();
            var rows=await scene.Text(new(.13,.235,.735,.67),stop);
            var candidate=ResolveText(rows,name,null,null);
            if(candidate!=null && match!=null && Math.Abs(candidate.Point[1]-match.Point[1])<.006)
            {
                // This popup closes on mouse-down. Dispatch a single verified
                // click so a normal handoff is not mistaken for a lost hold.
                var at=WindowCapture.MapPoint(scene.Raw.Area,candidate.Point[0],candidate.Point[1]);
                DesktopProtection.Recheck.Value?.Invoke();
                if(!DesktopTools.SameForeground(popup.Window,(uint)pid))throw Invalid("节点库已关闭。");
                await DesktopTools.FlowInput(popup.Window,"click",null,at.X,at.Y,null,stop,scene.Raw.Area);
                picked=true;
                log.Add(new{action="chooseNode",name,ms=time.ElapsedMilliseconds});
                break;
            }
            match=candidate;
        }while(time.ElapsedMilliseconds<until);
        if(!picked) throw Invalid("未定位到稳定且唯一的同名节点，已保留搜索结果。");
        await Task.Delay(280,stop);
        await ClearHover(before);
        using var screen=await Scene();
        var next=NodeCanvas.Read(screen.Raw.Image,zone);
        var created=next.Nodes.Where(n=>At(layout,n.Header)==null).ToArray();
        bool changed=created.Length==1 && next.Nodes.Length==layout.Nodes.Length+1;
        string? actual=null;
        if(changed)
        {
            var rect=created[0].Header;
            var title=new FrameRegion((rect.Left+rect.Height*.79)/next.Width,(rect.Top+rect.Height*.08)/next.Height,
                (rect.Width-.86*rect.Height)/next.Width,.86*rect.Height/next.Height);
            var lines=await screen.Text(title,stop,2);
            actual=string.Concat(lines.Select(r=>r.Key));
        }
        bool verified=changed && actual!=null && ArchiveGrid.Same(name,actual);
        return Report(verified,new{next.Revision,requested=name,actual,node=changed?created[0].Id:null,
            verifiedVisible=verified,verifiedExport=false,
            message=verified?"已核实新增节点标题。":"已选择节点，结果尚未确认。请刷新图，避免重复添加。"});
    }
}
