using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CageUGC;

internal sealed record Sample(double? Cpu, long RamMb, int Processes, double? MemoryLoad, bool Pressure);

internal sealed class Performance
{
    private Dictionary<int, TimeSpan> previous = [];
    private long previousTime;
    private int highSamples;
    internal Sample? Latest { get; private set; }

    internal Sample Read(int session, int threshold)
    {
        var current = new Dictionary<int, TimeSpan>();
        long ram = 0;
        int count = 0;
        double cpuMs = 0;
        long now = Stopwatch.GetTimestamp();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != session) continue;
                    count++;
                    ram += process.WorkingSet64;
                    // Keyed by PID only; reading StartTime for every process added a second
                    // process round-trip to each sample. A reuse resets the baseline when the
                    // reported CPU time is lower than the previous value for that PID.
                    TimeSpan cpu = process.TotalProcessorTime;
                    current[process.Id] = cpu;
                    if (previous.TryGetValue(process.Id, out var before) && cpu >= before)
                        cpuMs += Math.Max(0, (cpu - before).TotalMilliseconds);
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                { }
            }
        }
        double? cpuPercent = previousTime == 0 ? null : Math.Clamp(
            cpuMs / Math.Max(1, Stopwatch.GetElapsedTime(previousTime, now).TotalMilliseconds) /
            Math.Max(1, Environment.ProcessorCount) * 100, 0, 100);
        previous = current;
        previousTime = now;
        double? memoryPercent = SystemMemoryLoad();
        highSamples = cpuPercent >= threshold || memoryPercent >= 92 ? Math.Min(2, highSamples + 1) : 0;
        bool pressure = highSamples >= 2;
        if (pressure != (Latest?.Pressure ?? false))
            Store.Log("info", pressure ? "CG501" : "CG502", pressure ? "持续高负载，已降低采样频率并延长截图冷却。" : "负载恢复。");
        return Latest = new(cpuPercent, ram / (1024 * 1024), count, memoryPercent, pressure);
    }

    internal static double? SystemMemoryLoad()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) ? memory.Load : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
