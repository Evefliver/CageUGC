using System.Text.Json;
using static CageUGC.QxScene;

namespace CageUGC;

internal sealed partial class QxCommand
{
    internal static JsonElement FilenameBox(JsonElement dialog,int pid,string window)
    {
        if(Mcp.Num(dialog,"pid")!=pid || Mcp.Str(dialog,"window")!=window || Mcp.Flag(dialog,"foreground")!=true ||
           Mcp.Str(dialog,"title")!="导入存档")throw Invalid("前台不是该游戏进程的导入存档对话框。");
        var inputs=dialog.GetProperty("elements").EnumerateArray().Where(e=>Mcp.Str(e,"role")=="Edit" &&
            Mcp.Str(e,"id")=="1148" && Mcp.Str(e,"name")?.StartsWith("文件名",StringComparison.Ordinal)==true &&
            Mcp.Flag(e,"focused")==true && Mcp.Flag(e,"enabled")==true).ToArray();
        return inputs.Length==1?inputs[0]:throw Invalid("未确认唯一的文件名输入框，未提交。");
    }

    private async Task<ToolResult> ImportLevel()
    {
        if(Mcp.Flag(args,"allowImport")!=true)throw Invalid("仅在用户同意导入独立测试关后传 allowImport=true。");
        var receipt=StudioTransfer.Verify(Required(args,"job"),Required(args,"sha256"));
        if(File.Exists(Path.Combine(StudioTransfer.Root,receipt.Job,"submitted.txt")))throw Invalid("本次导入已提交，请核对存档卡片，勿重复。");
        if(receipt.Warnings>0 && Mcp.Flag(args,"acceptWarnings")!=true)
            throw Invalid("请先核对转换提示，接受限制后再传 acceptWarnings=true。");
        string file=StudioTransfer.PathOf(receipt);
        if(file.Length>245)throw Invalid("文件路径过长，请在原神的导入存档窗口手动选择。");
        using(var screen=await Scene())
        {
            if(screen.Page!=Archive||screen.Layout==null||screen.Sandbox)throw Invalid("请先用 cage_genshin_open page=my_qiyu 打开原神本地存档列表。");
            var visible=JsonSerializer.Deserialize<JsonElement>((await ArchiveGrid.List(window,settings.OcrLanguage,stop)).Text);
            if(visible.GetProperty("visible").EnumerateArray().Any(card=>ArchiveGrid.Same(Mcp.Str(card,"name")??"",receipt.Name)))
                throw Invalid("当前页已存在同名关卡，请核实，不重复导入。");
            await Click(screen,new Target("导入存档",screen.Layout.Point(686/960d,531/563d),"archive"));
        }
        string? dialog=null;
        for(int n=0;n<35 && dialog==null;n++)
        {
            await Task.Delay(120,stop);
            dialog=DesktopTools.Windows().FirstOrDefault(w=>w.Pid==pid&&w.Foreground&&w.Title=="导入存档")?.Window;
        }
        if(dialog==null)throw Invalid("未找到当前游戏的导入存档窗口，请核对画面。");
        async Task<JsonElement> Ui(object fields)=>await Task.Run(()=>JsonSerializer.SerializeToElement(
            ComputerUse.Handle(JsonSerializer.SerializeToElement(fields),allowed,stop),Store.Wire),stop);
        var state=await Ui(new{action="observe",window=dialog});
        var box=FilenameBox(state,pid,dialog);
        if(!string.IsNullOrEmpty(Mcp.Str(box,"value")))throw Invalid("文件名框已有内容，未覆盖。");
        await Ui(new{action="set_value",window=dialog,rev=Mcp.Num(state,"rev"),@ref=Mcp.Str(box,"ref"),value=file,returnState=false});
        var check=FilenameBox(await Ui(new{action="observe",window=dialog}),pid,dialog);
        if(Mcp.Str(check,"value")!=file||!DesktopTools.SameForeground(dialog,(uint)pid))throw Invalid("文件名或前台已变更，未提交。");
        StudioTransfer.Verify(receipt.Job,receipt.Sha256);
        DesktopProtection.Recheck.Value?.Invoke();
        string once=Path.Combine(StudioTransfer.Root,receipt.Job,"submitted.txt");
        using(var log=new FileStream(once,FileMode.CreateNew,FileAccess.Write))log.Write(System.Text.Encoding.UTF8.GetBytes(DateTimeOffset.UtcNow.ToString("O")));
        await DesktopTools.FlowInput(dialog,"key","Enter",0,0,0,stop,WindowCapture.VisibleArea(dialog));
        log.Add(new{action="submit",receipt.Name});
        for(int n=0;n<30;n++)
        {
            await Task.Delay(180,stop);
            if(!DesktopTools.SameForeground(window,(uint)pid))continue;
            try
            {
                var card=await ArchiveGrid.Find(window,receipt.Name,1,settings,stop);
                page=Archive;
                return Report(true,new{imported=true,archiveName=card.Card.Name,receipt.Job,receipt.Sha256,played=false,
                    next="用 cage_genshin_open page=editor 和 archiveName 进入，核对 verifiedArchive。仅经用户授权才调用 cage_qx action=playtest 和 allowTrialUpload=true。"});
            }
            catch(CageException e)when(e.Code=="CG352"){if(n>=4)break;}
        }
        return Report(false,new{imported=(bool?)null,receipt.Name,submitted=true,
            next="已提交一次，未确认新卡片。请用 archives 或查看画面，勿重复提交。"});
    }
}
