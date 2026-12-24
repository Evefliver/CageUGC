using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace CageUGC;

/// <summary>
/// Removes Sogou Input Method components from this Windows child session and activates Microsoft Pinyin.
/// A child session inherits the signed-in user's default input method, so Windows loads Sogou TSF
/// components (SogouImeBroker, SogouCloud, SGTool) there. They misbehave in the restricted session and
/// raise errors when CageUGC sends simulated keyboard or mouse input. BetterUGC fixed the same problem
/// by continuously sweeping Sogou processes in its clone session and re-activating Microsoft Pinyin.
/// Only processes in the guarded session are touched; the console desktop is never affected.
/// </summary>
internal static class InputMethodGuard
{
    private static readonly string[] HostilePrefixes = ["Sogou", "SGTool"];
    private static readonly string[] HostilePathFragments = [@"\SogouInput\", @"\IME\SogouPY\"];
    private static readonly Guid ProfilesClass = new("33C53A50-F456-4884-B049-85FD643ECFED");
    private static readonly Guid KeyboardCategory = new("34745C63-B2F0-4784-8B67-5E12C8701A31");
    private static readonly Guid MicrosoftPinyin = new("81D4E9C9-1D3B-41BC-9E6C-4B40BF79E35E");
    private static readonly Guid SimplifiedChinesePinyin = new("FA550B04-5AD7-411F-A5AC-CA038EC515D7");
    private const uint TextService = 1;
    private const ushort ChineseSimplified = 0x0804;
    // TF_IPPMF_FORSESSION: activate the profile for all threads in this desktop (this child session only).
    private const uint ForSession = 0x20000000;

    private static int started;
    private static long killed;
    private static int restored;
    private static volatile bool active;

    internal static object Status() => new
    {
        running = active,
        killed = Interlocked.Read(ref killed),
        restored = Volatile.Read(ref restored)
    };

    internal static bool IsSogou(string name, string? path) =>
        HostilePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ||
        (path is not null && HostilePathFragments.Any(fragment => path.Contains(fragment, StringComparison.OrdinalIgnoreCase)));

    internal static bool InScope(int guardSession, int processSession) =>
        guardSession > 0 && guardSession == processSession && guardSession != Sessions.Console;

    /// <summary>Starts the per-session guard once. Safe to call from any worker startup path.</summary>
    internal static void Start(int session, CancellationToken stop)
    {
        if (session != Sessions.Current || !Sessions.IsWorkSession(session)) return;
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        active = true;
        Store.Log("info", "CG842", $"会话 {session} 输入法守卫已启动。");
        _ = Task.Run(() => LoopAsync(session, stop));
    }

    private static async Task LoopAsync(int session, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        bool first = true;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (session != Sessions.Current || !Sessions.IsWorkSession(session)) return;
                int removed = SweepOnce(session);
                if (removed > 0 || first)
                    await EnsureMicrosoftPinyinAsync().ConfigureAwait(false);
                first = false;
                int delay = clock.Elapsed < TimeSpan.FromSeconds(75) ? 700 : 4000;
                await Task.Delay(delay, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) { Store.Log("warning", "CG844", "输入法守卫停止：" + error.Message); }
        finally { active = false; }
    }

    /// <summary>
    /// Ends Sogou components of the guarded session only. Returns the number of terminated processes.
    /// </summary>
    internal static int SweepOnce(int session)
    {
        if (session != Sessions.Current || !Sessions.IsWorkSession(session)) return 0;
        int count = 0;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || process.SessionId != session) continue;
                    var name = process.ProcessName;
                    string? path = null;
                    try { path = process.MainModule?.FileName; }
                    catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { }
                    if (!IsSogou(name, path)) continue;
                    process.Kill(entireProcessTree: true);
                    Interlocked.Increment(ref killed);
                    count++;
                    Store.Log("info", "CG840", $"会话 {session} 已清理搜狗输入法组件 {name}（PID {process.Id}）。");
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or IOException or AggregateException)
                {
                    // A process can exit while being inspected, or be protected by another service.
                }
            }
        }
        return count;
    }

    private static async Task<bool> EnsureMicrosoftPinyinAsync()
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                CoreAsync().GetAwaiter().GetResult();
                completion.TrySetResult(true);
            }
            catch (Exception error) when (error is COMException or InvalidOperationException or TargetInvocationException)
            {
                Store.Log("warning", "CG843", $"输入法守卫未能切换到微软拼音：{error.Message}（0x{error.HResult:X8}）。");
                completion.TrySetResult(false);
            }
        })
        {
            IsBackground = true,
            Name = "CageUGC.InputMethod"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        bool ok = await completion.Task.ConfigureAwait(false);
        if (ok)
        {
            Interlocked.Increment(ref restored);
            Store.Log("info", "CG841", $"会话 {Sessions.Current} 输入法已确认为微软拼音。");
        }
        return ok;

        async Task CoreAsync()
        {
            Exception? last = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    await ActivateMicrosoftPinyinAsync().ConfigureAwait(false);
                    return;
                }
                catch (Exception error) when (error is COMException or InvalidOperationException)
                {
                    last = error;
                    await Task.Delay(250).ConfigureAwait(false);
                }
            }
            if (last != null) throw new InvalidOperationException(last.Message, last);
        }
    }

    private static async Task ActivateMicrosoftPinyinAsync()
    {
        var profiles = (IProfileManager)Activator.CreateInstance(Type.GetTypeFromCLSID(ProfilesClass, true)!)!;
        try
        {
            if (IsMicrosoftPinyinActive(profiles)) return;
            var result = profiles.ActivateProfile(TextService, ChineseSimplified, MicrosoftPinyin,
                SimplifiedChinesePinyin, IntPtr.Zero, ForSession);
            if (result == 1) throw new InvalidOperationException("当前用户未启用微软拼音。");
            Marshal.ThrowExceptionForHR(result);
            for (var attempt = 0; attempt < 20; attempt++)
            {
                if (IsMicrosoftPinyinActive(profiles)) return;
                await Task.Delay(150).ConfigureAwait(false);
            }
            throw new InvalidOperationException("Windows 尚未读回分身中的微软拼音。");
        }
        finally { Marshal.ReleaseComObject(profiles); }
    }

    private static bool IsMicrosoftPinyinActive(IProfileManager profiles) =>
        profiles.GetActiveProfile(KeyboardCategory, out var profile) == 0 &&
        profile.ClassId == MicrosoftPinyin && profile.ProfileId == SimplifiedChinesePinyin;

    [StructLayout(LayoutKind.Sequential)]
    private struct InputProfile
    {
        public uint ProfileType;
        public ushort Language;
        public Guid ClassId;
        public Guid ProfileId;
        public Guid Category;
        public IntPtr SubstituteLayout;
        public uint Capabilities;
        public IntPtr Layout;
        public uint Flags;
    }

    [ComImport, Guid("71C6E74C-0F28-11D8-A82A-00065B84435C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProfileManager
    {
        [PreserveSig] int ActivateProfile(uint type, ushort language, in Guid classId, in Guid profileId, IntPtr layout, uint flags);
        // Slots declared by ITfInputProcessorProfileMgr before GetActiveProfile.
        void DeactivateProfile();
        void GetProfile();
        void EnumProfiles();
        void ReleaseInputProcessor();
        void RegisterProfile();
        void UnregisterProfile();
        [PreserveSig] int GetActiveProfile(in Guid category, out InputProfile profile);
    }
}

