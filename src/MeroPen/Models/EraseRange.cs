using Avalonia;

namespace MeroPen.Models;

/// <summary>
/// A portion of an ink stroke that has been erased by the partial eraser. The parameter is
/// the fractional point index along <see cref="Annotation.Points"/> (0 = first point,
/// PointCount - 1 = last point).
/// </summary>
public readonly record struct EraseRange(double Start, double End);

/// <summary>
/// Geometry helpers for the non-destructive partial eraser. Erasing never removes points:
/// it only records <see cref="EraseRange"/> intervals on the annotation, so undo/redo and
/// redo snapshots keep working with the original, untouched strokes.
/// </summary>
public static class EraseMath
{
    private const double Epsilon = 1e-4;

    /// <summary>
    /// Returns the (merged) intervals of the polyline that fall inside the eraser circle.
    /// A single-point stroke (a dot) yields [0, 0] when covered, otherwise nothing.
    /// </summary>
    public static List<EraseRange> CircleIntervals(IReadOnlyList<Point> points, Point center, double radius)
    {
        var result = new List<EraseRange>();
        if (points.Count == 0 || radius <= 0)
            return result;

        if (points.Count == 1)
        {
            if (Distance(points[0], center) <= radius)
                result.Add(new EraseRange(0, 0));
            return result;
        }

        var r2 = radius * radius;
        for (var i = 0; i < points.Count - 1; i++)
        {
            var a = points[i];
            var b = points[i + 1];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var qa = dx * dx + dy * dy;
            if (qa < 1e-9)
                continue;
            var fx = a.X - center.X;
            var fy = a.Y - center.Y;
            var qb = 2 * (fx * dx + fy * dy);
            var qc = fx * fx + fy * fy - r2;
            var disc = qb * qb - 4 * qa * qc;
            if (disc < 0)
                continue;
            var sq = Math.Sqrt(disc);
            var lo = Math.Max(0, (-qb - sq) / (2 * qa));
            var hi = Math.Min(1, (-qb + sq) / (2 * qa));
            if (hi - lo <= 1e-6)
                continue;
            result.Add(new EraseRange(i + lo, i + hi));
        }

        return Normalize(result, points.Count - 1);
    }

    /// <summary>Clips to [0, maxT], sorts and merges overlapping/adjacent ranges.</summary>
    public static List<EraseRange> Normalize(IEnumerable<EraseRange> ranges, double maxT)
    {
        maxT = Math.Max(0, maxT);
        var items = new List<EraseRange>();
        foreach (var r in ranges)
        {
            var s = Math.Clamp(Math.Min(r.Start, r.End), 0, maxT);
            var e = Math.Clamp(Math.Max(r.Start, r.End), 0, maxT);
            items.Add(new EraseRange(s, e));
        }

        items.Sort((x, y) => x.Start.CompareTo(y.Start));
        var merged = new List<EraseRange>(items.Count);
        foreach (var r in items)
        {
            if (merged.Count > 0 && r.Start <= merged[^1].End + Epsilon)
            {
                var last = merged[^1];
                merged[^1] = new EraseRange(last.Start, Math.Max(last.End, r.End));
            }
            else
            {
                merged.Add(r);
            }
        }

        return merged;
    }

    /// <summary>The complementary (still visible) intervals of [0, maxT].</summary>
    public static List<EraseRange> VisibleIntervals(IReadOnlyList<EraseRange> erased, double maxT)
    {
        var visible = new List<EraseRange>();
        maxT = Math.Max(0, maxT);
        if (erased.Count == 0)
        {
            visible.Add(new EraseRange(0, maxT));
            return visible;
        }

        var cursor = 0.0;
        foreach (var r in erased)
        {
            if (r.Start > cursor + Epsilon)
                visible.Add(new EraseRange(cursor, Math.Min(r.Start, maxT)));
            cursor = Math.Max(cursor, r.End);
            if (cursor >= maxT - Epsilon)
            {
                cursor = maxT;
                break;
            }
        }

        if (cursor < maxT - Epsilon)
            visible.Add(new EraseRange(cursor, maxT));
        return visible;
    }

    /// <summary>
    /// Splits an ink annotation into the polylines that are still visible after erasing.
    /// Without erased ranges this returns a single copy of the original points.
    /// </summary>
    public static List<List<Point>> VisibleRuns(Annotation annotation)
    {
        var points = annotation.Points;
        var runs = new List<List<Point>>();
        if (points.Count == 0)
            return runs;

        var maxT = (double)(points.Count - 1);
        foreach (var interval in VisibleIntervals(annotation.ErasedRanges, maxT))
        {
            var run = new List<Point>();
            run.Add(PointAt(points, interval.Start));
            var k = (int)Math.Floor(interval.Start) + 1;
            while (k < interval.End - 1e-6)
            {
                var p = points[k];
                if (Distance(run[^1], p) > 0.01)
                    run.Add(p);
                k++;
            }

            var end = PointAt(points, interval.End);
            if (Distance(run[^1], end) > 0.01)
                run.Add(end);
            runs.Add(run);
        }

        return runs;
    }

    public static Point PointAt(IReadOnlyList<Point> points, double t)
    {
        if (points.Count == 0)
            return default;
        if (t <= 0)
            return points[0];
        var maxT = points.Count - 1;
        if (t >= maxT)
            return points[^1];
        var i = (int)Math.Floor(t);
        var f = t - i;
        var a = points[i];
        var b = points[i + 1];
        return new Point(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
    }

    private static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
