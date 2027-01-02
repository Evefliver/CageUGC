using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using CageUGC;

internal static class MediaLoadFixture
{
    // Opt-in only. No keyboard, clipboard, desktop captures, microphone or shared application data.
    public static void Run(string output,string viewer){
        Sessions.RequireInteractive();
        if(viewer.Length!=20 || !viewer.All(Uri.IsHexDigit) || !GameGuard.CanBenchmark(GameGuard.ViewerClear(viewer),false))
            throw new InvalidOperationException("主桌面保护未就绪或检测到游戏，拒绝测试。");
        using var fixture=Process.GetCurrentProcess();
        fixture.PriorityClass=ProcessPriorityClass.BelowNormal;
        if(Directory.Exists(output))throw new InvalidOperationException("Choose an unused data directory.");
        Directory.CreateDirectory(output);
        var thread=new Thread(()=>{
            var canvas=new Canvas{ClipToBounds=true,Background=Brushes.MidnightBlue};
            var window=new Window{WindowStartupLocation=WindowStartupLocation.Manual,Left=20,Top=20,
                Width=1152,Height=640,Title="CageUGC 1.5 Frame Benchmark",Content=canvas};
            var solids=new List<TranslateTransform>();
            for(int i=0;i<960;i++){
                var move=new TranslateTransform();solids.Add(move);
                var shape=new Border{Background=new SolidColorBrush(Color.FromArgb(140,(byte)(i%200),(byte)(100+i%154),235)),
                    RenderTransform=move,Width=15+i%95,Height=8+i%43,CornerRadius=new CornerRadius(5)};
                canvas.Children.Add(shape);
            }
            var caption=new TextBlock{Background=Brushes.Black,Foreground=Brushes.White,Padding=new Thickness(9),FontSize=16};
            canvas.Children.Add(caption);
            var clock=new Stopwatch();long prev=0;List<double> frames=[];int index=0;
            window.Loaded+=(_,_)=>{
                File.WriteAllText(Path.Combine(output,"start.json"),JsonSerializer.Serialize(new{pid=Environment.ProcessId,session=Sessions.Current,hwnd=new WindowInteropHelper(window).Handle.ToInt64(),tier=RenderCapability.Tier>>16,width=canvas.ActualWidth,height=canvas.ActualHeight,dpi=VisualTreeHelper.GetDpi(window).DpiScaleX}));
                clock.Start();
            };
            EventHandler tick=(_,_)=>{
                if(!clock.IsRunning)return;
                long now=clock.ElapsedTicks;
                double t=clock.Elapsed.TotalSeconds;
                if(t>2&&prev>0)frames.Add(Stopwatch.GetElapsedTime(prev,now).TotalMilliseconds);
                prev=now;
                for(int i=0;i<solids.Count;i++){
                    solids[i].X=(i*151+t*(60+i%90))%1190-50;
                    solids[i].Y=(i*83+t*(30+i%30))%665-30;
                }
                caption.Text="CageUGC · 文字清晰度 0123456789     "+(++index);
            };
            CompositionTarget.Rendering+=tick;
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(150)};
            timer.Tick+=(_,_)=>{
                _=LoadMonitor.Sample();
                bool interrupted=!GameGuard.CanBenchmark(GameGuard.ViewerClear(viewer),LoadMonitor.Limited);
                if(!interrupted&&clock.Elapsed.TotalSeconds<17)return;
                timer.Stop();CompositionTarget.Rendering-=tick;clock.Stop();
                if(interrupted){
                    File.WriteAllText(Path.Combine(output,"stopped.json"),JsonSerializer.Serialize(new{reason="desktop_protection",load=LoadMonitor.Detail}));
                    window.Close();return;
                }
                var values=frames.OrderBy(x=>x).ToArray();
                double P(double n)=>values.Length==0?0:values[(int)(n*(values.Length-1))];
                File.WriteAllText(Path.Combine(output,"result.json"),JsonSerializer.Serialize(new{seconds=clock.Elapsed.TotalSeconds,count=frames.Count,fps=frames.Count*1000/Math.Max(1,frames.Sum()),p50=P(.5),p95=P(.95),p99=P(.99),over50=frames.Count(d=>d>50),frames}));
                window.Close();
            };
            timer.Start();new Application().Run(window);
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
    }
}
