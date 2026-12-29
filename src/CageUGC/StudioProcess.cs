using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CageUGC;

// A component belongs to one editor/job. Close the Windows job on normal exit
// and on crashes. No shell, shared npm profile, or inherited API credentials.
internal sealed class StudioProcess : IDisposable
{
    private readonly SafeFileHandle job;
    internal Process Child { get; }
    private int disposed;
    internal StudioProcess(string executable, string folder, IEnumerable<string> arguments, bool pipe = false,string? editorWorkspace=null)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardInput = pipe, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        if (pipe) info.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SystemRoot", "SystemDrive", "ProgramFiles", "ProgramFiles(x86)", "Path", "PATHEXT", "ComSpec",
            "TEMP", "TMP", "UserProfile", "APPDATA", "LOCALAPPDATA", "ProgramData", "WINDIR",
            "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "HOMEDRIVE", "HOMEPATH", "LANG"
        };
        foreach (var name in info.Environment.Keys.Where(x => !allowed.Contains(x)).ToArray()) info.Environment.Remove(name);
        if(editorWorkspace!=null)info.Environment["BETTERUGC_MCP_WORKSPACE"]=editorWorkspace;
        info.Environment["RUST_LOG"] = "info";
        info.Environment["NO_COLOR"] = "1";
        job = CreateJobObjectW(0, null);
        if (job.IsInvalid) throw new System.ComponentModel.Win32Exception();
        try
        {
            // JOBOBJECT_EXTENDED_LIMIT_INFORMATION on Windows x64.
            var limits = new byte[144];
            BitConverter.GetBytes(0x2000u).CopyTo(limits,16); // KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(job,9,limits,(uint)limits.Length))
                throw new System.ComponentModel.Win32Exception();
            Child = Process.Start(info) ?? throw new CageException("CG580", "无法启动本地组件。");
            if (!AssignProcessToJobObject(job, Child.Handle))
            {
                var problem = new System.ComponentModel.Win32Exception();
                try { if (!Child.HasExited) Child.Kill(true); } finally { Child.Dispose(); }
                throw problem;
            }
        }
        catch { job.Dispose(); throw; }
    }

    internal static async Task<string> Execute(string exe, string folder, string[] args, CancellationToken stop,
        int seconds = 90, IProgress<string>? progress = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var process = new StudioProcess(exe,folder,args);
        async Task<string> Drain(StreamReader reader)
        {
            var text = new StringBuilder();
            while(await reader.ReadLineAsync(limit.Token).ConfigureAwait(false) is { } line)
            {
                if (line.Length > 500) line = line[..500];
                if (text.Length > 4800) text.Remove(0,2400);
                text.AppendLine(line);
                progress?.Report(line);
            }
            return text.ToString();
        }
        var stdout = Drain(process.Child.StandardOutput);
        var stderr = Drain(process.Child.StandardError);
        try
        {
            await Task.WhenAll(process.Child.WaitForExitAsync(limit.Token),stdout,stderr).ConfigureAwait(false);
            string result = (await stdout) + (await stderr);
            if (process.Child.ExitCode != 0)
                throw new CageException("CG580", $"组件退出码 {process.Child.ExitCode} · {result[^Math.Min(520,result.Length)..].Trim()}");
            return result.Trim();
        }
        catch(OperationCanceledException) when (!stop.IsCancellationRequested)
        { throw new CageException("CG580","组件运行超时。本次任务已停止，可缩小图片、减少迭代或检查下载连接后重试。"); }
    }

    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        job.Dispose();
        try { Child.WaitForExit(450); } catch(InvalidOperationException) { }
        Child.Dispose();
    }
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attr,string? name);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool SetInformationJobObject(SafeFileHandle job,int kind,byte[] data,uint length);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool AssignProcessToJobObject(SafeFileHandle job,nint child);
}

internal sealed class SimulatorServer : IDisposable
{
    private static readonly HttpClient Local = new(new HttpClientHandler { UseProxy=false, AllowAutoRedirect=false })
        { Timeout=TimeSpan.FromSeconds(1.6),MaxResponseContentBufferSize=8192 };
    private readonly StudioProcess process;
    internal string Origin { get; }
    internal StudioVersion Version { get; }
    internal bool Alive => !process.Child.HasExited;
    private SimulatorServer(StudioVersion version,string projects,int port,string? file)
    {
        Version=version;
        Origin="http://127.0.0.1:"+port;
        List<string> args=[version.Web,"--host","127.0.0.1","--port",port.ToString(),"--workspace",projects];
        if(!string.IsNullOrEmpty(file))args.AddRange(["--file",file]);
        process=new(version.Node,version.DirectoryPath,args);
        process.Child.BeginErrorReadLine();
        process.Child.BeginOutputReadLine();
    }
    internal static async Task<SimulatorServer> Start(StudioVersion version,string projects,string? file,CancellationToken stop)
    {
        Directory.CreateDirectory(projects);
        int port;
        using(var listener=new TcpListener(IPAddress.Loopback,0))
        {
            listener.Start();
            port=((IPEndPoint)listener.LocalEndpoint).Port;
        }
        var server=new SimulatorServer(version,projects,port,file);
        try
        {
            var time=Stopwatch.StartNew();
            while(server.Alive && time.ElapsedMilliseconds<16000)
            {
                await Task.Delay(130,stop).ConfigureAwait(false);
                try
                {
                    using var result=await Local.GetAsync(server.Origin+"/health",stop).ConfigureAwait(false);
                    if(result.IsSuccessStatusCode && server.Alive) return server;
                }
                catch(Exception e) when(e is HttpRequestException or TaskCanceledException && !stop.IsCancellationRequested) { }
            }
            throw new CageException("CG581","模拟器启动检查没有通过。请检查组件版本、端口或工程目录。");
        }
        catch { server.Dispose();throw; }
    }
    internal async Task Probe(CancellationToken stop)
    {
        string html=await Local.GetStringAsync(Origin+"/editor",stop).ConfigureAwait(false);
        string script=await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(Version.Web)!,"public","editor.js"),stop).ConfigureAwait(false);
        if(!html.Contains("editor.js",StringComparison.OrdinalIgnoreCase)||
            new[]{"modelContext","registerTool","qxqy_project_open","qxqy_studio_get","qxqy_studio_patch",
                "qxqy_studio_play","data-quick-start-target"}.Any(key=>!script.Contains(key,StringComparison.Ordinal)))
            throw new CageException("CG581","新版网页编辑器接口与当前工作台不匹配，已取消更新。");
    }
    public void Dispose()=>process.Dispose();
}
