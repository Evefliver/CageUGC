using System.Drawing;
using System.IO;
using System.Text.Json;
using CageUGC;

internal static partial class StudioTests
{
    private static async Task Resolution(Action<bool,string> check, Action<Action,string,string> reject)
    {
        foreach(int width in new[]{1280,1600,1920,2560,3200,3840})
        {
            var screen=new Rectangle(0,0,width,width*9/16);
            var work=screen with {Height=screen.Height-48};
            var plan=GameDisplay.Fit(0,screen,work);
            check(plan.Height+42<=work.Height && plan.Width+20<=width && plan.Width*9==plan.Height*16 &&
                plan.Width>=(width switch {1280=>1024,1600=>1360,1920=>1600,2560=>2304,_=>2560}),$"Fit title/taskbar {width}");
            var explicitPlan=GameDisplay.Fit(1280,screen,work);
            check(explicitPlan.Width<=1280 && explicitPlan.Limited==(explicitPlan.Width<1280),"explicit resolution is an upper bound");
        }
        reject(()=>GameDisplay.Fit(0,new(0,0,800,600),new(0,0,800,550)),"CG205","reject clipped desktop");
        reject(()=>(new Settings{GameWidth=-1}).Validate(),"CG401","invalid game resolution");
        reject(()=>DesktopFrames.DetailZoom(J(new{zoom=3})),"CG304","zoom requires a crop");
        reject(()=>DesktopFrames.DetailZoom(J(new{zoom=9,region=new[]{0,0,1,1}})),"CG113","zoom over limit");
        var area=new Rectangle(0,0,1600,900);
        Task<WindowCapture.NativeGrab> Grab(string? w,CancellationToken s)
        {
            var raw=new Bitmap(1600,900);
            using(var draw=Graphics.FromImage(raw))draw.Clear(Color.ForestGreen);
            return Task.FromResult(new WindowCapture.NativeGrab{Image=new Bitmap(960,540),Detail=raw,Area=area,Frame=area,
                Client=area,Hwnd=(IntPtr)345,Pid=123,Foreground=true});
        }
        var detail=await DesktopFrames.ObserveCore(null,null,0,true,false,false,default,0,Grab,new(.2,.25,.1,.2),3);
        using var stream=new MemoryStream(Convert.FromBase64String(detail.Image!));
        using var tile=new Bitmap(stream);
        using var json=JsonDocument.Parse(detail.Text);
        var info=json.RootElement;
        check(tile.Width==480 && tile.Height==540 && tile.GetPixel(60,60).G>120 &&
            detail.Image!.StartsWith("iVBOR") && info.GetProperty("detail").GetProperty("x").GetInt32()==320,
            "lossless native detail from same capture");
        var token=DesktopFrames.Find(Mcp.Str(info,"frame"));
        check(token?.Width==960 && token.Height==540 && info.GetProperty("patch").GetProperty("x").GetInt32()==192,
            "zoom preserves the 960 action token and patch map");
        DesktopFrames.Invalidate("159");
    }
}
