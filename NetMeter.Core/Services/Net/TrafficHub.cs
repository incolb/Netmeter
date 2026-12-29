using System.Collections.ObjectModel;
using System.ComponentModel;

namespace TrafficMonitor.Services.Net;

/// <summary>Real vaqt jadvalidagi bitta ilova qatori.</summary>
public sealed class AppLiveRow : INotifyPropertyChanged
{
    public string Name { get; }
    public string? Path { get; set; }
    public string Letter => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";

    private string _display = "";
    private object? _icon;
    private string _avatarColor = "#3B82F6";

    /// <summary>Foydalanuvchiga ko'rsatiladigan nom (fayl tavsifidan), bo'sh bo'lsa Name.</summary>
    public string Display { get => string.IsNullOrEmpty(_display) ? Name : _display; set => Set(ref _display, value, nameof(Display)); }
    /// <summary>Ilova ikonkasi (UI qatlamida ImageSource sifatida to'ldiriladi).</summary>
    public object? Icon { get => _icon; set => Set(ref _icon, value, nameof(Icon), nameof(NoIcon), nameof(IconSize)); }
    public bool NoIcon => _icon == null;
    /// <summary>Ikonka ko'rsatiladigan o'lcham (UI qatlami PixelWidth bo'yicha belgilaydi).</summary>
    public double IconSize { get => _iconSize; set => Set(ref _iconSize, value, nameof(IconSize)); }
    private double _iconSize = 28;
    public string AvatarColor { get => _avatarColor; set => Set(ref _avatarColor, value, nameof(AvatarColor)); }

    public const int HistoryCapacity = 45;

    private double _downBps, _upBps;
    private long _todayDown, _todayUp;
    private string _limitText = "";
    private bool _blocked;
    private double _downloadCapBps, _uploadCapBps;
    private bool _isBoosted;
    private int _graphTick;

    private readonly double[] _downRing = new double[HistoryCapacity];
    private readonly double[] _upRing = new double[HistoryCapacity];
    private int _ringHead;
    private int _ringCount;

    public AppLiveRow(string name, string? path)
    {
        Name = name;
        Path = path;
    }

    public double DownBps { get => _downBps; private set => Set(ref _downBps, value, nameof(DownBps)); }
    public double UpBps { get => _upBps; private set => Set(ref _upBps, value, nameof(UpBps)); }
    public long TodayDown { get => _todayDown; set => Set(ref _todayDown, value, nameof(TodayDown), nameof(TodayTotal)); }
    public long TodayUp { get => _todayUp; set => Set(ref _todayUp, value, nameof(TodayUp), nameof(TodayTotal)); }
    public long TodayTotal => _todayDown + _todayUp;
    public string LimitText { get => _limitText; set => Set(ref _limitText, value, nameof(LimitText)); }
    public bool Blocked { get => _blocked; set => Set(ref _blocked, value, nameof(Blocked)); }
    public double DownloadCapBps
    {
        get => _downloadCapBps;
        set
        {
            if (Math.Abs(_downloadCapBps - value) < 0.5) return;
            _downloadCapBps = value;
            Notify(nameof(DownloadCapBps), nameof(EffectiveCapBps), nameof(HasSpeedCap), nameof(CapBadgeText));
            BumpGraphTick();
        }
    }
    public double UploadCapBps
    {
        get => _uploadCapBps;
        set
        {
            if (Math.Abs(_uploadCapBps - value) < 0.5) return;
            _uploadCapBps = value;
            Notify(nameof(UploadCapBps), nameof(EffectiveCapBps), nameof(HasSpeedCap), nameof(CapBadgeText));
            BumpGraphTick();
        }
    }
    public double EffectiveCapBps => _downloadCapBps > 0 ? _downloadCapBps : _uploadCapBps;
    public bool HasSpeedCap => _downloadCapBps > 0 || _uploadCapBps > 0;
    public string CapBadgeText => LimiterGraphMath.FormatCapTag(_downloadCapBps, _uploadCapBps);

