using System.Windows;
using System.Windows.Controls;

namespace CageUGC;

internal static class SetupHelp
{
    private sealed record Example(string Label,string Goal,string Hint);
    private static readonly Example[] Examples=
    [
        new("安排分工","请帮我把一个 AI 安排做千星编辑，另一个做试玩。你负责调度，先检查已有成员和租约，再给我看配置方案，保留现有分工。","team"),
        new("接入会话","帮我接入已有 AI 会话。先看本机状态，告诉我还缺什么。只做配置和草稿，不发送任务。","ai"),
        new("开放 API","帮我接入一个只需要查询状态的本机程序。先确认程序名，按最小权限配置，最后核对是否启动。","extensions"),
        new("接入工具","帮我在 Cage 中接入外部工具。先确认来源和需要开放的具体功能，只开放我选的工具。","extensions"),
        new("排查问题","帮我检查 Cage 的连接和接入状态，找出影响当前操作的问题。先告诉我原因和修复影响，不要重置或注销。","desktop")
    ];
    internal static void Show(Window owner,string topic)
    {
        var dialog=Ui.Dialog(owner,"让 AI 帮我配置",610,414);
        var body=Ui.Page("让 AI 帮我配置","选一个例子，按实际需要改写，发给已连接 CageUGC 的 AI。");
        var picker=new ComboBox{ItemsSource=Examples,DisplayMemberPath=nameof(Example.Label),
            HorizontalAlignment=HorizontalAlignment.Left,MinWidth=158,Margin=new(0,0,0,12)};
        var text=Ui.Report();text.IsReadOnly=false;text.AcceptsReturn=true;text.TextWrapping=TextWrapping.Wrap;
        picker.SelectionChanged+=(_,_)=>{
            if(picker.SelectedItem is Example selected)
                text.Text=selected.Goal+"\n能用 Cage 工具办的请直接办。需要在界面操作时先说明，若已授权你使用电脑，可以代为填写。登录和授权让我自己确认。";
        };
        picker.SelectedItem=Examples.First(x=>x.Hint==topic);
        DockPanel.SetDock(picker,Dock.Top);body.Children.Add(picker);
        var footer=new DockPanel{Margin=new(0,12,0,0)};
        var copy=Ui.DialogButton("复制提示词",true);
        var tip=Ui.Style(new TextBlock{Text="不会自动发出。请勿在提示词里填写密码或密钥。",TextWrapping=TextWrapping.Wrap,
            Margin=new(0,0,10,0),VerticalAlignment=VerticalAlignment.Center},"Secondary");
        copy.Click+=(_,_)=>
        {
            if(string.IsNullOrWhiteSpace(text.Text))return;
            try{Clipboard.SetText(text.Text);tip.Text="已复制。粘贴到 AI 对话里即可。";}
            catch{tip.Text="暂时无法写入剪贴板，请选中文字后复制。";}
        };
        DockPanel.SetDock(copy,Dock.Right);
        footer.Children.Add(copy);footer.Children.Add(tip);
        DockPanel.SetDock(footer,Dock.Bottom);body.Children.Add(footer);body.Children.Add(text);
        dialog.Content=body;dialog.ShowDialog();
    }
}
