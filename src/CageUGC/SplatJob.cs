using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace CageUGC;

internal sealed record SplatResult(string Id,int Count,int Frames,string? Project,long Template,double? FitPsnr,
    long FitMs,long TotalMs,string? Warning,int? VerifiedCount,int TextLayers)
{
    internal string Folder()=>Path.Combine(SimulatorPackages.Jobs,Id);
}

internal static class SplatJob
{
    internal const string Commit="72d704c673d28f2f451893669b90ff1637915185";
    private static readonly SemaphoreSlim Gpu=new(1,1);
    private static string EngineFolder=>Path.Combine(AppContext.BaseDirectory,"components","mw_splat");
    internal static bool Available=>File.Exists(Path.Combine(EngineFolder,"learn.exe"));
    private static CageException Bad(string text)=>new("CG584",text);
    internal static string Engine(string file)
    {
        if(file is not ("learn.exe" or "mw_splat.exe"))throw Bad("不支持的图元程序。");
        string exe=Path.Combine(EngineFolder,file),meta=Path.Combine(EngineFolder,"component.json");
        if(!File.Exists(exe)||!File.Exists(meta))throw Bad("当前安装缺少图元工具，请使用包含 mw_splat 的完整版。");
        var component=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(meta));
        using var stream=File.OpenRead(exe);
        if(Mcp.Str(component,"commit")!=Commit || Mcp.Str(component.GetProperty("sha256"),file)!=Convert.ToHexString(SHA256.HashData(stream)))
            throw Bad("图元组件校验失败，请从完整安装包恢复组件。");
        return exe;
    }

    internal static void ShowEditor()
    {
        string dir=SimulatorPackages.Jobs;
        Directory.CreateDirectory(dir);
        using var child=Process.Start(new ProcessStartInfo(Engine("mw_splat.exe")){UseShellExecute=false,WorkingDirectory=dir});
        if(child==null)throw Bad("图元编辑器未能启动。");
    }
    private static string Prepare(string source,string folder)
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
        file.Position=0;
        var decoded=new BitmapImage();
        decoded.BeginInit();
        decoded.StreamSource=file;
        decoded.CacheOption=BitmapCacheOption.OnLoad;
        if(Math.Max(frame.PixelHeight,frame.PixelWidth)>1600)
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
                string exe=Engine("learn.exe");
                string file=Prepare(source,folder);
                if(options.KeepText)
                {
                    progress?.Report("识别纯色底上的文字…");
                    (file,labels)=await SplatText.Separate(file,stop,review);
                }
                progress?.Report($"拟合 {options.Count} 个图元 · {options.Iterations} 轮，精修 {options.Refine} 轮…");
                string log=await StudioProcess.Execute(exe,folder,["--input",file,"--output",folder,"--splats",
                    options.Count.ToString(),"--iters",options.Iterations.ToString(),"--refine",options.Refine.ToString(),
                    "--seed",options.Seed.ToString()],stop,360);
                fit=time.ElapsedMilliseconds;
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
        var result=new SplatResult(id,picture.Splats.Length,frames,archive,template,score,fit,time.ElapsedMilliseconds,warning,checkedCount,labels.Length);
        File.WriteAllBytes(Path.Combine(folder,"result.json"),JsonSerializer.SerializeToUtf8Bytes(new{options,result,revision=Commit},Store.Json));
        return result;
    }
}
