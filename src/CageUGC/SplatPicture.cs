using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CageUGC;

internal sealed record SplatOptions(int Count=128,int Iterations=400,int Refine=180,int Batch=32,int Seed=73,
    int Height=900,double Bleed=5,bool FitCanvas=true,bool Capture=false,bool KeepText=false,
    string Engine="opt1-flash",string Focus="off",bool OriginalSize=true,int Redistribute=50,
    double Lr=1,double RefineTo=0.01,string? Reuse=null,string? Blur=null,int BlurMax=255,
    JsonElement? FocusMap=null)
{
    internal void Validate()
    {
        _=SplatPackages.Name(Engine);
        if(Engine!="opt1-pro"&&(Focus!="off"||FocusMap!=null))
            throw new CageException("CG584","关注配置仅适用于 opt1-pro（实验性）。");
        if(FocusMap!=null&&(Focus!="off"||FocusMap.Value.ValueKind!=JsonValueKind.Object))
            throw new CageException("CG584","请只指定一份关注配置。");
        if(!OriginalSize&&(FocusMap!=null||Focus is not ("auto" or "off")||Blur!=null))
            throw new CageException("CG584","使用手绘选区或模糊图时请选用原图尺寸。");
        if(Redistribute<0||!double.IsFinite(Lr)||Lr is <=0 or >100||!double.IsFinite(RefineTo)||RefineTo is <0 or >100||BlurMax is <0 or >65535)
            throw new CageException("CG584","请检查重分布间隔、学习率和模糊上限。");
        if(Count is <4 or >10000||Iterations is <1 or >6000||Refine is <0 or >6000||Seed<0||
            Batch is <1 or >128||Height is <32 or >3600||!double.IsFinite(Bleed)||Bleed is <0 or >8)
            throw new CageException("CG584","图元 4–10000 个，每帧 1–128 个，拟合 1–6000 轮，精修 0–6000 轮。高度 32–3600，扩边 0–8 像素。");
    }
}
internal sealed record SplatUnit(double[] Pos,double[] Size,double Rot,double[] Color,double[] Scale);

internal sealed record SplatPicture([property:JsonPropertyName("aspect_ratio")]double Aspect,
    double[] Background,SplatUnit[] Splats)
{
    internal static SplatPicture Read(string source)
    {
        if(new FileInfo(source).Length>4*1024*1024)throw Bad();
        SplatPicture? picture;
        try { picture=JsonSerializer.Deserialize<SplatPicture>(File.ReadAllBytes(source),Store.Wire); }
        catch(JsonException){throw Bad();}
        return (picture??throw Bad()).Validate();
    }
    private static CageException Bad()=>new("CG584","请使用 mw_splat 的图元 JSON，检查宽高比、颜色、坐标和缩放值。单次支持 1–10000 个图元。");
    internal SplatPicture Validate()
    {
        static bool Valid(double[]? v,int n,double min,double max)=>
            v?.Length==n && v.All(x=>double.IsFinite(x)&&x>=min&&x<=max);
        if(!double.IsFinite(Aspect)||Aspect is <0.02 or >50 || !Valid(Background,4,-.01,1.01) ||
            Splats is not {Length:>0 and <=10000} || Splats.Any(s=>s is null||!Valid(s.Pos,2,-25,25)||
            !Valid(s.Size,2,0,1_000_000)||!Valid(s.Scale,2,-100,100)||
            Math.Abs(s.Size[0]*s.Scale[0])>60||Math.Abs(s.Size[1]*s.Scale[1])>60||!double.IsFinite(s.Rot)||
            Math.Abs(s.Rot)>1e5||!Valid(s.Color,4,-.01,1.01)))throw Bad();
        return this;
    }

    // mw_splat stores normalized UV, counter-clockwise radians and premultiplied RGBA.
    internal static int[] Color(double[] c)=>Enumerable.Range(0,4).Select(i=>
        (int)Math.Clamp(255*(i==3 ? c[i] : c[3]<=0 ? 0 : c[i]/c[3]),0,255)).ToArray();

    internal string Lua(long template,SplatOptions options)
    {
        Validate();options.Validate();
        if(template is <=0 or >uint.MaxValue)throw Bad();
        double h=options.FitCanvas?Math.Min(options.Height,1600/Aspect):options.Height,w=h*Aspect;
        static string F(double x)=>x.ToString("0.####",CultureInfo.InvariantCulture);
        static string Scale(double x)=>x.ToString("0.##########",CultureInfo.InvariantCulture);
        var s=new StringBuilder();
        s.AppendLine("-- CageUGC / mw_splat · 若导入后编号变化，请同步替换图片模板索引。");
        s.AppendLine("local root = script.object");
        s.AppendLine("local rows, nextIndex = {}, 1");
        // Separate literal tables limit the constant count per Lua function.
        int i=0;
        foreach(var unit in Splats)
        {
            if(i%256==0)s.AppendLine("do\n  local function append()");
            double x=(unit.Pos[0]-.5)*w,y=(unit.Pos[1]-.5)*h;
            double dx=unit.Size[0]*w+options.Bleed/Math.Max(Math.Abs(unit.Scale[0]),.00001);
            double dy=unit.Size[1]*h+options.Bleed/Math.Max(Math.Abs(unit.Scale[1]),.00001);
            s.Append("    rows[").Append(++i).Append("] = {").Append(F(x)).Append(',').Append(F(y)).Append(',')
                .Append(F(dx)).Append(',').Append(F(dy)).Append(',').Append(F(unit.Rot*180/Math.PI)).Append(',')
                .AppendJoin(',',Color(unit.Color)).Append(',').Append(Scale(unit.Scale[0])).Append(',').Append(Scale(unit.Scale[1])).AppendLine("}");
            if(i%256==0||i==Splats.Length)s.AppendLine("  end\n  append()\nend");
        }
        s.AppendLine($$"""
            local function draw(v, source)
              local image = game.InstantiateClientUIControl({{template}}, root)
              image.anchoredPositionX = v[1]
              image.anchoredPositionY = v[2]
              image.sizeDeltaX = v[3]
              image.sizeDeltaY = v[4]
              image.localRotationZ = v[5]
              image.localScaleX = v[10]
              image.localScaleY = v[11]
              image:SetImage(Enum.ImageSource.StaticReference, source)
              image.imageColor = Color(v[6],v[7],v[8],v[9])
              image.imageType = Enum.ImageType.Stretch
              image.enableMask = false
              image.fillType = Enum.ImageFillType.Unused
            end

            function OnStart()
              nextIndex = 1
              draw({0,0,{{F(w)}},{{F(h)}},0,{{string.Join(',',Color(Background))}},1,1},100001)
              script:EnableUpdate(true)
            end

            function OnUpdate()
              local last = math.min(nextIndex + {{options.Batch-1}}, #rows)
              for n = nextIndex,last do draw(rows[n],106057) end
              nextIndex = last + 1
              if nextIndex > #rows then script:EnableUpdate(false) end
            end
            """);
        return s.ToString();
    }
}
