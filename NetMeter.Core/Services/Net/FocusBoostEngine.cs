namespace TrafficMonitor.Services.Net;

public sealed record FocusBoostSnapshot(
    string App,
    string? ExePath,
    double DownBps,
    double UpBps);

public sealed record FocusBoostResult(
    bool Active,
    string? ActiveApp,
    int ThrottledBackgroundCount,
    string Message);

/// <summary>
/// Eksklyuziv bitta ilova uchun NetLimiter / Net.Booster Fokus Kuchaytirgichi:
/// - Bir vaqtda FAQAT 1 ta ilova Boost holatida bo'lishi kafolatlanadi (App B yoqilsa App A avtomatik to'xtatiladi va oldingi cheklovlar tiklanadi).
/// - Tanlangan ilovadan barcha cheklov/bloklarni olib tashlaydi va Windows QoS DSCP-46 (eng yuqori ustuvorlik) beradi.
/// - Qolgan fon ilovalarini 12 KB/s ga vaqtincha cheklaydi, lekin ularning avvalgi foydalanuvchi LimitRule larini saqlab qo'yadi.
/// - O'chirilganda yoki dastur yopilganda barcha oldingi qoidalar va QoS DSCP toza tiklanadi!
/// </summary>
public sealed class FocusBoostEngine
{
    public const double BackgroundCapBps = 12_288; // 12 KB/s
    public const double SustainActivityThresholdBps = 16_384; // 16 KB/s

    private readonly Func<ITrafficBackend> _backendAccessor;
    private ITrafficBackend Backend => _backendAccessor();
    private readonly Func<string, (bool Ok, string Message)> _applyDscp;
    private readonly Action _clearDscp;
    private readonly object _lock = new();

    // Boost yoqilishidan oldingi asl qoida (null = oldin hech qanday LimitRule bo'lmagan)
    private readonly Dictionary<string, LimitRule?> _savedRules = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _throttledApps = new(StringComparer.OrdinalIgnoreCase);

    private string? _activeApp;
    private string _lastQosMessage = "";

    public string? ActiveApp
    {
        get { lock (_lock) return _activeApp; }
    }

    public int ThrottledBackgroundCount
    {
        get { lock (_lock) return _throttledApps.Count; }
    }

    public string LastQosMessage
    {
        get { lock (_lock) return _lastQosMessage; }
    }

    public event Action<string?>? StateChanged;

    public FocusBoostEngine(
        ITrafficBackend backend,
        Func<string, (bool Ok, string Message)>? applyDscp = null,
        Action? clearDscp = null)
        : this(() => backend ?? throw new ArgumentNullException(nameof(backend)), applyDscp, clearDscp)
    {
        if (backend == null) throw new ArgumentNullException(nameof(backend));
    }

    public FocusBoostEngine(
        Func<ITrafficBackend> backendAccessor,
        Func<string, (bool Ok, string Message)>? applyDscp = null,
        Action? clearDscp = null)
    {
        _backendAccessor = backendAccessor ?? throw new ArgumentNullException(nameof(backendAccessor));
        _applyDscp = applyDscp ?? NetBoosterService.ApplyAppDscpPriority;
        _clearDscp = clearDscp ?? NetBoosterService.ClearAppDscpPriority;
    }

