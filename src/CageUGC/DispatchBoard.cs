using System.Text.Json;
using System.Text.Json.Serialization;

namespace CageUGC;

// Scheduling is local. A recommendation or a handoff never sends a prompt,
// retries an action, changes a provider credential or grants a desktop lease.
internal static class DispatchBoard
{
    internal static readonly Dictionary<string,string> Areas=new()
    {
        ["auto"]="按内容判断",["edit"]="千星编辑",["playtest"]="试玩测试",["vision"]="图像识别",
        ["development"]="代码开发",["coordination"]="任务调度",["general"]="通用任务"
    };
    internal static readonly Dictionary<string,string> States=new()
    {
        ["queued"]="待处理",["working"]="进行中",["blocked"]="受阻",["handoff"]="待交接",
        ["failed"]="未通过",["done"]="已完成",["archived"]="已归档"
    };
    private static readonly (string Area,string[] Words)[] Keywords=
    [
        ("playtest",["试玩","跑酷","通关","战斗","测试关","回归","playtest","卡住","跳跃"]),
        ("vision",["识别","截图","文字框","图像","视觉","像素","ocr","定位按钮"]),
        ("edit",["千星","存档","元件","实体","节点图","布置","画布","控件","gia","gil"]),
        ("development",["开发","函数","代码","修复","编译","lua","python","typescript","bug","单元测试"]),
        ("coordination",["调度","租约","分派","交接","协调","排期","分配"])
    ];

