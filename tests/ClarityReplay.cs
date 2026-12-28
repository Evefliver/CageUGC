using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CageUGC;

internal static partial class GameReplay
{
    internal static async Task Clarity(string root)
    {
        var records=new List<object>();
        int failed=0;
        string[] icons=["关卡设置","界面控件组管理","主镜头管理","试玩","多人试玩","外围系统管理","货币与背包"];
        string[] list=["角色预览管理","计时器管理","关卡变量管理","预设点管理","背景音乐管理","资产导入导出管理",
            "装备数据管理","商店模板管理","高级数据管理","试玩临时数据管理","实体布设组管理","单位标签管理","路径管理"];
        string[] toolbar=["关卡设置","界面控件组管理","货币与背包","计时器管理","外围系统管理","实体布设组管理"];
        await LocalOcr.Warm(default);
        foreach(var version in new[]{"b08","b09"})
        foreach(var zone in new[]{"cards","list","toolbar"})
        {
            var filename=zone=="toolbar"?"dps-editor-raw":"dps-drawer-raw";
            var file=Path.Combine("artifacts","qa-120-studio",version,filename+".jpg");
            var path=Path.Combine(root,file);
            string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            using var image=new Bitmap(path);
            var view=new GameViewport(1,31,image.Width-2,image.Height-32,image.Width,image.Height,false);
            var region=zone switch { "cards"=>view.Region(35,70,170,160),
                "list"=>view.Region(37,232,171,291), _=>view.Region(90,23,660,22)};
            string[] expected=zone switch { "cards"=>icons,"list"=>list,_=>toolbar };
            foreach(var (engine,zoom) in new[]{("system",1),("system",3),("local",1),("local",3),("auto",0)})
            {
                var clock=Stopwatch.StartNew();
                var texts=await VisualText.Detect(image,region,"zh-CN",default,zoom,false,engine);
                var ms=clock.Elapsed.TotalMilliseconds;
                var labels=texts.Select(t=>t.Key).ToArray();
                var hits=expected.Where(term=>labels.Count(s=>s==term)==1).ToArray();
                bool required=version=="b09" && engine=="auto";
                bool passed=!required || hits.Length==expected.Length;
                if(!passed)failed++;
                records.Add(new{file,hash,zone,engine,zoom,region,ms,expected,hits,missed=expected.Except(hits),
                    extras=labels.Except(expected),labels,passed,required,width=image.Width-2,height=image.Height-32});
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new{preset="clarity",count=records.Count,failed,records},Store.Wire));
        if(failed>0)Environment.ExitCode=2;
    }
}
