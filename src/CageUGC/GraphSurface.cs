using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace CageUGC;

internal sealed class GraphSurface : FrameworkElement
{
    private const double WidthCard=204,Step=21;
    private readonly Dictionary<string,Rect> positions=new();
    private readonly HashSet<string> missing=[];
    private Point offset,origin;
    private double factor=1;
    private bool fitted=true;
    private GraphPlan? plan;
    private string? selected;
    private static Typeface TextStyle=>new(new FontFamily("Microsoft YaHei UI"),FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
    internal Action<string>? Describe;
    internal GraphSurface()
    {
        ClipToBounds=true;Cursor=Cursors.Hand;Focusable=true;
        MouseLeftButtonDown+=(_,e)=>
        {
            origin=e.GetPosition(this);
            selected=positions.FirstOrDefault(x=>x.Value.Contains(World(origin))).Key;
            CaptureMouse();Focus();
            if(selected!=null&&plan!=null)Explain(plan.Get(selected));
            InvalidateVisual();
        };
        MouseLeftButtonUp+=(_,_)=>ReleaseMouseCapture();
        MouseMove+=(_,e)=>
        {
            if(!IsMouseCaptured||e.LeftButton!=MouseButtonState.Pressed)return;
            var at=e.GetPosition(this);
            offset+=at-origin;origin=at;fitted=false;InvalidateVisual();
        };
        MouseWheel+=(_,e)=>{Zoom(e.Delta>0?1.18:1/1.18,e.GetPosition(this));e.Handled=true;};
        SizeChanged+=(_,_)=>{if(fitted)Fit();};
    }
    internal void Reset(){plan=null;positions.Clear();selected=null;missing.Clear();InvalidateVisual();}
    internal void Show(GraphPlan display,IEnumerable<string>? absent=null)
    {
        plan=display;selected=null;positions.Clear();missing.Clear();
        if(absent!=null)missing.UnionWith(absent);
        foreach(var n in plan.Nodes)
            positions.Add(n.Id,new Rect(n.X,n.Y,WidthCard,46+Step*Math.Max(1,Math.Max(n.Inputs.Length,n.Outputs.Length))));
        Fit();
    }
    private Point World(Point cursor)=>new((cursor.X-offset.X)/factor,(cursor.Y-offset.Y)/factor);
    internal void Fit()
    {
        fitted=true;
        if(positions.Count==0){InvalidateVisual();return;}
        Rect bounds=positions.Values.Aggregate(Rect.Union);
        factor=Math.Clamp(Math.Min((ActualWidth-32)/bounds.Width,(ActualHeight-32)/bounds.Height),.02,1.5);
        offset=new((ActualWidth-bounds.Width*factor)/2-bounds.Left*factor,(ActualHeight-bounds.Height*factor)/2-bounds.Top*factor);
        InvalidateVisual();
    }
    internal void Zoom(double delta,Point? pivot=null)
    {
        var aim=pivot??new Point(ActualWidth/2,ActualHeight/2);
        var target=World(aim);
        factor=Math.Clamp(factor*delta,.02,3.25);
        offset=new(aim.X-target.X*factor,aim.Y-target.Y*factor);fitted=false;InvalidateVisual();
    }
    internal void Locate(string text)
    {
        if(plan==null||text.Length==0){Fit();return;}
        var hit=plan.Nodes.FirstOrDefault(n=>n.Id.Equals(text,StringComparison.OrdinalIgnoreCase))??
            plan.Nodes.FirstOrDefault(n=>n.Title.Contains(text,StringComparison.OrdinalIgnoreCase)||n.Id.Contains(text,StringComparison.OrdinalIgnoreCase));
        if(hit==null){Describe?.Invoke("未找到这个节点");return;}
        selected=hit.Id;
        var rect=positions[hit.Id];
        factor=1;offset=new(ActualWidth/2-rect.Left-rect.Width/2,ActualHeight/2-rect.Top-rect.Height/2);
        fitted=false;Explain(hit);InvalidateVisual();
    }
    private void Explain(GraphPlan.Card n)
    {
        string[] wires=plan!.Wires.Where(w=>w.FromId==n.Id||w.ToId==n.Id).Select(w=>w.Label+"  "+w.Type).ToArray();
        Describe?.Invoke($"{n.Title}   {n.Id}   ·   坐标 {n.X:0.#}, {n.Y:0.#}   ·   输入 {n.Inputs.Length}   输出 {n.Outputs.Length}\n"+
            string.Join("    ",wires.Take(8))+(wires.Length>8?" …":""));
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Ui.Brush("Canvas"),null,new Rect(RenderSize));
        var type=TextStyle;
        var dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Write(string value,Point p,double size,Brush brush,double width,bool right=false)
        {
            if(string.IsNullOrEmpty(value))return;
            var text=new FormattedText(value,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,type,size,brush,dpi)
                {MaxTextWidth=width,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis,TextAlignment=right?TextAlignment.Right:TextAlignment.Left};
            dc.DrawText(text,p);
        }
        if(plan==null)
        {
            Write("打开连线方案或单图 GIA，查看节点与连接。",new(25,28),14,Ui.Brush("Muted"),Math.Max(50,ActualWidth-50));
            return;
        }
        var area=new Rect(World(new(0,0)),World(new(ActualWidth,ActualHeight)));
        var flow=Ui.Brush("Accent");var data=Ui.Brush("Success");var warn=Ui.Brush("Danger");
        var edge=Ui.Brush("Line");var card=Ui.Brush("Surface");var header=Ui.Brush("Tint");
        var ink=Ui.Brush("Ink");var muted=Ui.Brush("Muted");
        dc.PushTransform(new MatrixTransform(factor,0,0,factor,offset.X,offset.Y));
        var byId=plan.Nodes.ToDictionary(n=>n.Id);
        foreach(var wire in plan.Wires)
        {
            var a=positions[wire.FromId];var b=positions[wire.ToId];
            Point from=new(a.Right,a.Top+40+Step*byId[wire.FromId].Output(wire.FromPin).Order-Step);
            Point to=new(b.Left,b.Top+40+Step*byId[wire.ToId].Input(wire.ToPin).Order-Step);
            var reach=Math.Max(30,Math.Min(160,Math.Abs(to.X-from.X)*.53));
            var bounds=new Rect(from,to);bounds.Inflate(reach,5);
            if(!area.IntersectsWith(bounds))continue;
            var path=new StreamGeometry();
            using(var ctx=path.Open())
            {
                ctx.BeginFigure(from,false,false);
                ctx.BezierTo(new(from.X+reach,from.Y),new(to.X-reach,to.Y),to,true,false);
            }
            var pen=new Pen(missing.Contains(wire.Label)?warn:wire.Type=="流程"?flow:data,
                (wire.FromId==selected||wire.ToId==selected?3:1.7)/Math.Min(1,factor+.25));
            if(missing.Contains(wire.Label))pen.DashStyle=DashStyles.Dash;
            dc.DrawGeometry(null,pen,path);
        }
        foreach(var n in plan.Nodes)
        {
            var rect=positions[n.Id];if(!area.IntersectsWith(rect))continue;
            double x=rect.X,y=rect.Y;
            dc.DrawRoundedRectangle(card,null,rect,8,8);
            dc.DrawRoundedRectangle(header,null,new Rect(x,y,rect.Width,27),7,7);
            dc.DrawRoundedRectangle(null,new Pen(selected==n.Id?flow:edge,selected==n.Id?2.6:1.6),rect,8,8);
            if(factor>.15)Write(n.Title,new(x+10,y+4),14,ink,rect.Width-18);
            void Ports(GraphPlan.Pin[] pins,bool right)
            {
                for(int i=0;i<pins.Length;i++)
                {
                    var pin=pins[i]; double at=y+40+i*Step;
                    dc.DrawEllipse(pin.Type=="流程"?flow:data,null,new(right?rect.Right:x,at),4.4,4.4);
                    if(factor>.29)Write(pin.Name,new(right?x+105:x+9,at-8),11.5,muted,90,right);
                }
            }
            Ports(n.Inputs,false);Ports(n.Outputs,true);
            if(factor>.28)Write(n.Id,new(x+9,rect.Bottom-15),10,muted,rect.Width-18);
        }
        dc.Pop();
        Write($"{factor:P0}   ·   滚轮缩放，拖动查看",new(11,Math.Max(2,ActualHeight-24)),11,muted,202);
    }
}