    /// <summary>Bir vaqtda faqat 1 ta ilova uchun faol bo'ladigan yashil NetLimiter Booster holati.</summary>
    public bool IsBoosted
    {
        get => _isBoosted;
        set
        {
            if (_isBoosted == value) return;
            _isBoosted = value;
            Notify(nameof(IsBoosted), nameof(BoostButtonLabel));
            BumpGraphTick();
        }
    }
    public string BoostButtonLabel => _isBoosted ? "⚡ FAOL" : "⚡ Boost";

    /// <summary>Har soniyalik jonli grafik yangilanish signali (UI sparkline chizuvchisi uchun).</summary>
    public int GraphTick { get => _graphTick; private set => Set(ref _graphTick, value, nameof(GraphTick)); }

    public int HistoryCount => _ringCount;

    public double Rate => _downBps + _upBps;

    public void UpdateRates(long downBytes, long upBytes, double seconds)
    {
        double d = seconds > 0 ? downBytes / seconds : 0;
        double u = seconds > 0 ? upBytes / seconds : 0;
        // yengil silliqlash: raqamlar "titrab" ketmasligi uchun
        DownBps = (_downBps * 0.4 + d * 0.6) < 1 ? 0 : _downBps * 0.4 + d * 0.6;
        UpBps = (_upBps * 0.4 + u * 0.6) < 1 ? 0 : _upBps * 0.4 + u * 0.6;
        AppendHistory(DownBps, UpBps);
    }

    public void SetRatesDirect(double downBps, double upBps)
    {
        DownBps = downBps < 1 ? 0 : downBps;
        UpBps = upBps < 1 ? 0 : upBps;
        AppendHistory(DownBps, UpBps);
    }

    private void AppendHistory(double downBps, double upBps)
    {
        _downRing[_ringHead] = downBps;
        _upRing[_ringHead] = upBps;
        _ringHead = (_ringHead + 1) % HistoryCapacity;
        if (_ringCount < HistoryCapacity) _ringCount++;
        BumpGraphTick();
    }

    /// <summary>So'nggi N ta nuqtani xronologik tartibda ajratilmasdan nusxalaydi (0 GC allocation).</summary>
    public int CopyHistory(double[] downDest, double[] upDest)
    {
        int n = Math.Min(_ringCount, Math.Min(downDest.Length, upDest.Length));
        if (n <= 0) return 0;
        int start = (_ringHead - n + HistoryCapacity) % HistoryCapacity;
        for (int i = 0; i < n; i++)
        {
            int idx = (start + i) % HistoryCapacity;
            downDest[i] = _downRing[idx];
            upDest[i] = _upRing[idx];
        }
        return n;
    }

    public (double[] Down, double[] Up) GetHistoryArrays()
    {
        int n = _ringCount;
        var d = new double[n];
        var u = new double[n];
        CopyHistory(d, u);
        return (d, u);
    }

    private void BumpGraphTick() => GraphTick = unchecked(_graphTick + 1);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params string[] names)
    {
        foreach (string n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    private void Set<T>(ref T field, T value, params string[] names)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Notify(names);
    }
}

/// <summary>
/// Har soniyada aggregator'dan yangi baytlarni oladi: saqlaydi, jonli jadvalni yangilaydi, cheklovlarni tekshiradi.
/// UI oqimidan chaqirilishi kerak (Rows ObservableCollection).
/// </summary>
public sealed class TrafficHub
{
    private readonly AppTrafficAggregator _agg;
    private readonly AppUsageStore _usage;
    private readonly LimitEngine _limits;
    private readonly Dictionary<string, AppLiveRow> _byName = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _day = DateTime.MinValue;
    private int _tick;
    private string? _boostedApp;

    public ObservableCollection<AppLiveRow> Rows { get; } = new();

    /// <summary>Hozirgi eksklyuziv Boost qilingan ilova nomi (bir vaqtda ko'pi bilan bitta).</summary>
    public string? BoostedApp => _boostedApp;

    /// <summary>Eksklyuziv Boost holatini barcha qatorlarda darhol sinxronlaydi (faqat 1 ta qator IsBoosted = true).</summary>
    public void SetBoostedApp(string? appName)
    {
        _boostedApp = string.IsNullOrWhiteSpace(appName) ? null : appName.Trim();
        foreach (var row in Rows)
            row.IsBoosted = _boostedApp != null && row.Name.Equals(_boostedApp, StringComparison.OrdinalIgnoreCase);
        Resort();
    }

