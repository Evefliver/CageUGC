using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using static CageUGC.MediaCenter;

namespace CageUGC;

public partial class MainWindow
{
    MediaWindow? media;
    internal void MediaWarning(string msg)
    {
        Notice(msg);
        if(msg.Contains("不足")||msg.Contains("失败"))MessageBox.Show(this,msg,"录制告警",MessageBoxButton.OK,MessageBoxImage.Warning);
    }
    internal void OpenMedia(object sender,RoutedEventArgs e)
    {
        if(worker){Notice("在主桌面打开「远控与录制」管理两个桌面。");return;}
        if(media!=null){media.WindowState=WindowState.Normal;media.Activate();return;}
        media=new MediaWindow{Owner=this};
        media.Closed+=(_,_)=>media=null;
        media.Show();
    }
    internal void PreviewMode(int mode){
        actualPixels=mode==1;
        PixelScroll.HorizontalScrollBarVisibility=PixelScroll.VerticalScrollBarVisibility=actualPixels?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
        if(mode==2){WindowState=WindowState.Maximized;if(!focusedPreview)FocusPreview(true);}
        else if(focusedPreview)FocusPreview(false);
        QueuePreviewLayout();
    }
    internal string PixelInfo=>viewing!=null?$"分身 {remoteWidth} × {remoteHeight}　预览缩放 {(host?.ActualWidth??0)*VisualTreeHelper.GetDpi(PreviewDock).DpiScaleX/Math.Max(1,remoteWidth):P0}":"分身尚未连接";
    bool actualPixels;
}
internal sealed class MediaWindow:Window
{
    internal static volatile bool Opened;
    readonly TabControl tabs=new();
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new(14)};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(650)};
    readonly ListBox jobs=new(){Height=120};
    readonly TextBlock estimate=new(){TextWrapping=TextWrapping.Wrap,Margin=new(5)};
    readonly TextBlock codes=new(){TextWrapping=TextWrapping.Wrap,Margin=new(5)};
    readonly TextBlock monitor=new(){TextWrapping=TextWrapping.Wrap,Margin=new(5)};
    readonly ComboBox desktop=Pick("主桌面","分身桌面"),kind=Pick("录像","独立录音"),source=Pick("全桌面","指定窗口","自定义区域"),
        sound=Pick("不录系统声","系统声音","指定程序","系统与程序（去重）"),audio=Pick("节省 · 96 kbps","标准 · 160 kbps","高品质 · 256 kbps"),
        quality=Pick("原画","超清 · 1440p","高清 · 1080p","标清 · 720p"),fps=Pick("30 fps","60 fps"),targets=new(){MinWidth=210};
    readonly TextBox playGain=Field("100"),micGain=Field("100");
    readonly TextBox seconds=Field("3600"),area=Field("0,0,1280,720");
    readonly CheckBox microphone=Check("混入主机麦克风");
    string label="";
    StackPanel panel=null!;
    static ComboBox Pick(params string[] labels)=>new(){ItemsSource=labels,SelectedIndex=0,MinWidth=180,Margin=new(3),Padding=new(7,5,7,5)};
    static TextBox Field(string text="")=>new(){Text=text,MinWidth=160,Padding=new(7,5,7,5),Margin=new(3)};
    static CheckBox Check(string text,bool on=false)=>new(){Content=text,IsChecked=on,Margin=new(6,8,6,8)};
    void Page(string title){
        panel=new StackPanel{Margin=new(15)};
        tabs.Items.Add(new TabItem{Header=title,Padding=new(12,8,12,8),Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});
    }
    void Head(string t)=>panel.Children.Add(new TextBlock{Text=t,FontSize=17,FontWeight=FontWeights.SemiBold,Margin=new(4,14,4,9)});
    void Note(string t)=>panel.Children.Add(new TextBlock{Text=t,TextWrapping=TextWrapping.Wrap,Margin=new(5),Opacity=.84});
    void Row(string text,params UIElement[] fields){
        var wrap=new WrapPanel{Margin=new(2,3,2,3)};
        if(text!="")wrap.Children.Add(new TextBlock{Text=text,Width=132,VerticalAlignment=VerticalAlignment.Center});
        foreach(var f in fields)wrap.Children.Add(f);
        panel.Children.Add(wrap);
    }
    Button Btn(string title,Func<Task> click){
        var b=new Button{Content=title,Padding=new(12,6,12,6),Margin=new(3)};
        if(title is "开始录制" or "开启服务" or "打开控制端" or "保存授权和保护设置" or "保存调度设置")b.SetResourceReference(StyleProperty,"Primary");
        b.Click+=async(_,_)=>{b.IsEnabled=false;try{await click();}catch(Exception e){MessageBox.Show(this,e.Message,"CageUGC",MessageBoxButton.OK,MessageBoxImage.Warning);}finally{b.IsEnabled=true;}};
        return b;
    }
    public MediaWindow(){
        Title="CageUGC · 远控与录制   "+Program.Version.Split('+')[0];
        Width=820;Height=860;MaxHeight=SystemParameters.WorkArea.Height;MinWidth=525;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty,"Canvas");
        var body=new DockPanel{Margin=new(12)};body.SetResourceReference(BackgroundProperty,"Canvas");
        DockPanel.SetDock(status,Dock.Bottom);body.Children.Add(status);body.Children.Add(tabs);Content=body;
        Page("录制中心");
        Head("新建本机任务");quality.SelectedIndex=2;audio.SelectedIndex=1;
        Row("目标 / 类型",desktop,kind);Row("录像范围",source);
        Row("窗口或音源程序",targets,Btn("刷新窗口",Reload));
        Row("选区  X,Y,宽,高",area,Btn("框选区域",async()=>{
            var p=await Send(Target(desktop.SelectedIndex==0?"main":"clone"),"pick","");
            if(p.Detail!=""){area.Text=p.Detail;source.SelectedIndex=2;}
        }));
        Row("视频",quality,fps);Row("播放声音",sound,audio);Row("麦克风",microphone);
        playGain.ToolTip="播放音量百分比";micGain.ToolTip="麦克风音量百分比";
        Row("播放 / 麦克风 (%)",playGain,micGain);Row("时长（秒）",seconds);
        Note("最长 14400 秒。窗口与程序按列表选择，区域使用目标屏幕物理像素。分身框选时请先在主窗口启用手动控制。");
        Row("",Btn("预估空间",()=>Prepare(false)),Btn("开始录制",()=>Prepare(true)),Btn("打开保存目录",()=>{
            Directory.CreateDirectory(Folder);Process.Start(new ProcessStartInfo("explorer.exe"){ArgumentList={Folder}});return Task.CompletedTask;}));
        panel.Children.Add(estimate);Head("主机任务");panel.Children.Add(jobs);
        Row("",Btn("停止选中任务并保存",async()=>{if(jobs.SelectedItem is ListBoxItem {Tag:Job job})await Finish(job,"用户停止");}));
        desktop.SelectionChanged+=(_,_)=>{targets.ItemsSource=null;estimate.Text="";};
        kind.SelectionChanged+=(_,_)=>{
            bool video=kind.SelectedIndex==0;
            source.IsEnabled=quality.IsEnabled=fps.IsEnabled=area.IsEnabled=video;
            if(!video&&sound.SelectedIndex==0&&microphone.IsChecked!=true)sound.SelectedIndex=1;
            estimate.Text="";
        };
        ConnectPage();SettingsPage();PerformancePage();EditorPage();
        Loaded+=(_,_)=>{Opened=true;timer.Start();Tick();};Closed+=(_,_)=>{timer.Stop();Opened=false;};
        timer.Tick+=(_,_)=>Tick();
    }
    void EditorPage(){
        Page("离线编辑器");Head("BetterUGC 639 · 仅预下载");
        Note("完整离线编辑器及必要资源，约 5.54 GB。当前仅保存加密分卷，暂不开放安装、解锁或运行。");
        Note("下载前会核对剩余空间并预留 1 GB。关闭此窗口会暂停下载。继续时选择同一保存位置，可复用已校验的分卷。");
        var location=Field(Path.Combine(Store.Root,"Preloads"));location.Width=340;location.IsReadOnly=true;
        var progress=new ProgressBar{Minimum=0,Maximum=1,Height=9,Margin=new(5)};
        var info=new TextBlock{Text="尚未开始",TextWrapping=TextWrapping.Wrap,Margin=new(5)};
        CancellationTokenSource? pending=null;
        var choose=Btn("更改位置",()=>{
            var picker=new Microsoft.Win32.OpenFolderDialog();
            if(picker.ShowDialog(this)==true)location.Text=picker.FolderName;
            return Task.CompletedTask;
        });
        var cancel=Btn("暂停",()=>{pending?.Cancel();return Task.CompletedTask;});
        cancel.IsEnabled=false;
        var start=Btn("预下载 / 继续",async()=>{
            using var cts=new CancellationTokenSource();
            pending=cts;cancel.IsEnabled=true;choose.IsEnabled=false;
            var folder=location.Text;
            try{
                var meter=new Progress<UpdateStep>(step=>{
                    if(pending!=cts)return;
                    progress.Value=(double)step.Done/Math.Max(1,step.Total??1);
                    info.Text=$"{step.Stage}　{progress.Value:P1}　{step.Done/1e9:F2} / {step.Total/1e9:F2} GB";
                });
                await Task.Run(()=>EditorPreload.Fetch(folder,meter,cts.Token));
                progress.Value=1;info.Text="全部分卷已通过 SHA-256 校验。编辑器暂未开放使用。";
            }catch(OperationCanceledException)when(cts.IsCancellationRequested){info.Text="已暂停。已完成的分卷保留。";}
            catch(Exception error){info.Text="未完成。"+error.Message;}
            finally{pending=null;cancel.IsEnabled=false;choose.IsEnabled=true;}
        });
        Closed+=(_,_)=>pending?.Cancel();
        Row("保存位置",location,choose);
        Note("分卷保存在所选目录下的 BetterUGC-639 文件夹。");
        panel.Children.Add(progress);panel.Children.Add(info);Row("",start,cancel);
    }
    void Tick(){
        status.Text=RemoteHost.Status+"　"+RemoteHost.Peer+"　"+Message;
        if(RemoteHost.Peer.Length>0)codes.Text="已连接 · "+RemoteHost.Peer;
        var previous=(jobs.SelectedItem as ListBoxItem)?.Tag;
        var entries=Jobs.Values.OrderByDescending(j=>j.Started).Take(50).ToList();
        var names=string.Join("|",entries.Select(j=>j.Spec.Id+j.Status));
        if(names!=label){
            label=names;jobs.Items.Clear();
            foreach(var j in entries){var item=new ListBoxItem{Tag=j};jobs.Items.Add(item);if(j==previous)jobs.SelectedItem=item;}
            if(jobs.SelectedIndex<0&&jobs.Items.Count>0)jobs.SelectedIndex=0;
        }
        foreach(ListBoxItem row in jobs.Items){
            var j=(Job)row.Tag;string state=j.Status switch{"recording"=>"录制中","saved"=>"已保存","saving"=>"正在保存",_=>"保存失败"};
            row.Content=$"{state} · {(j.Spec.R.Desktop=="main"?"主机":"分身")} · {Path.GetFileName(j.Spec.File)}  {(j.Ended??DateTime.UtcNow)-j.Started:hh\\:mm\\:ss}   {j.Detail}";
        }
        monitor.Text=((MainWindow)Owner).PixelInfo+"\n"+LoadMonitor.Detail+"\n"+GameGuard.Describe(GameGuard.State)
            +"\n"+(High?"系统压力偏高":"当前无持续高负载提示")+"　"+RemoteHost.Peer;
    }
    async Task Reload(){
        var p=await Send(Target(desktop.SelectedIndex==0?"main":"clone"),"probe",new CaptureRequest());
        targets.ItemsSource=p.Items;targets.SelectedIndex=0;estimate.Text=$"主屏 {p.Width} × {p.Height} · 句柄 | 进程号 | 程序";
    }
    async Task Prepare(bool start){
        if(kind.SelectedIndex==1)source.SelectedIndex=0;
        var w=(targets.SelectedItem as string)?.Split('|');
        var rect=area.Text.Split(',','，');
        int Coord(int i)=>source.SelectedIndex==2?int.Parse(rect[i]):0;
        var r=new CaptureRequest(desktop.SelectedIndex==0?"main":"clone",kind.SelectedIndex==0?"video":"audio",
            new[]{"desktop","window","region"}[source.SelectedIndex],w==null?0:long.Parse(w[0]),Coord(0),Coord(1),Coord(2),Coord(3),
            new[]{"original","ultra","hd","sd"}[quality.SelectedIndex],fps.SelectedIndex==0?30:60,
            new[]{"none","system","process","both"}[sound.SelectedIndex],w==null?0:int.Parse(w[1]),microphone.IsChecked==true,
            new[]{"economy","standard","high"}[audio.SelectedIndex],int.Parse(seconds.Text),int.Parse(playGain.Text),int.Parse(micGain.Text));
        var fields=JsonSerializer.SerializeToElement(r,Store.Wire).EnumerateObject().ToDictionary(e=>e.Name,e=>(object)e.Value);
        fields["action"]="prepare";
        var result=await Call("ui",JsonSerializer.SerializeToElement(fields,Store.Wire));
        var data=JsonSerializer.Deserialize<JsonElement>(result.Text);
        double GB(string k)=>data.GetProperty(k).GetInt64()/1e9;
        estimate.Text=$"可用 {GB("availableBytes"):F3} GB　预计 {GB("estimatedBytes"):F3} GB　其他任务 {GB("otherBytes"):F3} GB　保留 {GB("reserveBytes"):F3} GB";
        if(result.IsError){estimate.Text+=$"　不足 {GB("missingBytes"):F3} GB";return;}
        if(start)await Call("ui",JsonSerializer.SerializeToElement(new{action="start",planId=data.GetProperty("planId").GetString(),requestId=Id()}));
    }
    void ConnectPage(){
        Page("远程桌面");Head("连接另一台电脑");
        var address=Field("https://");address.Width=286;
        Row("主机地址",address,Btn("打开控制端",()=>{
            var uri=new Uri(address.Text);
            if(uri.Scheme!="https"&&!(uri.IsLoopback&&uri.Scheme=="http"))throw new ArgumentException("需要 HTTPS。");
            var web=new WebView2{CreationProperties=new CoreWebView2CreationProperties{UserDataFolder=Path.Combine(Store.Root,"RemoteViewer")}};
            var screen=new Window{Title="CageUGC 远程桌面 · "+uri.Authority,Width=1200,Height=800,Owner=Owner,Content=web};
            web.NavigationStarting+=(_,e)=>{if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var dest)||dest.GetLeftPart(UriPartial.Authority)!=uri.GetLeftPart(UriPartial.Authority))e.Cancel=true;};
            screen.Closed+=(_,_)=>web.Dispose();screen.Show();web.Source=uri;return Task.CompletedTask;
        }));
        Head("允许其他设备连接");Note("默认仅本机入口。通过自建 HTTPS 反向代理或受信任的局域网证书访问。启用键鼠后，成功验证的设备可接管所选桌面。");
        var port=Field("48776");var lan=Check("监听局域网（需要 PFX）");var cert=Field();var pass=new PasswordBox{MinWidth=160,Padding=new(7),Margin=new(3)};
        var password=new PasswordBox{MinWidth=180,Padding=new(7),Margin=new(3)};var main=Check("主桌面");var clone=Check("分身桌面",true);
        var input=Check("允许键鼠");var output=Check("传输系统声音");
        var pair=Check("设备配对",true);var temp=Check("临时访问码");var ask=Check("手动确认");
        var ice=Field();var user=Field();var secret=new PasswordBox{MinWidth=165,Padding=new(7),Margin=new(3)};
        Row("端口",port,lan);Row("PFX 路径 / 密码",cert,pass);Row("桌面范围",main,clone);Row("授权",input,output);
        Row("验证方式",pair,temp,ask);Row("固定密码（可选）",password);Note("留空即禁用密码方式。所有接入设置在开启时生效，改动后请重新开启。配对码、临时码有效期为 5 分钟。");
        Row("STUN / TURN",ice);Row("中继账号 / 密码",user,secret);
        Row("",Btn("开启服务",async()=>{
            await RemoteHost.Open(new(int.Parse(port.Text),cert.Text,pass.Password,lan.IsChecked==true,password.Password,pair.IsChecked==true,temp.IsChecked==true,
                ask.IsChecked==true,main.IsChecked==true,clone.IsChecked==true,input.IsChecked==true,output.IsChecked==true,ice.Text,user.Text,secret.Password));
            codes.Text=(pair.IsChecked==true?"配对码 "+RemoteHost.Invite:"")+(temp.IsChecked==true?"　临时码 "+RemoteHost.OneTime:"");
            password.Clear();pass.Clear();secret.Clear();
        }),Btn("停止服务",()=>{RemoteHost.Close();codes.Text="";return Task.CompletedTask;}),Btn("收回并断开",RemoteHost.Kick));
        Row("",Btn("更新连接码",()=>{if(RemoteHost.Enabled){RemoteHost.Codes();codes.Text=(pair.IsChecked==true?"配对码 "+RemoteHost.Invite:"")+(temp.IsChecked==true?"　临时码 "+RemoteHost.OneTime:"");}return Task.CompletedTask;}),
            Btn("已配对设备",()=>{codes.Text=string.Join("　",RemoteHost.Trusted());return Task.CompletedTask;}),
            Btn("撤销所有配对",()=>{RemoteHost.Forget();codes.Text="已撤销";return Task.CompletedTask;}));
        panel.Children.Add(codes);
    }
    void SettingsPage(){
        Page("授权与保护");Head("本机授权");
        var allow=Check("允许 MCP 自动录制主桌面和分身（含独立录音）",Config.Allow);
        var mic=Check("允许录制主机麦克风（包括已授权的 MCP）",Config.Mic);
        var soundDevice=Check("分身连接时保留音频设备（下次重连生效）",Config.AudioOutput);
        var off=Check("发起录制的 MCP 断开时，立即停止并保存",Config.StopOffline);
        Row("",allow);Row("",mic);Row("",soundDevice);Row("",off);
        Note("默认在 MCP 退出后继续到预定结束时间。关闭录制授权并保存会停止相应的 MCP 任务。");
        Head("磁盘与编码");var video=Field(Config.VideoFloor.ToString());var audioOnly=Field(Config.AudioFloor.ToString());
        var folder=Field(Config.Folder);folder.Width=310;var ff=Field(Config.Ffmpeg);ff.Width=310;
        Row("录像保留 GB",video);Row("录音保留 GB",audioOnly);Row("保存目录",folder,Btn("选择目录",()=>{
            var select=new Microsoft.Win32.OpenFolderDialog();if(select.ShowDialog(this)==true)folder.Text=select.FolderName;return Task.CompletedTask;}));
        Row("FFmpeg 路径",ff,Btn("浏览",()=>{
            var select=new Microsoft.Win32.OpenFileDialog{Filter="FFmpeg|ffmpeg.exe"};if(select.ShowDialog(this)==true)ff.Text=select.FileName;return Task.CompletedTask;}));
        Note("路径留空使用随包的编码器和 Data/Recordings。自定义编码器需要支持 gfxcapture。");
        Row("",Btn("保存授权和保护设置",()=>{
            Save(Config with{Allow=allow.IsChecked==true,Mic=mic.IsChecked==true,AudioOutput=soundDevice.IsChecked==true,StopOffline=off.IsChecked==true,
                VideoFloor=double.Parse(video.Text),AudioFloor=double.Parse(audioOnly.Text),Folder=folder.Text.Trim(),Ffmpeg=ff.Text.Trim()});
            MediaCenter.Message="已保存授权和保护设置";return Task.CompletedTask;}));
    }
    void PerformancePage(){
        Page("性能与控制");Head("分身预览");panel.Children.Add(monitor);
        Row("",Btn("适应窗口",()=>Preview(0)),Btn("原始像素",()=>Preview(1)),Btn("全屏预览",()=>Preview(2)));
        Head("主桌面游戏保护");
        var protect=Check("游戏运行时阻止启动和重连分身，降低已连接分身的采集负载",Config.ProtectGames);
        var games=Field(Config.GameProcesses);games.Width=355;
        Row("",protect);Row("游戏进程名",games);
        Row("",Btn("记录最近 20 次负载采样",()=>{LoadMonitor.SaveSnapshot();MediaCenter.Message="已写入活动日志 CG507";return Task.CompletedTask;}));
        Note("用逗号分隔，可填写窗口化游戏的 .exe 名称。同时检测全屏 Direct3D。保护期间不会注销分身或中止已有录制。");
        Note("启用保护时，后台最小化启动默认不为 AI 监听建立音频设备。如需声音，请在「授权与保护」勾选保留音频设备。");
        Head("智能调度");var order=Pick("分身程序优先","远控优先","录像优先","AI 观察优先");
        var priority=new[]{"program","remote","record","ai"};order.SelectedIndex=Math.Max(0,Array.IndexOf(priority,Config.Priority));
        Row("优先保障",order);var enc=Pick("自动检测","NVIDIA NVENC","Intel QSV","AMD AMF","软件 OpenH264");
        var names=new[]{"auto","h264_nvenc","h264_qsv","h264_amf","software"};enc.SelectedIndex=Math.Max(0,Array.IndexOf(names,Config.Encoder));
        Row("录像编码器",enc);var auto=Check("自动交还 AI",Config.ReturnDelay>=0);
        var wait=Field((Config.ReturnDelay<0?30:Config.ReturnDelay).ToString());
        Row("远端退出控制",auto);Row("等待秒数",wait);
        Row("",Btn("保存调度设置",()=>{Save(Config with{ProtectGames=protect.IsChecked==true,GameProcesses=games.Text.Trim(),
            Priority=priority[order.SelectedIndex],Encoder=names[enc.SelectedIndex],
            ReturnDelay=auto.IsChecked==true?Math.Clamp(int.Parse(wait.Text),0,3600):-1});MediaCenter.Message="已保存，新的连接与任务生效";return Task.CompletedTask;}));
        Note("仅在远程设备接管分身后启用交还逻辑。系统负载较高时降低非优先观察频率，固定录像档位保持不变。");
    }
    Task Preview(int mode){((MainWindow)Owner).PreviewMode(mode);Close();return Task.CompletedTask;}
}