    public bool IsBoosted(string? appName)
    {
        if (string.IsNullOrWhiteSpace(appName)) return false;
        lock (_lock)
            return _activeApp != null && _activeApp.Equals(appName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Bosilgan ilova allaqachon Boost da bo'lsa uni o'chiradi; boshqa ilova bo'lsa avvalgisini to'xtatib, yangisiga o'tkazadi.
    /// </summary>
    public FocusBoostResult ToggleBoost(
        string targetApp,
        IReadOnlyList<FocusBoostSnapshot> rows,
        IReadOnlyList<LimitRule> existingRules)
    {
        if (string.IsNullOrWhiteSpace(targetApp))
            return new FocusBoostResult(false, ActiveApp, ThrottledBackgroundCount, "Ilova tanlanmagan.");

        if (IsBoosted(targetApp))
            return StopBoost();

        return StartBoost(targetApp, rows, existingRules);
    }

    public FocusBoostResult StartBoost(
        string targetApp,
        IReadOnlyList<FocusBoostSnapshot> rows,
        IReadOnlyList<LimitRule> existingRules)
    {
        if (string.IsNullOrWhiteSpace(targetApp))
            return new FocusBoostResult(false, ActiveApp, ThrottledBackgroundCount, "Ilova tanlanmagan.");

        string cleanTarget = targetApp.Trim();

        // Eksklyuzivlik: boshqa ilova boost da bo'lsa avval to'liq tiklab to'xtatamiz!
        bool switched = ActiveApp != null;
        if (switched)
            StopBoostInternal(notify: false);

        // Almashishdan keyin tiklangan yangi asl qoidalarni backend dan qayta olamiz (eski 12 KB/s vaqtinchalik qoida saqlanib qolmasligi uchun!)
        IReadOnlyList<LimitRule> effectiveRules = switched
            ? (Backend.GetSnapshot().Rules ?? existingRules)
            : existingRules;

        var ruleMap = new Dictionary<string, LimitRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in effectiveRules)
            if (!string.IsNullOrWhiteSpace(r.App)) ruleMap[r.App] = r;

        // 1. Maqsadli ilovaning oldingi qoidasini eslab qolib, barcha cheklov/blokini olib tashlaymiz
        ruleMap.TryGetValue(cleanTarget, out var targetPrev);
        lock (_lock)
            _savedRules[cleanTarget] = CloneRule(targetPrev);

        if (targetPrev != null)
        {
            if (targetPrev.ManualBlock || targetPrev.BlockedPeriodKey != null)
                Backend.ManualUnblock(cleanTarget);
            Backend.RemoveRule(cleanTarget);
        }

        // 2. Windows QoS DSCP-46 (eng yuqori tarmoq ustuvorligi)
        var qos = _applyDscp(cleanTarget);

        // 3. Barcha fon ilovalarini 12 KB/s ga vaqtincha jilovlaymiz (himoyalangan tizim jarayonlari va bloklangan ilovalarga tegmaymiz)
        var toThrottle = new List<(string App, string ExePath)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { cleanTarget };

        foreach (var r in rows)
        {
            if (string.IsNullOrWhiteSpace(r.App) || !seen.Add(r.App)) continue;
            if (PacketShaper.ProtectedProcesses.Contains(r.App)) continue;

            ruleMap.TryGetValue(r.App, out var prev);
            // Foydalanuvchi ataylab bloklagan ilovani ochib yubormaslik uchun uni o'tkazib yuboramiz
            if (prev is { Enabled: true, ManualBlock: true }) continue;

            lock (_lock)
            {
                if (!_savedRules.ContainsKey(r.App))
                    _savedRules[r.App] = CloneRule(prev);
            }
            toThrottle.Add((r.App, r.ExePath ?? prev?.ExePath ?? ""));
        }

        foreach (var (appName, exePath) in toThrottle)
        {
            Backend.UpsertRule(new LimitRule
            {
                App = appName,
                ExePath = exePath,
                DownloadCapBps = BackgroundCapBps,
                UploadCapBps = BackgroundCapBps,
                Enabled = true
            });
            lock (_lock) _throttledApps.Add(appName);
        }

        int count;
        lock (_lock)
        {
            _activeApp = cleanTarget;
            _lastQosMessage = qos.Message;
            count = _throttledApps.Count;
        }

        StateChanged?.Invoke(cleanTarget);
        return new FocusBoostResult(
            true,
            cleanTarget,
            count,
            $"⚡ BOOSTER FAOL [{cleanTarget}] · {count} ta fon ilova 12 KB/s ga jilovlandi · {qos.Message}");
    }

    /// <summary>
    /// Har 2 soniyada ishlaydigan Sustain Watchdog: Boost vaqtida yangi uyg'ongan fon ilovalarini ham darhol 12 KB/s ga cheklaydi.
    /// </summary>
    public int SustainTick(IReadOnlyList<FocusBoostSnapshot> rows, IReadOnlyList<LimitRule> existingRules)
    {
        string? target;
        lock (_lock) target = _activeApp;
        if (string.IsNullOrEmpty(target)) return 0;

        var ruleMap = new Dictionary<string, LimitRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in existingRules)
            if (!string.IsNullOrWhiteSpace(r.App)) ruleMap[r.App] = r;

        int added = 0;
        foreach (var r in rows)
        {
            if (string.IsNullOrWhiteSpace(r.App)) continue;
            if (r.App.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
            if (PacketShaper.ProtectedProcesses.Contains(r.App)) continue;
            if ((r.DownBps + r.UpBps) <= SustainActivityThresholdBps) continue;

            bool already;
            lock (_lock) already = _throttledApps.Contains(r.App);
            if (already) continue;

            ruleMap.TryGetValue(r.App, out var prev);
            if (prev is { Enabled: true, ManualBlock: true }) continue;

            lock (_lock)
            {
                if (_activeApp == null || !_activeApp.Equals(target, StringComparison.OrdinalIgnoreCase))
                    return added;
                if (!_savedRules.ContainsKey(r.App))
                    _savedRules[r.App] = CloneRule(prev);
            }

            Backend.UpsertRule(new LimitRule
            {
                App = r.App,
                ExePath = r.ExePath ?? prev?.ExePath ?? "",
                DownloadCapBps = BackgroundCapBps,
                UploadCapBps = BackgroundCapBps,
                Enabled = true
            });

            lock (_lock) _throttledApps.Add(r.App);
            added++;
        }

        return added;
    }

    /// <summary>
    /// Foydalanuvchi Boost da turgan ilovaga o'zi qo'lda cheklov yoki blok qo'ysa, Boost ni xavfsiz to'xtatadi (lekin yangi qoidani o'chirmaydi).
    /// </summary>
    public void ReleaseIfTargetModified(string appName)
    {
        if (!IsBoosted(appName)) return;
        // Target ilova foydalanuvchi tomonidan yangi qoidaga o'tkazilgani uchun uning eski qoidasini qayta yozmaymiz
        lock (_lock) _savedRules.Remove(appName);
        StopBoost();
    }

    public FocusBoostResult StopBoost() => StopBoostInternal(notify: true);

    private FocusBoostResult StopBoostInternal(bool notify)
    {
        List<KeyValuePair<string, LimitRule?>> toRestore;
        string? prevApp;
        lock (_lock)
        {
            prevApp = _activeApp;
            toRestore = _savedRules.ToList();
            _savedRules.Clear();
            _throttledApps.Clear();
            _activeApp = null;
            _lastQosMessage = "";
        }

        if (prevApp != null || toRestore.Count > 0)
        {
            try { _clearDscp(); } catch { }
            foreach (var (appName, priorRule) in toRestore)
            {
                try
                {
                    if (priorRule != null)
                        Backend.UpsertRule(CloneRule(priorRule)!);
                    else
                        Backend.RemoveRule(appName);
                }
                catch { }
            }
        }

        if (notify)
            StateChanged?.Invoke(null);

        return new FocusBoostResult(
            false,
            null,
            0,
            prevApp != null
                ? $"Booster to'xtatildi ({prevApp}) — barcha oldingi cheklovlar va QoS holati tiklandi."
                : "Booster o'chiq.");
    }

    private static LimitRule? CloneRule(LimitRule? r) => r == null ? null : new LimitRule
    {
        App = r.App,
        ExePath = r.ExePath,
        Period = r.Period,
        QuotaBytes = r.QuotaBytes,
        DownloadCapBps = r.DownloadCapBps,
        UploadCapBps = r.UploadCapBps,
        Enabled = r.Enabled,
        BlockedPeriodKey = r.BlockedPeriodKey,
        ExpiresAt = r.ExpiresAt,
        ManualBlock = r.ManualBlock
    };
}