    /// <summary>Yangi qator paydo bo'lganda yoki uning yo'li ma'lum bo'lganda (nom va ikonka to'ldirish uchun). UI oqimida chaqiriladi.</summary>
    public Action<AppLiveRow>? RowEnrich { get; set; }
    public AppUsageStore Usage => _usage;
    public LimitEngine Limits => _limits;

    /// <summary>Qatorlar tartibi har necha soniyada qayta tuziladi.</summary>
    public int ResortEvery { get; set; } = 3;

    public TrafficHub(AppTrafficAggregator agg, AppUsageStore usage, LimitEngine limits)
    {
        _agg = agg;
        _usage = usage;
        _limits = limits;
    }

    private AppLiveRow GetRow(string name, string? path)
    {
        bool changed = false;
        if (!_byName.TryGetValue(name, out var row))
        {
            row = new AppLiveRow(name, path);
            row.AvatarColor = AvatarPalette.ColorFor(name);
            _byName[name] = row;
            Rows.Add(row);
            changed = true;
        }
        if (path != null)
        {
            _usage.SetPath(name, path); // o'zgarmagan bo'lsa saqlovchi e'tibor bermaydi
            if (row.Path != path)
            {
                row.Path = path;
                changed = true;
            }
        }
        if (path == null && row.Path == null)
        {
            string? known = _usage.GetPath(name);
            if (known != null) { row.Path = known; changed = true; }
        }
        if (changed) RowEnrich?.Invoke(row);
        return row;
    }

    /// <summary>Bugungi saqlangan sarfni jadvalga yuklaydi (dastur qayta ishga tushsa ham oldingi hisob ko'rinadi).</summary>
    public void Seed(DateTime now)
    {
        _day = now.Date;
        var (apps, _) = _usage.Range(now.Date, now.Date);
        foreach (var a in apps)
        {
            var row = GetRow(a.Name, null);
            row.TodayDown = a.Down;
            row.TodayUp = a.Up;
        }
        foreach (var r in _limits.Rules) GetRow(r.App, r.ExePath); // cheklov qo'yilgan ilovalar jadvalda doim bo'lsin
        RefreshLimits(now);
    }

    public void Tick(DateTime now, double seconds = 1.0)
    {
        if (now.Date != _day) RollDay(now);

        var drain = _agg.Drain();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var a in drain.Apps)
        {
            var row = GetRow(a.App, a.Path);
            row.UpdateRates(a.Down, a.Up, seconds);
            row.TodayDown += a.Down;
            row.TodayUp += a.Up;
            seen.Add(a.App);
        }
        // Sayt qatorlari ilova va sayt jamlarini birga yozadi (ilova ikki marta sanalmasligi uchun faqat shu yerda)
        foreach (var s in drain.Sites) _usage.Add(now, s.App, s.Site, s.Down, s.Up);

        foreach (var row in Rows)
            if (!seen.Contains(row.Name)) row.UpdateRates(0, 0, seconds);

