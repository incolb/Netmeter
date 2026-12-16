using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>Nuqtalar bo'ylab chiziq: burchakli yoki silliq (Catmull-Rom -> Bezier). Egri chiziq berilgan oraliqdan chiqib ketmaydi.</summary>
internal static class CurveDrawing
{
    /// <summary>Hozirgi nuqtadan (BeginFigure da berilgan birinchi nuqta) boshlab qolgan nuqtalarni qo'shadi.</summary>
    public static void Append(StreamGeometryContext ctx, IReadOnlyList<Point> pts, bool smooth, double minY, double maxY, bool stroked)
    {
        if (!smooth || pts.Count < 3)
        {
            for (int k = 1; k < pts.Count; k++) ctx.LineTo(pts[k], stroked, true);
            return;
        }

        var list = new List<Smoothing.Pt>(pts.Count);
        foreach (var p in pts) list.Add(new Smoothing.Pt(p.X, p.Y));
        foreach (var s in Smoothing.Bezier(list, 1.0, minY, maxY))
            ctx.BezierTo(new Point(s.C1.X, s.C1.Y), new Point(s.C2.X, s.C2.Y), new Point(s.End.X, s.End.Y), stroked, true);
    }
}
