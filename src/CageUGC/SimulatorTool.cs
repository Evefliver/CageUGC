using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;

namespace CageUGC;

internal static class SimulatorFiles
{
    private static readonly string[] Images=[".jpg",".jpeg",".png",".bmp",".json"];
    internal static string Project(string? relative,bool create=false,bool image=false,bool exchange=false)
    {
        if(string.IsNullOrWhiteSpace(relative)||relative.Length>210||Path.IsPathRooted(relative)||
            relative.Any(char.IsControl)||relative.Contains(':')||
            (exchange?!new[]{".gia",".lua",".json"}.Contains(Path.GetExtension(relative),StringComparer.OrdinalIgnoreCase):
                image?!Images.Contains(Path.GetExtension(relative),StringComparer.OrdinalIgnoreCase):
                !relative.EndsWith(".save.json",StringComparison.OrdinalIgnoreCase)))
            throw Bad();
        string root=SimulatorPackages.Projects;
        Directory.CreateDirectory(root);
        var parts=relative.Replace('\\','/').Split('/');
        if(parts.Length>8||parts.Any(s=>s.Length==0||s.StartsWith('.')||s.EndsWith('.')||s!=s.Trim()||
            s.IndexOfAny(Path.GetInvalidFileNameChars())>=0))throw Bad();
        string file=root;
        if(File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))throw Bad();
        foreach(var part in parts)
        {
            file=Path.Combine(file,part);
            if((File.Exists(file)||Directory.Exists(file)) && File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw Bad();
        }
        if(!create&&!File.Exists(file))throw new CageException("CG586","工程目录中找不到这个文件。");
        if(create&&Directory.Exists(file))throw Bad();
        return file;
    }
    private static CageException Bad()=>new("CG586","只允许模拟器工程目录内的相对路径。工程文件须以 .save.json 结尾。");
    internal static string Relative(string path)=>Path.GetRelativePath(SimulatorPackages.Projects,path).Replace('\\','/');
    internal static string[] List(bool images=false,bool exchange=false)
    {
        var root=Directory.CreateDirectory(SimulatorPackages.Projects);
        if(root.Attributes.HasFlag(FileAttributes.ReparsePoint))throw Bad();
        return root.EnumerateFiles("*",new EnumerationOptions {RecurseSubdirectories=true,MaxRecursionDepth=7,IgnoreInaccessible=true,
            AttributesToSkip=FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint})
            .Take(6000).Where(f=>exchange?f.Extension.ToLowerInvariant() is ".gia" or ".lua" or ".json":images?Images.Contains(f.Extension,StringComparer.OrdinalIgnoreCase)&&
                !f.Name.EndsWith(".save.json",StringComparison.OrdinalIgnoreCase):f.Name.EndsWith(".save.json",StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f=>f.LastWriteTimeUtc).Take(300).Select(f=>Relative(f.FullName)).ToArray();
    }
    internal static string Import(string file)
    {
        var input=new FileInfo(file);
        if(input.Length>64*1024*1024||!input.Name.EndsWith(".json",StringComparison.OrdinalIgnoreCase))
            throw Bad();
        using var raw=File.OpenRead(file);
        using var doc=JsonDocument.Parse(raw,new JsonDocumentOptions{MaxDepth=128});
        var json=doc.RootElement;
        if(Mcp.Str(json,"format")!="qxqy-simulator-save"||!json.TryGetProperty("assets",out _))
            throw new CageException("CG586","仅支持完整模拟器存档。GIA、Lua 和其他文件可在编辑器内导入。");
        string name=input.Name.EndsWith(".save.json",StringComparison.OrdinalIgnoreCase)?input.Name[..^10]:Path.GetFileNameWithoutExtension(input.Name);
        string dest=Project(name+"-"+Guid.NewGuid().ToString("N")[..8]+".save.json",true);
        raw.Position=0;
        using var output=new FileStream(dest,FileMode.CreateNew,FileAccess.Write);
        raw.CopyTo(output);
        return Relative(dest);
    }
}

internal static class SimulatorTool
{
    internal const string Name="cage_simulator";
    internal static readonly string[] Actions=["status","list","open","preview","focus","frame","inspect","load","new","save","patch",
        "play","shot","logic","configure","fit","close","schema","import","export","testLogic","package"];
    internal static readonly string[] Plays=["start","step","pause","resume","stop","get","device","view","key","pointer","click","fps","serverGet","serverSet","serverSend"];
    private static readonly SemaphoreSlim Gate=new(1,1);
    internal static SplatOptions FitOptions(JsonElement args)
    {
        string? Asset(string key)=>Mcp.Str(args,key) is {} name?SimulatorFiles.Project(name,image:true):null;
        string focus=Mcp.Str(args,"focus")??"off";
        if(focus is not ("off" or "auto"))focus=SimulatorFiles.Project(focus,image:true);
        var o=new SplatOptions(Mcp.Num(args,"count")??128,Mcp.Num(args,"iterations")??400,Mcp.Num(args,"refine")??180,
            Mcp.Num(args,"batch")??32,Mcp.Num(args,"seed")??73,Mcp.Num(args,"height")??900,Mcp.Dbl(args,"bleed")??5,
            Capture:Mcp.Flag(args,"png")==true,KeepText:Mcp.Flag(args,"keepText")==true,
            Engine:(Mcp.Str(args,"engine")??"opt1-flash").ToLowerInvariant(),Focus:focus,
            OriginalSize:Mcp.Flag(args,"originalSize")??true,Redistribute:Mcp.Num(args,"redistribute")??50,
            Lr:Mcp.Dbl(args,"lr")??1,RefineTo:Mcp.Dbl(args,"lrRefineTo")??0.01,Reuse:Asset("reuse"),
            Blur:Asset("blur"),BlurMax:Mcp.Num(args,"blurMax")??255,
            FocusMap:args.TryGetProperty("focusMap",out var map)?map.Clone():null);
        o.Validate();
        return o;
    }
    internal static bool Mutates(JsonElement args)=>Mcp.Str(args,"action") is not (null or "status" or "list" or "frame" or "inspect" or "shot" or "logic" or "schema") &&
        !(Mcp.Str(args,"action")=="export" && Mcp.Str(args,"operation") is null or "list" or "preview") &&
        !(Mcp.Str(args,"action")=="play" && Mcp.Str(args,"operation") is "get" or "serverGet");
    private static CageException Bad(string message)=>new("CG585",message);
    internal static async Task<ToolResult> Run(JsonElement args,bool allowed,CancellationToken stop,bool manual=false,bool main=false)
    {
        string action=Mcp.Str(args,"action")??"status";
        if(!Actions.Contains(action)&&!(manual&&action=="ink"))throw Bad("不支持的模拟器操作。");
        if(manual&&action is not ("ink" or "status" or "open" or "preview" or "focus" or "load" or "frame" or "inspect" or "close" or "shot"))
            throw Bad("本地预览不能执行这个操作。");
        if(!manual&&!main&&Mutates(args))Flows.RequireInput(allowed);
        if(main&&!StudioGuard.Active)throw Bad("本机编辑已交还。");
        if(manual&&StudioGuard.Active&&Mutates(args)&&action!="ink")throw Bad("AI 正在编辑。请先点「立即接管」。");
        if(action=="list")
        {
            var pictures=SimulatorFiles.List(true);
            return ToolResult.From(new {projects=SimulatorFiles.List(),pictures,imports=SimulatorFiles.List(exchange:true),
                focusProfiles=pictures.Where(p=>p.EndsWith(".focus.json",StringComparison.OrdinalIgnoreCase)).ToArray()});
        }
        if(action=="status")
        {
            var setup=SimulatorPackages.Read();
            return ToolResult.From(new{ready=setup.Active?.Ready==true,version=setup.Active?.Label,automatic=setup.Automatic,
                running=SimulatorWindow.Running,activeVersion=SimulatorWindow.Current?.Version,fit=SplatPackages.Ready("opt1-flash",true),defaultEngine="opt1-flash",fitters=SplatPackages.Status()});
        }
        if(action=="fit")
        {
            var path=SimulatorFiles.Project(Mcp.Str(args,"path"),image:true);
            var options=FitOptions(args);
            var project=Mcp.Flag(args,"createProject")??true;
            var result=await Task.Run(()=>SplatJob.Run(path,options,project,null,stop),stop);
            string f=Path.Combine(result.Folder(),"simulator.png");
            if(!File.Exists(f))f=Path.Combine(result.Folder(),"render.png");
            return ToolResult.From(result,File.Exists(f)&&new FileInfo(f).Length<8_000_000?Convert.ToBase64String(File.ReadAllBytes(f)):null);
        }
        if(!manual&&!main)Sessions.RequireInteractive();
        bool take=action!="frame";
        if(take)await Gate.WaitAsync(stop);
        try
        {
            var ui=Application.Current?.Dispatcher??throw Bad("工作台窗口尚未就绪。");
            return await ui.InvokeAsync(()=>OnUi(action,args,manual,stop,main),DispatcherPriority.Normal,stop).Task.Unwrap();
        }
        finally{if(take)Gate.Release();}
    }
    private static async Task<ToolResult> OnUi(string action,JsonElement args,bool manual,CancellationToken stop,bool main)
    {
        void Check()
        {
            stop.ThrowIfCancellationRequested();
            if(main)
            {
                if(!StudioGuard.Active||DesktopProtection.Paused)throw Bad("本轮创作已结束，请先核对工程状态。");
                return;
            }
            if(manual)return;
            DesktopProtection.Recheck.Value?.Invoke();
            if(Mutates(args)&&(DesktopProtection.Paused||DesktopTools.LiveInputAllowed?.Invoke()==false))
                throw Bad("分身暂停或键鼠许可已撤回。");
        }
        Check();
        string? file=Mcp.Str(args,"path");
        if(action=="load"||action is "open" or "preview"&&file!=null)file=SimulatorFiles.Relative(SimulatorFiles.Project(file));
        bool preview=action=="preview";
        var editor=action is "open" or "preview"?await SimulatorWindow.Open(stop):SimulatorWindow.Current??throw Bad("请先打开 2D 模拟器。");
        string window=editor.WindowId;
        if(action=="schema")return await SimulatorExchange.Schema(editor,Mcp.Str(args,"operation"),stop);
        if(action=="ink"&&manual)return await editor.Ink(args,stop);
        if(action=="frame")return await editor.Frame(Mcp.Flag(args,"png")!=false,stop);
        if(action=="focus"){editor.Focus();return ToolResult.From(new{window});}
        static JsonElement Body(JsonElement input,string name)=>input.TryGetProperty(name,out var field)&&field.ValueKind==JsonValueKind.Object
            ?field:JsonSerializer.SerializeToElement(new {});
        if(action=="play")
        {
            string op=Mcp.Str(args,"operation")??"get";
            if(!Plays.Contains(op))throw Bad("不支持这个试玩动作。");
            var result=await editor.Invoke("studio_play",new {action=op,args=Body(args,"options")},stop);
            return Detail(result);
        }
        if(action=="shot")
        {
            var result=await editor.Invoke(Mcp.Str(args,"operation")=="ui"?"studio_ui_screenshot":"studio_play_screenshot",new {},stop);
            string? image=FindImage(result);
            if(image==null)throw Bad("模拟器未返回图片，请先启动试玩或使用 operation=ui。");
            return ToolResult.From(new{window,frame=Mcp.Num(result,"frame"),time=Mcp.Dbl(result,"time")},image);
        }
        if(action=="logic")return Detail(await editor.Invoke("server_logic_get",new {},stop));

        var current=await editor.State(stop);
        int revision=Mcp.Num(current,"version")??throw Bad("请刷新模拟器后读取工程版本。");
        if(action=="package")
        {
            if(Mcp.Num(args,"revision")!=revision)throw Bad("请先 inspect 并提供最新工程 revision。");
            Check();
            return await StudioTransfer.Package(editor,revision,stop);
        }
        var storage=Body(current,"storage");
        string? path=Mcp.Str(storage,"path");
        bool dirty=SimulatorWindow.Dirty(current);
        if(action is "open" or "preview"&&file!=null&&!string.Equals(file,path,StringComparison.OrdinalIgnoreCase))action="load";
        if(action=="export")
            return await SimulatorExchange.Export(editor,args,revision,Check,stop);
        if(action is "new" or "load" or "close" or "save" or "patch" or "configure" or "import" or "testLogic")
        {
            if(!manual&&Mcp.Num(args,"revision")!=revision && !(action=="load" && Mcp.Str(args,"action") is "open" or "preview"&&string.IsNullOrEmpty(path)&&!dirty))
                throw Bad("工程版本已变化，请先 inspect 并提交最新 revision。");
            if(dirty&&action is "new" or "load" or "close" or "import")
                throw Bad("当前工程有未保存的修改，请先保存或在编辑器中手动处理。");
            Check();
            switch(action)
            {
                case "testLogic":return Detail(await editor.Invoke("server_logic_test",new {expectedRevision=revision},stop));
                case "import":await SimulatorExchange.Import(editor,file,revision,Check,stop);break;
                case "close":editor.Close();return ToolResult.From(new{closed=true});
                case "load":await editor.Invoke("studio_load",new {path=file,expectedRevision=revision},stop);break;
                case "new":await editor.Invoke("project_open",new {expectedRevision=revision},stop);break;
                case "save":
                    string output=SimulatorFiles.Project(file??path,true);
                    string relative=SimulatorFiles.Relative(output);
                    if(File.Exists(output)&&!relative.Equals(path?.Replace('\\','/'),StringComparison.OrdinalIgnoreCase))
                        throw Bad("另存文件已存在，请换一个文件名。");
                    await editor.Invoke("project_save",new {path=relative,expectedRevision=revision},stop);break;
                case "patch":
                    var op=JsonNode.Parse(Body(args,"change").GetRawText())!.AsObject();
                    if(op["op"]?.ToString() is not {Length:>0} cmd || !SimulatorExchange.Patches.Contains(cmd))
                        throw Bad("不支持该工程修改，请用 schema 查看 studio_patch 允许的 change.op。");
                    op["expectedRevision"]=revision;
                    await editor.Invoke("studio_patch",new {op},stop);break;
                case "configure":
                    await editor.Invoke("server_logic_patch",new {expectedRevision=revision,changes=Body(args,"change")},stop);break;
            }
            current=await editor.State(stop);
        }
        if(preview)
        {
            Check();
            if(file!=null&&!string.Equals(Mcp.Str(Body(current,"storage"),"path")?.Replace('\\','/'),file,StringComparison.OrdinalIgnoreCase))
                throw Bad("打开的工程与所选文件不一致。");
            await editor.StartVisiblePlay(stop);
        }
        if(Mcp.Flag(args,"detail")==true)return Detail(current);
        var nodes=current.TryGetProperty("tree",out var tree)&&tree.ValueKind==JsonValueKind.Array?tree.EnumerateArray().ToArray():[];
        return ToolResult.From(new{window,visiblePlay=preview?true:(bool?)null,version=editor.Version,revision=Mcp.Num(current,"version"),dirty=SimulatorWindow.Dirty(current),
            path=Mcp.Str(Body(current,"storage"),"path"),canvas=Mcp.Str(current,"canvasId"),selected=Mcp.Str(current,"selectedId"),
            asset=Mcp.Str(Body(current,"asset"),"type"),nodeCount=nodes.Length,
            nodes=nodes.Take(180).Select(x=>new {id=Mcp.Str(x,"id"),name=Mcp.Str(x,"name"),kind=Mcp.Str(x,"kind"),
                parent=Mcp.Str(x,"parentId"),guid=Mcp.Num(x,"guid")})});
    }

    internal static ToolResult Detail(JsonElement data)
    {
        var json=data.GetRawText();
        if(json.Length>3_000_000)throw Bad("回执过大，请改用简要检查或单帧图片。");
        return new(json);
    }
    private static string? FindImage(JsonElement result)
    {
        if(result.ValueKind==JsonValueKind.String&&result.GetString() is { } s)
        {
            if(s.StartsWith("data:image/png;base64,",StringComparison.Ordinal))s=s[22..];
            if(s.StartsWith("iVBORw0KGgo",StringComparison.Ordinal)&&s.Length<10000000)return s;
        }
        if(result.ValueKind==JsonValueKind.Object)
            foreach(var x in result.EnumerateObject())if(FindImage(x.Value) is { } img)return img;
        if(result.ValueKind==JsonValueKind.Array)
            foreach(var x in result.EnumerateArray())if(FindImage(x) is { } img)return img;
        return null;
    }
}
