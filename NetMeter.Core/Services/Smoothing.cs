namespace TrafficMonitor.Services;

/// <summary>Burchakli chiziqni silliq egri chiziqqa aylantirish (Catmull-Rom spline -> kubik Bezier). WPFga bog'liq emas.</summary>
public static class Smoothing
{
    public readonly record struct Pt(double X, double Y);
    public readonly record struct Segment(Pt C1, Pt C2, Pt End);

    /// <summary>
    /// Har bir nuqtalar jufti orasidagi Bezier segmenti (boshlang'ich nuqta = oldingi segmentning oxiri).
    /// <paramref name="tension"/> 0 = to'g'ri chiziq, 1 = standart Catmull-Rom. <paramref name="floorY"/> berilsa, egri chiziq
    /// shu qiymatdan pastga tushmaydi (grafikda manfiy "bo'rtmalar" bo'lmasligi uchun).
    /// </summary>
    public static List<Segment> Bezier(IReadOnlyList<Pt> p, double tension = 1.0, double? floorY = null, double? ceilY = null)
    {
        var result = new List<Segment>();
        if (p.Count < 2) return result;

        for (int i = 0; i < p.Count - 1; i++)
        {
            Pt p0 = p[Math.Max(0, i - 1)], p1 = p[i], p2 = p[i + 1], p3 = p[Math.Min(p.Count - 1, i + 2)];
            double k = tension / 6.0;
            var c1 = new Pt(p1.X + (p2.X - p0.X) * k, p1.Y + (p2.Y - p0.Y) * k);
            var c2 = new Pt(p2.X - (p3.X - p1.X) * k, p2.Y - (p3.Y - p1.Y) * k);
            result.Add(new Segment(Clamp(c1, floorY, ceilY), Clamp(c2, floorY, ceilY), p2));
        }
        return result;
    }

    private static Pt Clamp(Pt c, double? lo, double? hi)
    {
        double y = c.Y;
        if (lo is double l && y < l) y = l;
        if (hi is double h && y > h) y = h;
        return new Pt(c.X, y);
    }
}