        _tick++;
        if (ResortEvery > 0 && _tick % ResortEvery == 0) Resort();
        if (_tick % 5 == 0) RefreshLimits(now);
        if (_tick % 30 == 0) _usage.Save();
    }

    private void RollDay(DateTime now)
    {
        _day = now.Date;
        foreach (var row in Rows) { row.TodayDown = 0; row.TodayUp = 0; }
    }

    private void RefreshLimits(DateTime now)
    {
        foreach (var row in Rows)
        {
            var rule = _limits.Find(row.Name);
            row.IsBoosted = _boostedApp != null && row.Name.Equals(_boostedApp, StringComparison.OrdinalIgnoreCase);
            if (rule == null)
            {
                row.LimitText = "";
                row.Blocked = false;
                row.DownloadCapBps = 0;
                row.UploadCapBps = 0;
                continue;
            }
            row.Blocked = rule.BlockedPeriodKey != null || (rule.Enabled && rule.ManualBlock);
            row.DownloadCapBps = rule.Enabled ? rule.DownloadCapBps : 0;
            row.UploadCapBps = rule.Enabled ? rule.UploadCapBps : 0;
            row.LimitText = DescribeLimit(rule, _limits.Used(rule, now), now);
        }
    }

    public static string DescribeLimit(LimitRule r, long used, DateTime? now = null)
    {
        var parts = new List<string>();
        if (r.QuotaBytes > 0) parts.Add($"{Format.Volume(used, StatsUnit.GB)} / {Format.Volume(r.QuotaBytes, StatsUnit.GB)}");
        if (r.DownloadCapBps > 0) parts.Add("▼ ≤ " + RateText(r.DownloadCapBps));
        if (r.UploadCapBps > 0) parts.Add("▲ ≤ " + RateText(r.UploadCapBps));
        if (now is DateTime n && LimitEngine.Remaining(r, n) is TimeSpan left)
            parts.Add("⏱ " + (left.TotalHours >= 1 ? $"{(int)left.TotalHours} h {left.Minutes} min" : $"{Math.Max(0, (int)Math.Ceiling(left.TotalMinutes))} min"));
        return string.Join("  ·  ", parts);
    }

    private static string RateText(double bytesPerSec)
    {
        var (v, u) = RateUnits.Best(bytesPerSec);
        return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " " + RateUnits.Label(u);
    }

    /// <summary>Boosted ilova eng yuqorida, keyin faol (tezligi bor) ilovalar, keyin bugungi sarf bo'yicha.</summary>
    private void Resort()
    {
        var desired = Rows.OrderByDescending(r => r.IsBoosted ? 1 : 0)
                          .ThenByDescending(r => r.Rate > 0 ? 1 : 0)
                          .ThenByDescending(r => r.Rate > 0 ? r.Rate : r.TodayTotal)
                          .ToList();
        for (int i = 0; i < desired.Count; i++)
        {
            int cur = Rows.IndexOf(desired[i]);
            if (cur != i) Rows.Move(cur, i);
        }
    }

    public void ApplyRuleChanged(DateTime now) => RefreshLimits(now);

    /// <summary>Statistika tozalangandan keyin jadvaldagi "bugun" ustunini ham nolga tushiradi.</summary>
    public void ResetToday()
    {
        foreach (var row in Rows) { row.TodayDown = 0; row.TodayUp = 0; }
    }

    /// <summary>RemotePipeBackend (NetMeter.Service) dan olingan jonli holat bilan jadvalni sinxronlaydi (UI oqimida).</summary>
    public void SyncFromSnapshot(BackendSnapshot snap)
    {
        var ruleMap = new Dictionary<string, LimitRule>(StringComparer.OrdinalIgnoreCase);
        if (snap.Rules != null)
        {
            foreach (var r in snap.Rules)
                if (!string.IsNullOrWhiteSpace(r.App)) ruleMap[r.App] = r;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in snap.Apps)
        {
            var row = GetRow(a.Name, a.Path);
            row.SetRatesDirect(a.DownBps, a.UpBps);
            row.TodayDown = a.TodayDown;
            row.TodayUp = a.TodayUp;
            row.LimitText = a.LimitText;
            row.Blocked = a.Blocked;
            if (ruleMap.TryGetValue(a.Name, out var rule) && rule.Enabled)
            {
                row.DownloadCapBps = rule.DownloadCapBps;
                row.UploadCapBps = rule.UploadCapBps;
            }
            else
            {
                row.DownloadCapBps = 0;
                row.UploadCapBps = 0;
            }
            row.IsBoosted = _boostedApp != null && row.Name.Equals(_boostedApp, StringComparison.OrdinalIgnoreCase);
            seen.Add(a.Name);
        }

        foreach (var row in Rows)
        {
            if (!seen.Contains(row.Name))
            {
                row.SetRatesDirect(0, 0);
                row.LimitText = "";
                row.Blocked = false;
                row.DownloadCapBps = 0;
                row.UploadCapBps = 0;
                row.IsBoosted = _boostedApp != null && row.Name.Equals(_boostedApp, StringComparison.OrdinalIgnoreCase);
            }
        }

        _tick++;
        if (ResortEvery > 0 && _tick % ResortEvery == 0) Resort();
    }
}
