using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TrafficMonitor.Services.Net;

/// <summary>Jarayonlarni to'xtatish/davom ettirish (testlarda soxta nusxa bilan almashtiriladi).</summary>
public interface IProcessController
{
    IReadOnlyList<int> FindPids(string app);
    bool Suspend(int pid);
    bool Resume(int pid);
}

/// <summary>Hech qachon cheklanmasligi (to'xtatilmasligi) kerak bo'lgan tizim va xavfsizlik jarayonlari.</summary>
public static class ProtectedProcesses
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "system idle", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsm",
        "svchost", "dwm", "explorer", "fontdrvhost", "sihost", "taskhostw", "ctfmon", "conhost", "audiodg", "spoolsv",
        "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray", "searchhost", "searchindexer",
        "startmenuexperiencehost", "shellexperiencehost", "textinputhost", "runtimebroker", "applicationframehost",
        "taskmgr", "netmeter", "wudfhost", "dllhost", "backgroundtaskhost", "smartscreen"
    };

    public static bool IsProtected(string app) => Names.Contains(app);
}

/// <summary>
/// Yuklab olish tezligini TAXMINAN cheklaydi (drayversiz): ilova belgilangan tezlikdan ko'p qabul qilsa, uni juda qisqa (maks. 400 ms)
/// muddatga to'xtatib turadi; TCP oqimi sekinlashadi. Token-bucket hisobi. Himoyalangan tizim jarayonlari hech qachon to'xtatilmaydi.
/// Oyna bir lahzaga qotishi mumkin: bu eksperimental imkoniyat.
/// </summary>
public sealed class DownloadThrottler
{
    public const int MaxPauseMs = 400;
    public const double MinCapBps = 8 * 1024;
    private const double MinPauseMs = 30;

    private sealed class State
    {
        public double CapBps;
        public long LastTotal;
        public double Tokens;
        public DateTime Last;
        public DateTime ResumeAt;
        public List<int> Paused = new();
    }

    private readonly IProcessController _pc;
    private readonly Func<string, long> _totalDown;
    private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public DownloadThrottler(IProcessController pc, Func<string, long> totalDown)
    {
        _pc = pc;
        _totalDown = totalDown;
    }

    public bool HasCaps { get { lock (_lock) return _states.Count > 0; } }

    /// <summary>Cheklangan ilovalar (nom -> bayt/s). Ro'yxatdan chiqarilgan ilovalar darhol davom ettiriladi.</summary>
    public void SetCaps(IReadOnlyDictionary<string, double> caps, DateTime now)
    {
        lock (_lock)
        {
            foreach (var gone in _states.Keys.Where(k => !caps.ContainsKey(k) || caps[k] < MinCapBps || ProtectedProcesses.IsProtected(k)).ToList())
            {
                ResumeState(_states[gone]);
                _states.Remove(gone);
            }
            foreach (var (app, cap) in caps)
            {
                if (cap < MinCapBps || ProtectedProcesses.IsProtected(app)) continue;
                if (!_states.TryGetValue(app, out var st))
                {
                    _states[app] = st = new State { LastTotal = _totalDown(app), Last = now, ResumeAt = now };
                    st.Tokens = cap * 0.25;
                }
                st.CapBps = cap;
            }
        }
    }

    /// <summary>Bir qadam (har ~100 ms da chaqiriladi).</summary>
    public void Step(DateTime now)
    {
        lock (_lock)
        {
            foreach (var (app, st) in _states)
            {
                long total = _totalDown(app);
                long delta = Math.Max(0, total - st.LastTotal);
                st.LastTotal = total;
                double dt = Math.Max(0, (now - st.Last).TotalSeconds);
                st.Last = now;

                st.Tokens = Math.Min(st.Tokens + st.CapBps * dt, st.CapBps * 0.5) - delta;

                if (st.Paused.Count > 0 && now >= st.ResumeAt) ResumeState(st);

                if (st.Paused.Count == 0 && st.Tokens < 0)
                {
                    double pauseMs = Math.Min(MaxPauseMs, -st.Tokens / st.CapBps * 1000.0);
                    if (pauseMs < MinPauseMs) continue;
                    foreach (int pid in _pc.FindPids(app))
                        if (_pc.Suspend(pid)) st.Paused.Add(pid);
                    st.ResumeAt = now.AddMilliseconds(pauseMs);
                }
            }
        }
    }

    private void ResumeState(State st)
    {
        foreach (int pid in st.Paused) _pc.Resume(pid);
        st.Paused.Clear();
    }

    /// <summary>Hamma to'xtatilgan jarayonlarni davom ettiradi (dasturdan chiqishda va xatolikda majburiy).</summary>
    public void ResumeAll()
    {
        lock (_lock)
            foreach (var st in _states.Values) ResumeState(st);
    }
}

/// <summary>Windows: NtSuspendProcess / NtResumeProcess orqali jarayonni to'xtatish.</summary>
public sealed class WindowsProcessController : IProcessController
{
    private const uint ProcessSuspendResume = 0x0800;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr handle);

    public IReadOnlyList<int> FindPids(string app)
    {
        var ids = new List<int>();
        try
        {
            foreach (var p in Process.GetProcessesByName(app))
            {
                using (p) ids.Add(p.Id);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        return ids;
    }

    public bool Suspend(int pid) => Call(pid, NtSuspendProcess);
    public bool Resume(int pid) => Call(pid, NtResumeProcess);

    private static bool Call(int pid, Func<IntPtr, int> op)
    {
        IntPtr h = OpenProcess(ProcessSuspendResume, false, pid);
        if (h == IntPtr.Zero) return false;
        try { return op(h) == 0; }
        finally { CloseHandle(h); }
    }
}
