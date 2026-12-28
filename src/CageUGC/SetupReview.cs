using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CageUGC;

// The endpoint can request a decision and poll its own receipt. Only the
// visible local button can accept it. Keep the receipt free of request bodies.
internal sealed class SetupReview(Window owner,CancellationToken lifetime)
{
    private sealed class Receipt(CageActor caller)
    {
        internal readonly string Ticket=Guid.NewGuid().ToString("N");
        internal readonly string Client=caller.Instance,Role=caller.Role,Id=caller.Id;
        internal string State="pending",Note=SetupCoach.Approval;
        internal object Report()=>new{ok=State is not ("failed" or "expired" or "declined"),ticket=Ticket,state=State,
            applied=State=="applied",next=Note};
    }
    private readonly Queue<Receipt> recent=[];
    internal bool Busy=>recent.Any(x=>x.State is "pending" or "running");
    internal object Status(CageActor actor,JsonElement args)
    {
        SetupCoach.Fields(args,"ticket");
        string id=SetupCoach.Need(args,"ticket");
        return recent.SingleOrDefault(x=>x.Ticket==id&&x.Client==actor.Instance&&x.Role==actor.Role&&x.Id==actor.Id)?.Report()
            ??throw SetupCoach.Bad("找不到本连接的确认记录，请核对 ticket。");
    }
    internal object Ask(CageActor actor,string title,string details,string accept,Func<CancellationToken,Task<string>> action)
    {
        owner.Dispatcher.VerifyAccess();
        if(Busy)throw SetupCoach.Bad("已有待确认或处理中的操作，请先核对上一条状态。");
        if(lifetime.IsCancellationRequested||!owner.IsVisible)throw SetupCoach.Bad("请先打开主工作台。");
        if(details.Length>65536)throw SetupCoach.Bad("内容过长，请直接在应用内核对。");
        var revision=TeamOptions.Load().Revision;
        var receipt=new Receipt(actor);
        var dialog=Ui.Dialog(owner,title,590,426);
        var page=Ui.Page(title,"请求来自本机 MCP · "+actor.Id+"    请核对内容后决定。");
        var text=Ui.Report(details);
        text.IsReadOnly=true;
        text.TextWrapping=TextWrapping.Wrap;
        text.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        var actions=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,14,0,0)};
        var reject=Ui.DialogButton("取消",false);
        var approve=Ui.DialogButton(accept,true);
        reject.Margin=new(0,0,10,0);
        reject.Click+=(_,_)=>dialog.Close();
        dialog.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape)dialog.Close();};
        actions.Children.Add(reject);actions.Children.Add(approve);
        DockPanel.SetDock(actions,Dock.Bottom);page.Children.Add(actions);page.Children.Add(text);
        dialog.Content=page;
        var expires=new DispatcherTimer(DispatcherPriority.Normal,owner.Dispatcher){Interval=TimeSpan.FromMinutes(3)};
        expires.Tick+=(_,_)=>{receipt.State="expired";receipt.Note="确认已过期，没有执行。请先核对当前状态。";dialog.Close();};
        dialog.Closed+=(_,_)=>
        {
            expires.Stop();
            if(receipt.State!="pending")return;
            receipt.State="declined";receipt.Note="用户未同意，操作未执行。请尊重当前选择。";
        };
        approve.Click+=async (_,_)=>
        {
            if(receipt.State!="pending")return;
            receipt.State="running";receipt.Note="正在执行已授权的操作，请稍后查询。";
            dialog.Close();
            try
            {
                lifetime.ThrowIfCancellationRequested();
                var team=TeamOptions.Load();
                team.Authenticate(actor);
                if(team.Revision!=revision||DesktopProtection.Paused)
                    throw SetupCoach.Bad("协作配置或暂停状态已变化，请重新核对。");
                receipt.Note=await action(lifetime);
                receipt.State="applied";
            }
            catch(Exception error)
            {
                receipt.State="failed";
                // Component errors can contain provider output. Don't copy it to the client.
                receipt.Note=(error is CageException e?e.Code+" · ":"")+"未确认完成，请检查应用状态再决定是否重试。";
                if(!lifetime.IsCancellationRequested)Ui.Alert(owner,"操作未完成",CageException.From(error).Display,AlertKind.Warning);
            }
        };
        if(owner.WindowState==WindowState.Minimized)owner.WindowState=WindowState.Normal;
        dialog.Show();
        expires.Start();
        recent.Enqueue(receipt);
        while(recent.Count>32)recent.Dequeue();
        return receipt.Report();
    }
}
