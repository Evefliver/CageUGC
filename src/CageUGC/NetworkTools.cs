using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CageUGC;

internal static class NetworkTools
{
    private static readonly SemaphoreSlim CaptureGate = new(1, 1);
    private static readonly SemaphoreSlim AnalysisGate = new(1, 1);
    private static volatile CaptureState? capture;
    private static volatile CaptureResult? lastCapture;
    private sealed record CaptureState(string File, int Seconds, DateTimeOffset Started);
    private sealed record CaptureResult(string File, bool Completed, string? Error, DateTimeOffset Finished);
    internal sealed record Adapter(string Id, string Name, string Description, string State, string Type,
        string[] Ip, string[] Dns, string[] Gateway);
    internal sealed record EndpointRow(string Protocol, uint Pid, string Process, string Local, string? Remote, string? State);
    internal sealed record NetworkReport(int Session, bool AdaptersAreHostWide, Adapter[] Adapters, List<EndpointRow> Endpoints);
    internal static string Folder => Path.Combine(Store.Root, "Network");

    internal static NetworkReport Snapshot()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces()
            .Select(card =>
            {
                var config = card.GetIPProperties();
                return new Adapter(card.Id, card.Name, card.Description, card.OperationalStatus.ToString(),
                    card.NetworkInterfaceType.ToString(), config.UnicastAddresses.Select(ip => ip.Address.ToString()).ToArray(),
                    config.DnsAddresses.Select(ip => ip.ToString()).ToArray(),
                    config.GatewayAddresses.Select(ip => ip.Address.ToString()).ToArray());
            }).ToArray();
        var processes = new Dictionary<uint, string>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try { if (process.SessionId == Sessions.Current) processes[(uint)process.Id] = process.ProcessName; }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        var rows = new List<EndpointRow>();
        ReadSockets(2, false, processes, rows);
        ReadSockets(23, false, processes, rows);
        ReadSockets(2, true, processes, rows);
        ReadSockets(23, true, processes, rows);
        return new(Sessions.Current, true, interfaces, rows);
    }

    private static void ReadSockets(int family, bool udp, Dictionary<uint, string> processes, List<EndpointRow> rows)
    {
        bool ipv6 = family == 23;
        int stride = (ipv6, udp) switch { (true, true) => 28, (true, false) => 56, (false, true) => 12, _ => 24 };
        uint Query(IntPtr address, ref int size) => udp ? GetExtendedUdpTable(address, ref size, false, family, 1, 0)
            : GetExtendedTcpTable(address, ref size, false, family, 5, 0);
        int bytes = 0;
        _ = Query(IntPtr.Zero, ref bytes);
        for (int attempt = 0; attempt < 2 && bytes is >= 4 and <= 16 * 1024 * 1024; attempt++)
        {
            int allocated = bytes;
            IntPtr buffer = Marshal.AllocHGlobal(allocated);
            try
            {
                uint status = Query(buffer, ref bytes);
                if (status == 122) continue;
                if (status != 0) return;
                int count = Math.Clamp(Marshal.ReadInt32(buffer), 0, (allocated - 4) / stride);
                for (int index = 0; index < count && rows.Count < 300; index++)
                {
                    IntPtr row = IntPtr.Add(buffer, 4 + index * stride);
                    uint pid = (uint)Marshal.ReadInt32(row, stride - 4);
                    if (!processes.TryGetValue(pid, out string? name)) continue;
                    int localOffset = !ipv6 && !udp ? 4 : 0;
                    string local = Endpoint(row, localOffset, ipv6);
                    string? remote = udp ? null : Endpoint(row, ipv6 ? 24 : 12, ipv6);
                    string? state = udp ? null : ((TcpState)Marshal.ReadInt32(row, ipv6 ? 48 : 0)).ToString();
                    rows.Add(new((udp ? "UDP" : "TCP") + (ipv6 ? "6" : "4"), pid, name, local, remote, state));
                }
                return;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    private static string Endpoint(IntPtr row, int offset, bool ipv6)
    {
        byte[] ip = new byte[ipv6 ? 16 : 4];
        Marshal.Copy(IntPtr.Add(row, offset), ip, 0, ip.Length);
        int port = (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(row, offset + (ipv6 ? 20 : 4)));
        IPAddress address = ipv6 ? new(ip, (uint)Marshal.ReadInt32(row, offset + 16)) : new(ip);
        return new IPEndPoint(address, port).ToString();
    }

    internal static string? Find(Settings settings, string tool)
    {
        string[] folders = settings.Wireshark.Length > 0 ? [Store.Resolve(settings.Wireshark)] :
            [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Wireshark"),
             Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Wireshark")];
        return folders.Select(folder => Path.Combine(folder, tool + ".exe")).FirstOrDefault(File.Exists);
    }

    internal static object Status()
    {
        Directory.CreateDirectory(Folder);
        var files = new DirectoryInfo(Folder).EnumerateFiles().Where(IsCapture).OrderByDescending(file => file.LastWriteTimeUtc)
            .Take(40).Select(file => new { file.Name, bytes = file.Length, updated = file.LastWriteTimeUtc }).ToArray();
        return new { capture, lastCapture, files };
    }

    internal static async Task<string[]> Interfaces(Settings settings, CancellationToken stop)
    {
        string dumpcap = Find(settings, "dumpcap") ?? throw Missing();
        string stdout = await Run(dumpcap, ["-D"], 5, stop);
        return stdout.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    internal static async Task<object> StartCapture(Settings settings, int seconds, CancellationToken stop)
    {
        Sessions.RequireInteractive();
        string device = settings.CaptureInterface;
        if (device.Length == 0)
            throw new CageException("CG704", "请先在 CageUGC 设置内指定专用于此测试环境的 Npcap 适配器。");
        if (seconds is < 3 or > 60)
            throw new CageException("CG704", "抓包时长应在 3 到 60 秒之间。");
        var interfaces = await Interfaces(settings, stop);
        if (!interfaces.Any(line =>
                line[(line.IndexOf(' ') + 1)..].StartsWith(device, StringComparison.OrdinalIgnoreCase)))
            throw new CageException("CG704", "Npcap 未列出所指定的网卡。");
        string dumpcap = Find(settings, "dumpcap") ?? throw Missing();
        if (!CaptureGate.Wait(0)) throw new CageException("CG705", "已有一个抓包任务。");
        try
        {
            Directory.CreateDirectory(Folder);
            if (new DirectoryInfo(Folder).EnumerateFiles().Where(IsCapture).Take(100).Sum(file => file.Length) > 512L * 1024 * 1024)
                throw new CageException("CG705", "抓包目录超过 512 MiB。请移出已有记录。");
            string file = $"cage-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.pcapng";
            var job = new CaptureState(file, seconds, DateTimeOffset.Now);
            capture = job;
            _ = FinishCapture(dumpcap, device, settings.CaptureFilter, job);
            return job;
        }
        catch { CaptureGate.Release(); throw; }
    }

    private static async Task FinishCapture(string dumpcap, string device, string filter, CaptureState job)
    {
        try
        {
            List<string> args = ["-q", "-p", "-s", "256", "-i", device, "-a", $"duration:{job.Seconds}",
                "-a", "filesize:32768", "-w", Path.Combine(Folder, job.File)];
            if (!string.IsNullOrWhiteSpace(filter)) { args.Add("-f"); args.Add(filter); }
            await Run(dumpcap, args, job.Seconds + 8, CancellationToken.None);
            lastCapture = new(job.File, true, null, DateTimeOffset.Now);
            Store.Log("info", "CG700", $"抓包已保存 {job.File}。");
        }
        catch (Exception error)
        {
            var failure = CageException.From(error, "CG705");
            lastCapture = new(job.File, false, failure.Display, DateTimeOffset.Now);
            Store.Log("error", failure.Code, failure.Message);
        }
        finally { capture = null; CaptureGate.Release(); }
    }

    internal static async Task<object> Analyze(Settings settings, string path, string filter, CancellationToken stop)
    {
        var file = new FileInfo(path);
        if (!file.Exists || !IsCapture(file) || file.Length > 64L * 1024 * 1024 ||
            file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new CageException("CG702", "请输入不超过 64 MiB 的 PCAP 或 PCAPNG 文件。");
        if (filter.Length > 400 || filter.Any(char.IsControl)) throw new CageException("CG702", "显示过滤器无效。");
        if (!await AnalysisGate.WaitAsync(0, stop)) throw new CageException("CG705", "另一个分析正在运行。");
        try
        {
            string? tshark = Find(settings, "tshark");
            object stats;
            try { stats = await Task.Run(() => PacketSummary.Read(file.FullName, stop), stop); }
            catch (EndOfStreamException error) { throw new CageException("CG702", "抓包文件不完整。", error); }
            if (tshark is null) return new { stats, tshark = false, detail = "配置 Wireshark 可添加协议、字段和显示过滤。" };
            var args = new List<string> { "-n", "-r", file.FullName, "-c", "1000", "-T", "fields",
                "-E", "separator=/t", "-e", "frame.number", "-e", "frame.time_relative",
                "-e", "ip.src", "-e", "ipv6.src", "-e", "ip.dst", "-e", "ipv6.dst",
                "-e", "_ws.col.Protocol", "-e", "frame.len" };
            if (filter.Length > 0) { args.Add("-Y"); args.Add(filter); }
            string output = await Run(tshark, args, 10, stop);
            return new { stats, tshark = true, preview = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(120).ToArray(),
                columns = new[] { "number", "seconds", "ipv4Source", "ipv6Source", "ipv4Destination", "ipv6Destination", "protocol", "length" } };
        }
        finally { AnalysisGate.Release(); }
    }

    internal static object OpenAnalyzer(Settings settings, string path)
    {
        Sessions.RequireInteractive();
        string analyzer = Find(settings, "Wireshark") ?? throw Missing();
        if (!IsCapture(new FileInfo(path)) || !File.Exists(path)) throw new CageException("CG702", "未找到抓包文件。");
        var start = new ProcessStartInfo(analyzer) { UseShellExecute = false };
        start.ArgumentList.Add("-r");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add("-n");
        using var process = Process.Start(start) ?? throw new CageException("CG703", "Windows 没有启动 Wireshark。");
        return new { pid = process.Id, session = Sessions.Current };
    }

    internal static bool ValidInterface(string value) => Regex.IsMatch(value,
        @"^\\Device\\NPF_\{[a-fA-F0-9-]{36}\}$", RegexOptions.CultureInvariant);

    private static bool IsCapture(FileInfo file) =>
        file.Extension.Equals(".pcap", StringComparison.OrdinalIgnoreCase) ||
        file.Extension.Equals(".pcapng", StringComparison.OrdinalIgnoreCase);

    private static CageException Missing() => new("CG701", "未找到 Wireshark 工具。请在设置中指定现有 Wireshark 安装目录。");

    private static async Task<string> Run(string file, IEnumerable<string> args, int seconds, CancellationToken stop)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new CageException("CG703", "无法启动 Wireshark 命令行工具。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            string output = await stdout;
            string error = await stderr;
            if (process.ExitCode != 0)
                throw new CageException("CG703", $"Wireshark 工具返回 {process.ExitCode}。{error[..Math.Min(300, error.Length)].Trim()}");
            return output;
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
            stop.ThrowIfCancellationRequested();
            throw new CageException("CG703", "Wireshark 工具执行超时。");
        }
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);
}
