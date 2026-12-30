using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace CageUGC;

internal sealed record SplatResult(string Id,int Count,int Frames,string? Project,long Template,double? FitPsnr,
    long FitMs,long TotalMs,string? Warning,int? VerifiedCount,int TextLayers,string Engine,string? EngineBuild)
{
    internal string Folder()=>Path.Combine(SimulatorPackages.Jobs,Id);
}

internal static class SplatJob
{
    internal const string Commit="72d704c673d28f2f451893669b90ff1637915185";
    private static readonly SemaphoreSlim Gpu=new(1,1);
    private static CageException Bad(string text)=>new("CG584",text);
    internal static void ShowEditor(string id)
    {
        string dir=SimulatorPackages.Jobs;
        Directory.CreateDirectory(dir);
        using var child=Process.Start(new ProcessStartInfo(SplatPackages.Engine(id,"mw_splat.exe")){UseShellExecute=false,WorkingDirectory=dir});
        if(child==null)throw Bad("图元编辑器未能启动。");
    }
    private static string Prepare(string source,string folder,bool original)
    {
        var input=new FileInfo(source);
        if(!input.Exists||input.Length is <=0 or >48*1024*1024)throw Bad("请选择小于 48 MB 的图片。");
        if(input.Extension.ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".bmp"))
            throw Bad("请选择 PNG、JPG、BMP 或图元 JSON。");
        using var file=File.OpenRead(source);
        var frame=BitmapDecoder.Create(file,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
        if(Math.Min(frame.PixelWidth,frame.PixelHeight)<4 || (long)frame.PixelWidth*frame.PixelHeight>64000000 ||
           Math.Max(frame.PixelWidth,frame.PixelHeight)>Math.Min(frame.PixelWidth,frame.PixelHeight)*50)
            throw Bad("图片过大、过小或比例不适合拟合，建议先裁切目标区域。");
        if(original&&input.Extension.Equals(".png",StringComparison.OrdinalIgnoreCase))
        {
            string png=Path.Combine(folder,"input.png");
            File.Copy(source,png);
            return png;
        }
        file.Position=0;
        var decoded=new BitmapImage();
        decoded.BeginInit();
        decoded.StreamSource=file;
        decoded.CacheOption=BitmapCacheOption.OnLoad;
        if(!original&&Math.Max(frame.PixelHeight,frame.PixelWidth)>1600)
        {
            if(frame.PixelWidth>=frame.PixelHeight)decoded.DecodePixelWidth=1600;
            else decoded.DecodePixelHeight=1600;
        }
        decoded.EndInit();
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(decoded));
        string path=Path.Combine(folder,"input.png");
        using var copy=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        encoder.Save(copy);
        return path;
    }
    internal static string[] Arguments(string input,string folder,SplatOptions o)
    {
        static string F(double n)=>n.ToString("R",CultureInfo.InvariantCulture);
        var args=new List<string> {"-i",input,"-o",folder,"-n",F(o.Count),"-I",F(o.Iterations),
            "-r",F(o.Redistribute),"--refine",F(o.Refine),"--lr",F(o.Lr),"--lr-refine-to",F(o.RefineTo),"--seed",F(o.Seed)};
        if(o.Engine=="opt1-pro")
        {
            string focus=o.Focus;
            if(o.FocusMap!=null||focus is not ("off" or "auto"))
            {
                var map=Path.Combine(folder,"focus.json");
                if(o.FocusMap is {} inline)File.WriteAllBytes(map,JsonSerializer.SerializeToUtf8Bytes(inline));
                else
                {
                    if(!focus.EndsWith(".json",StringComparison.OrdinalIgnoreCase)||new FileInfo(focus).Length>8*1024*1024)
                        throw Bad("请选择不超过 8 MiB 的关注 JSON。");
                    File.Copy(focus,map);
                }
                // Rust expects UTF-8 without BOM, including for PowerShell-created profiles.
                var raw=File.ReadAllText(map);
                File.WriteAllText(map,raw);
                focus=map;
            }
            args.AddRange(["--focus",focus]);
        }
        if(o.Reuse!=null)
        {
            _=SplatPicture.Read(o.Reuse);
            args.AddRange(["--reuse",o.Reuse]);
        }
        if(o.Blur!=null)
        {
            if(new FileInfo(o.Blur).Length>48*1024*1024)throw Bad("模糊图超过 48 MiB。");
            using var stream=File.OpenRead(o.Blur);
            using var orig=File.OpenRead(input);
            static (int,int) Size(Stream s)
            {
                var b=BitmapDecoder.Create(s,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
                return (b.PixelWidth,b.PixelHeight);
            }
            if(Size(stream)!=Size(orig))throw Bad("模糊图必须与原图像素尺寸一致。");
            args.AddRange(["--blur",o.Blur,"--blur-max",F(o.BlurMax)]);
        }
        return args.ToArray();
    }

    internal static async Task<SplatResult> Run(string source,SplatOptions options,bool project,
        IProgress<string>? progress,CancellationToken stop,Func<string,SplatText[],Task<string[]>>? review=null)
    {
        options.Validate();
        var time=Stopwatch.StartNew();
        string id=DateTime.Now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")[..10];
        string folder=Path.Combine(SimulatorPackages.Jobs,id);
        Directory.CreateDirectory(folder);
        string json=Path.Combine(folder,"splats.json");
        double? score=null;
        long fit=0,template=0;
        int? checkedCount=null;
        string engine="json";
        string? build=null;
        SplatText[] labels=[];
        if(options.KeepText&&!project)throw Bad("可编辑文字需要生成模拟器工程。");
        if(Path.GetExtension(source).Equals(".json",StringComparison.OrdinalIgnoreCase))
        {
            _=SplatPicture.Read(source);
            File.Copy(source,json,false);
            if(project)labels=SplatText.Restore(source);
        }
        else
        {
            if(!await Gpu.WaitAsync(0,stop))throw Bad("已有图元任务运行中。");
            try
            {
                engine=options.Engine;
                string exe=SplatPackages.Engine(engine,"learn.exe");
                build=SplatPackages.Lookup(engine).Build.Replace("opt1-flash",engine);
                string file=Prepare(source,folder,options.OriginalSize);
                if(options.KeepText)
                {
                    progress?.Report("识别纯色底上的文字…");
                    (file,labels)=await SplatText.Separate(file,stop,review);
                }
                progress?.Report($"拟合 {options.Count} 个图元 · {options.Iterations} 轮，精修 {options.Refine} 轮…");
                var args=Arguments(file,folder,options);
                var clock=Stopwatch.StartNew();
                string log=await StudioProcess.Execute(exe,folder,args,stop,360);
                fit=clock.ElapsedMilliseconds;
                File.WriteAllText(Path.Combine(folder,"fit.log"),log);
                var m=Regex.Matches(log,@"PSNR\s+([0-9]+(?:\.[0-9]+)?)\s*dB");
                if(m.Count>0)score=double.Parse(m[^1].Groups[1].Value,CultureInfo.InvariantCulture);
                if(!File.Exists(json)||!File.Exists(Path.Combine(folder,"render.png")))throw Bad("拟合工具没有生成结果。");
            }
            finally{Gpu.Release();}
        }
        stop.ThrowIfCancellationRequested();
        var picture=SplatPicture.Read(json);
        SplatText.Save(folder,labels);
        int frames=(picture.Splats.Length+options.Batch-1)/options.Batch;
        string? archive=null,warning=null;
        if(project)
        {
            try
            {
                var version=SimulatorPackages.Current();
                progress?.Report($"准备模拟器工程 · {picture.Splats.Length} 个图元，{frames} 帧…");
                using var agent=await SimulatorAgent.Start(version,folder,stop);
                const string file="Splat.save.json";
                (template,string lua)=await agent.Create(file,guid=>picture.Lua(guid,options),stop,labels,picture.Aspect,options);
                File.WriteAllText(Path.Combine(folder,"Splat.lua"),lua);
                if(frames<=240)
                {
                    progress?.Report(options.Capture?"正在试玩并生成高清对照图，画面复杂时需要更久…":"正在运行试玩，核对图元数量…");
                    bool capture=options.Capture && picture.Splats.Length<=196;
                    if(options.Capture&&!capture)warning="复杂拼图已改用控件树核对，可在分身中实时预览。";
                    var (image,count)=await agent.CheckPicture(file,frames+1,capture,stop);
                    if(image!=null)File.WriteAllBytes(Path.Combine(folder,"simulator.png"),image);
                    if(count!=picture.Splats.Length)throw Bad($"预期 {picture.Splats.Length} 个图元，试玩实际生成 {count} 个。");
                    checkedCount=count;
                }
                else warning="生成帧数较多，已导出工程。请在模拟器中试玩检查。";
                Directory.CreateDirectory(SimulatorPackages.Projects);
                string name="拼图-"+id+".save.json";
                stop.ThrowIfCancellationRequested();
                File.Copy(Path.Combine(folder,file),Path.Combine(SimulatorPackages.Projects,name),false);
                archive=name;
            }
            catch(Exception ex) when(ex is not OperationCanceledException)
            { warning="拟合已保留，工程未加入列表。"+CageException.From(ex).Message; }
        }
        if(!File.Exists(Path.Combine(folder,"Splat.lua")))
        {
            // Standalone export requires an explicit template index before use.
            string lua=picture.Lua(1,options).Replace("InstantiateClientUIControl(1,","InstantiateClientUIControl(IMAGE_TEMPLATE_ID,");
            File.WriteAllText(Path.Combine(folder,"Splat.lua"),"-- 导入前请填入图片模板索引\nlocal IMAGE_TEMPLATE_ID = 0\n"+lua);
        }
        var result=new SplatResult(id,picture.Splats.Length,frames,archive,template,score,fit,time.ElapsedMilliseconds,warning,checkedCount,labels.Length,engine,build);
        File.WriteAllBytes(Path.Combine(folder,"result.json"),JsonSerializer.SerializeToUtf8Bytes(new{options,result,revision=Commit},Store.Json));
        return result;
    }
}
