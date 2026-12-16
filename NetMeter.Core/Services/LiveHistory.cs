namespace TrafficMonitor.Services;

/// <summary>Oxirgi 15 daqiqa (soniyada 1 o'lchov) tezlik tarixi. Faqat UI oqimidan foydalaniladi.</summary>
public sealed class LiveHistory
{
    public const int Capacity = 900;

    private readonly double[] _down = new double[Capacity];
    private readonly double[] _up = new double[Capacity];
    private int _count;
    private int _next;

    public int Count => _count;

    public void Add(double downBps, double upBps)
    {
        _down[_next] = downBps;
        _up[_next] = upBps;
        _next = (_next + 1) % Capacity;
        if (_count < Capacity) _count++;
    }

    /// <summary>Oxirgi <paramref name="n"/> ta o'lchov, eskisidan yangisiga qarab.</summary>
    public (double[] Down, double[] Up) Last(int n)
    {
        n = Math.Clamp(n, 0, _count);
        var d = new double[n];
        var u = new double[n];
        for (int i = 0; i < n; i++)
        {
            int idx = (_next - n + i + Capacity * 2) % Capacity;
            d[i] = _down[idx];
            u[i] = _up[idx];
        }
        return (d, u);
    }

    public (double Peak, double Average) Stats(int n, bool download)
    {
        var (d, u) = Last(n);
        double[] src = download ? d : u;
        if (src.Length == 0) return (0, 0);
        double peak = 0, sum = 0;
        foreach (double v in src) { if (v > peak) peak = v; sum += v; }
        return (peak, sum / src.Length);
    }
}