    internal sealed record Route(string Area,string Provider,string Model,string Worker)
    {
        [JsonIgnore] public string Label=>string.Join("  ·  ",new[]{Areas.GetValueOrDefault(Area,Area),
            Provider.Length==0?"":Provider+" / "+Model,Worker}.Where(x=>x.Length>0));
        public override string ToString()=>Label;
    }
    internal sealed record Update(DateTimeOffset At,string Author,string State,int Progress,Route? Assignment,string Note);
    internal sealed record Card(string Key,int Revision,string Title,string Text,string Area,Update Current,Update[] History)
    {
        [JsonIgnore] public string Category=>Areas.GetValueOrDefault(Area,Area);
        [JsonIgnore] public string Progress=>Current.Progress+"%";
        [JsonIgnore] public string Status=>States.GetValueOrDefault(Current.State,Current.State);
        [JsonIgnore] public string Model=>Current.Assignment?.Model??"";
        [JsonIgnore] public string Worker=>Current.Assignment?.Worker??"";
    }
    internal sealed record Suggestion(Route Choice,int Score,string Reason);
    internal sealed record State(Route[] Routes,Card[] Tasks);
    private const int Limit=192;
    private const int MaxBytes=5*1024*1024;
    private static string Folder=>SharedWork.Root;
    private static string FileName=>Path.Combine(Folder,"tasks.json");
    private static CageException Invalid(string text)=>new("CG822",text);
    internal static bool Handles(string? action)=>action is "tasks" or "task_read" or "task_create" or
        "task_assign" or "task_update" or "task_suggest";
    internal static string Classify(string text,string? area)
    {
        if(area is not (null or "auto"))
            return Areas.ContainsKey(area)?area:throw Invalid("未知任务类别。先用 tasks 查询 areas。");
        return Keywords.Select(k=>(k.Area,Hits:k.Words.Count(w=>text.Contains(w,StringComparison.OrdinalIgnoreCase))))
            .Where(x=>x.Hits>0).OrderByDescending(x=>x.Hits).Select(x=>x.Area).FirstOrDefault()??"general";
    }
    internal static Suggestion[] Rank(State board,Card task,TeamOptions options,JsonElement lease=default,
        IEnumerable<CodeDesk.Conversation>? conversations=null)
    {
        var result=new List<Suggestion>();
        foreach(var route in board.Routes)
        {
            if(route.Area!=task.Area&&route.Area!="general")continue;
            if(route.Worker.Length>0&&(!options.Enabled||!options.Workers.ContainsKey(route.Worker)))continue;
            bool failed=task.Current.State is "failed" or "blocked" or "handoff";
            if(failed&&task.Current.Assignment is { } last&&route.Worker==last.Worker&&
                route.Provider==last.Provider&&route.Model==last.Model)continue;
            bool direct=route.Area==task.Area;
            int score=direct?100:30;
            var reasons=new List<string>{direct?"已设置该分工":"通用备选"};
            var related=board.Tasks.Where(q=>q.Key!=task.Key&&q.Area==task.Area&&q.Current.Assignment==route&&
                q.Current.State is "done" or "failed").OrderByDescending(q=>q.Current.At).Take(20).ToArray();
            int won=related.Count(q=>q.Current.State=="done");
            if(related.Length>0)
            {
                score+=(int)Math.Round(15*(won*2.0-related.Length)/(related.Length+2));
                reasons.Add($"近期同类完成 {won}/{related.Length}");
            }
            var active=board.Tasks.Count(q=>q.Key!=task.Key&&q.Current.State=="working"&&
                (route.Worker.Length>0?q.Worker==route.Worker:q.Current.Assignment==route));
            if(active>0){score-=Math.Min(active*20,60);reasons.Add($"{active} 项进行中");}
            if(route.Worker.Length>0&&lease.ValueKind==JsonValueKind.Object)
            {
                string state=CodeDeskPage.LeaseStatus(lease,route.Worker);
                score+=state switch{"持有中"=>24,"在线"=>16,"排队中"=>4,"离线"=>-60,_=>0};
                reasons.Add(state);
            }
            if(conversations!=null&&route.Model.Length>0)
            {
                var threads=conversations.Where(t=>Matches(t,route)).ToArray();
                if(threads.Length>0&&threads.All(t=>t.Status is "出错" or "已中断"))
                {
                    if(failed)continue;
                    score-=55;reasons.Add("最近会话有异常");
                }
                else if(threads.Any(t=>t.Status is "空闲" or "已完成")){score+=8;reasons.Add("有空闲会话");}
            }
            result.Add(new(route,score,string.Join("，",reasons)));
        }
        return result.OrderByDescending(s=>s.Score).ThenBy(s=>s.Choice.Label,StringComparer.Ordinal).ToArray();
    }
    internal static bool Matches(CodeDesk.Conversation thread,Route route)=>
        (route.Model.Length==0||thread.Provider==route.Provider&&thread.Model==route.Model)&&
        (route.Worker.Length==0||thread.Worker==route.Worker);
    private static string Field(string? text,int max,string label,bool optional=false)
    {
        string value=text?.Trim()??"";
        if(value.Length>max||!optional&&value.Length==0||value.Contains('\0'))throw Invalid($"请检查{label}，最多 {max} 字。");
        return value;
    }
    private static void ValidateRoute(Route r)
    {
        if(r.Area=="auto"||!Areas.ContainsKey(r.Area)||r.Provider.Length>120||r.Model.Length>180||
            (r.Worker.Length>0&&!TeamOptions.ValidName(r.Worker))||
            (r.Model.Length==0)!=(r.Provider.Length==0)||r.Model.Length==0&&r.Worker.Length==0||
            new[]{r.Model,r.Provider}.Any(v=>v!=v.Trim()||v.StartsWith('-')||v.StartsWith("sk-",StringComparison.OrdinalIgnoreCase)||v.Any(char.IsControl)))
            throw Invalid("分工需要工作 AI，或一组接入实例和模型名称。不要填写密钥。");
    }
    internal static Route NewRoute(string area,string provider,string model,string worker)
    {
        var r=new Route(area,provider.Trim(),model.Trim(),worker.Trim());
        ValidateRoute(r);
        return r;
    }
    private static bool Manager(CageActor a)=>a.Role is "single" or "operator" || a.Coordinator;
    private static bool Visible(Card c,CageActor a)=>Manager(a)||a.Role=="worker"&&c.Worker==a.Id;
    private static State Load()
    {
        if(!File.Exists(FileName))return new([],[]);
        try
        {
            if(new FileInfo(FileName).Length>MaxBytes||File.GetAttributes(FileName).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException();
            var board=JsonSerializer.Deserialize<State>(File.ReadAllBytes(FileName),Store.Wire)??throw new JsonException();
            if(board.Routes.Length>48||board.Tasks.Length>Limit||board.Tasks.Select(c=>c.Key).Distinct().Count()!=board.Tasks.Length||
                board.Tasks.Any(c=>c.History.Length>16||!States.ContainsKey(c.Current.State)||!Areas.ContainsKey(c.Area)||
                    c.Revision<1||c.Current.Progress is <0 or >100||string.IsNullOrWhiteSpace(c.Title)))throw new JsonException();
            foreach(var route in board.Routes)ValidateRoute(route);
            return board;
        }
        catch(Exception e) when(e is JsonException or InvalidDataException or NullReferenceException or IOException)
        {throw Invalid("任务看板不可读，已保留原文件，请先检查。");}
    }
    private static void Save(State next)
    {
        if(next.Tasks.Length>Limit||next.Routes.Length>48||JsonSerializer.SerializeToUtf8Bytes(next,Store.Wire).Length>MaxBytes)
            throw Invalid("任务看板容量已满，请先整理已归档任务或无用分工。");
        AtomicJson.Write(FileName,next);
    }
    private static IDisposable Acquire()
    {
        Directory.CreateDirectory(Folder);
        if(File.GetAttributes(Folder).HasFlag(FileAttributes.ReparsePoint))throw Invalid("共享目录不能是链接。");
        return DesktopProtection.Lock(Path.Combine(Folder,".tasks.lock"),"CG823","看板正在更新，请稍后再读。");
    }
    internal static State Read()
    {
        using var guard=Acquire();
        return Load();
    }
    internal static void Configure(Route route,bool remove,string? expectedRevision=null,CageActor? actor=null)
    {
        ValidateRoute(route);
        using var guard=Acquire();
        var data=Load();
        var current=TeamOptions.Load();
        if(actor!=null)current.Authenticate(actor);
        if(expectedRevision!=null&&current.Revision!=expectedRevision)throw Invalid("协作配置已改变，请重新读取。");
        if(remove){Save(data with {Routes=data.Routes.Where(x=>x!=route).ToArray()});return;}
        var team=current;
        if(route.Worker.Length>0&&(!team.Enabled||!team.Workers.ContainsKey(route.Worker)))
            throw Invalid("工作 AI 不存在，请重新选择。");
        if(!data.Routes.Contains(route))Save(data with {Routes=[..data.Routes,route]});
    }

    internal static object Run(CageActor actor,JsonElement args)
    {
        using var guard=Acquire();
        var team=TeamOptions.Load();
        team.Authenticate(actor);
        var board=Load();
        var (next,result)=Apply(board,team,actor,args);
        if(next!=board)
        {
            if(next.Tasks.Length>Limit)
            {
                var archive=next.Tasks.Where(c=>c.Current.State=="archived").OrderBy(c=>c.Current.At).FirstOrDefault();
                if(archive!=null)
                {
                    string folder=Path.Combine(Folder,"Archive");
                    Directory.CreateDirectory(folder);
                    if(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))throw Invalid("归档目录不能是链接。");
                    string file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".json");
                    using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        JsonSerializer.Serialize(output,archive,Store.Json);
                    next=next with{Tasks=next.Tasks.Where(c=>c.Key!=archive.Key).ToArray()};
                }
            }
            Save(next);
        }
        return result;
    }
    internal static (State Next,object Result) Apply(State board,TeamOptions team,CageActor actor,JsonElement args)
    {
        var now=DateTimeOffset.UtcNow;
        var action=Mcp.Str(args,"action");
        bool manager=Manager(actor);
        if(action=="tasks")
        {
            var page=board.Tasks.Where(c=>Visible(c,actor)&&(c.Current.State!="archived"||Mcp.Flag(args,"archived")==true))
                .OrderByDescending(c=>c.Current.At).Select(c=>new {c.Key,c.Title,c.Area,c.Revision,c.Current.State,c.Current.Progress,
                    c.Current.At,c.Current.Assignment}).ToArray();
            return(board,new {areas=Areas,states=States,tasks=page,routes=manager?board.Routes:null});
        }
        if(action=="task_create")
        {
            if(!manager)throw Invalid("仅调度者可创建和分配任务。");
            string title=Field(Mcp.Str(args,"title"),100,"标题"),text=Field(Mcp.Str(args,"text"),6500,"任务内容");
            var area=Classify(title+"\n"+text,Mcp.Str(args,"area"));
            var card=new Card(Guid.NewGuid().ToString("N"),1,title,text,area,new(now,actor.Id,"queued",0,null,""),[]);
            return(board with {Tasks=[..board.Tasks,card]},card);
        }
        var current=board.Tasks.SingleOrDefault(c=>c.Key==Mcp.Str(args,"key")&&Visible(c,actor))??
            throw Invalid("找不到可见的任务，请先刷新 tasks。");
        if(action=="task_read")return (board,current);
        if(action=="task_suggest"&&manager)
            return (board,new{current.Key,current.Revision,current.Area,suggestions=Rank(board,current,team),
                note="只按本地分工与历史排序。尚未分派、调用模型或取得桌面租约。"});
        if(Mcp.Num(args,"revision")!=current.Revision)throw new CageException("CG821","任务已更新，请先读取最新 revision。");
        var old=current.Current;
        if(old.State=="archived")throw Invalid("已归档任务只读。");
        Route? assignment=old.Assignment;
        int progress=old.Progress;
        string status;
        string note=Field(Mcp.Str(args,"note"),1000,"交接备注",true);
        if(action=="task_assign"&&manager)
        {
            string to=Mcp.Str(args,"to")??"";
            string model=Mcp.Str(args,"model")??"",provider=Mcp.Str(args,"provider")??"";
            if(to.Length!=0&&(!team.Enabled||!team.Workers.ContainsKey(to)))throw Invalid("请选择当前已登记的工作 AI。");
            assignment=board.Routes.FirstOrDefault(r=>r.Area==current.Area&&r.Provider==provider&&r.Model==model&&r.Worker==to)
                ??board.Routes.FirstOrDefault(r=>r.Area=="general"&&r.Provider==provider&&r.Model==model&&r.Worker==to);
            if(assignment==null&&model==""&&provider==""&&to.Length!=0)assignment=NewRoute(current.Area,"","",to);
            if(assignment==null)throw Invalid("请先在任务看板配置对应分工。");
            if(old.State=="done")throw Invalid("已完成的任务不能重新分派。");
            status=old.Assignment==null?"queued":"handoff";
            if(note.Length==0)note=old.Note;
        }
        else if(action=="task_update")
        {
            status=Field(Mcp.Str(args,"state"),16,"任务状态");
            if(!States.ContainsKey(status)||status=="archived"&&!manager)throw Invalid("任务状态不可用。");
            if(old.State=="done"&&status!="archived")throw Invalid("已完成任务仅可归档。");
            if(args.TryGetProperty("progress",out _)&&Mcp.Num(args,"progress") is not (>=0 and <=100))
                throw Invalid("进度应为 0–100 的整数。");
            progress=status=="done"?100:Mcp.Num(args,"progress")??progress;
            if(progress==100&&status is not ("done" or "archived"))throw Invalid("完成后请把状态设为 done。");
            if(note.Length==0)note=old.Note;
        }
        else throw Invalid("当前身份不能分配或更改这个任务。");
        var updated=current with {Revision=current.Revision+1,Current=new(now,actor.Id,status,progress,assignment,note),
            History=current.History.Append(old).TakeLast(16).ToArray()};
        return(board with{Tasks=board.Tasks.Select(c=>c==current?updated:c).ToArray()},updated);
    }
}
