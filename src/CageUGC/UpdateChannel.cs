using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CageUGC;

// Ratio is always the fraction of the named phase. When a server does not
// supply a length we show the transferred bytes and an indeterminate bar.
internal sealed record UpdateStep(string Stage,long Done=0,long? Total=null,string Unit="",bool Bytes=false)
{
    public double? Ratio=>Total>0?Math.Clamp((double)Done/Total.Value,0,1):null;
    public string Percent=>Ratio is double x?$"{(int)Math.Floor(x*100)}%":"";
    private static string Size(long value)=>value<1048576?$"{value/1024d:0.#} KiB":$"{value/1048576d:0.0} MiB";
    public string Detail=>Bytes?(Total is >0?$"{Size(Done)} / {Size(Total.Value)}":Size(Done)):
        Total>0?$"{Done} / {Total} {Unit}".TrimEnd():"";
    public string Label=>string.Join("    ",new[]{Stage,Detail,Percent}.Where(x=>x.Length>0));
}

internal sealed class UpdateChannel(string name)
{
    private readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
    private Session? active;
    internal string Name=>name;
    internal bool Busy=>active!=null;
    internal UpdateStep? Latest{get;private set;}
    internal event Action? Changed;
    internal Session Begin(string stage,CancellationToken stop)
    {
        dispatcher.VerifyAccess();
        if(active!=null)throw new InvalidOperationException(name+" 正在更新。");
        active=new Session(this,stop);
        Latest=new(stage);
        Changed?.Invoke();
        return active;
    }
    internal void Cancel()=>active?.Cancel();
    internal sealed class Session : IProgress<UpdateStep>,IDisposable
    {
        private readonly UpdateChannel owner;
        private readonly CancellationTokenSource source;
        internal Session(UpdateChannel owner,CancellationToken stop)
        {
            this.owner=owner;
            source=CancellationTokenSource.CreateLinkedTokenSource(stop);
        }
        internal CancellationToken Token=>source.Token;
        internal void Cancel()
        {
            if(source.IsCancellationRequested)return;
            source.Cancel();
            Report(new("正在取消…"));
        }
        public void Report(UpdateStep value)
        {
            void Apply()
            {
                if(owner.active!=this)return;
                if(source.IsCancellationRequested&&value.Stage!="正在取消…")return;
                owner.Latest=value;
                owner.Changed?.Invoke();
            }
            if(owner.dispatcher.CheckAccess())Apply();
            else if(!owner.dispatcher.HasShutdownStarted)owner.dispatcher.BeginInvoke(Apply,DispatcherPriority.Normal);
        }
        public void Dispose()
        {
            if(owner.active!=this)return;
            owner.active=null;
            source.Dispose();
            owner.Changed?.Invoke();
        }
    }
}

// A compact title-bar display and a full-size view subscribe independently.
// Detached pages unsubscribe so reopening settings does not leak old controls.
internal sealed class UpdateMeter : Grid
{
    private readonly UpdateChannel updates;
    private readonly TextBlock text=new(){TextTrimming=TextTrimming.CharacterEllipsis};
    private readonly ProgressBar bar=new(){Height=5,Minimum=0,Maximum=1,BorderThickness=new(0),Margin=new(0,5,0,0)};
    private readonly bool compact;
    internal UpdateMeter(UpdateChannel updates,bool compact=false,bool allowCancel=true)
    {
        this.updates=updates; this.compact=compact;
        var info=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        text.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
        bar.SetResourceReference(ProgressBar.BackgroundProperty,"Rail");
        bar.SetResourceReference(ProgressBar.ForegroundProperty,"Accent");
        if(compact)
        {
            Width=105;
            Margin=new(0,0,12,0);
            bar.Height=3;text.FontSize=11;
        }
        else
        {
            Margin=new(0,3,0,10);
            text.TextWrapping=TextWrapping.Wrap;
            if(allowCancel)
            {
                ColumnDefinitions.Add(new());
                ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                var cancel=Ui.Style(new Button{Content="取消",VerticalAlignment=VerticalAlignment.Center,
                    Padding=new(10,4,10,4),Margin=new(14,0,0,0)},"Quiet");
                cancel.Click+=(_,_)=>updates.Cancel();
                SetColumn(cancel,1);
                Children.Add(cancel);
            }
        }
        info.Children.Add(text);info.Children.Add(bar);Children.Add(info);
        Loaded+=(_,_)=>{updates.Changed+=Refresh;Refresh();};
        Unloaded+=(_,_)=>updates.Changed-=Refresh;
        Refresh();
    }
    private void Refresh()
    {
        Visibility=updates.Busy?Visibility.Visible:Visibility.Collapsed;
        if(updates.Latest is not { } value)return;
        text.Text=compact?updates.Name+"  "+(value.Percent==""?"处理中":value.Percent):value.Label;
        ToolTip=value.Label;
        bar.IsIndeterminate=updates.Busy&&value.Ratio==null;
        bar.Value=value.Ratio??0;
    }
}
