using Avalonia;

namespace MeroPen.Models;

public sealed class InkDocument
{
    private const int MaxHistory = 60;
    private readonly List<Annotation> _shapes = new();
    private readonly List<List<Annotation>> _undo = new();
    private readonly List<List<Annotation>> _redo = new();

    public IReadOnlyList<Annotation> Shapes => _shapes;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int Count => _shapes.Count;

    public event Action? Changed;

    public void Add(Annotation annotation)
    {
        PushUndo(Snapshot());
        _redo.Clear();
        _shapes.Add(annotation);
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_shapes.Count == 0)
            return;
        PushUndo(Snapshot());
        _redo.Clear();
        _shapes.Clear();
        Changed?.Invoke();
    }

    public bool Undo()
    {
        if (_undo.Count == 0)
            return false;

        var previous = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        PushRedo(Snapshot());
        Restore(previous);
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0)
            return false;

        var next = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        PushUndo(Snapshot());
        Restore(next);
        Changed?.Invoke();
        return true;
    }

    public List<Annotation> BeginErase() => Snapshot();

    /// <summary>
    /// Applies one eraser sample. Pen and highlighter strokes (ink) are cut non-destructively
    /// where they pass under the eraser circle; every other shape is removed whole when hit.
    /// Ink strokes are copied on first touch (copy-on-write) so the snapshot taken by
    /// <see cref="BeginErase"/> still describes the untouched drawing.
    /// </summary>
    public bool EraseAt(Point point, double radius)
    {
        var changed = false;
        for (var i = _shapes.Count - 1; i >= 0; i--)
        {
            var shape = _shapes[i];
            if (shape.Kind == ShapeKind.Ink)
            {
                var tolerance = radius + shape.Thickness * 0.35;
                var cut = EraseMath.CircleIntervals(shape.Points, point, tolerance);
                if (cut.Count == 0)
                    continue;

                var maxT = Math.Max(0, shape.Points.Count - 1);
                var combined = new List<EraseRange>(shape.ErasedRanges.Count + cut.Count);
                combined.AddRange(shape.ErasedRanges);
                combined.AddRange(cut);
                var merged = EraseMath.Normalize(combined, maxT);
                if (SameRanges(merged, shape.ErasedRanges))
                    continue;

                var clone = shape.CloneForErase();
                clone.ErasedRanges.Clear();
                clone.ErasedRanges.AddRange(merged);
                _shapes[i] = clone;
                changed = true;
                continue;
            }

            if (!HitTest(shape, point, radius))
                continue;

            _shapes.RemoveAt(i);
            changed = true;
        }

        if (changed)
            Changed?.Invoke();
        return changed;
    }

    public void EndErase(List<Annotation> before)
    {
        // Either shapes were removed whole (count differs) or ink shapes were replaced by
        // their erased copies (references differ). In both cases the stroke is one undo step.
        var same = before.Count == _shapes.Count;
        if (same)
        {
            for (var i = 0; i < before.Count; i++)
            {
                if (!ReferenceEquals(before[i], _shapes[i]))
                {
                    same = false;
                    break;
                }
            }
        }

        if (same)
            return;

        PushUndo(before);
        _redo.Clear();
        Changed?.Invoke();
    }

    private static bool SameRanges(List<EraseRange> a, List<EraseRange> b)
    {
        if (a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Start != b[i].Start || a[i].End != b[i].End)
                return false;
        }
        return true;
    }

    private List<Annotation> Snapshot() => new(_shapes);

    private void Restore(List<Annotation> shapes)
    {
        _shapes.Clear();
        _shapes.AddRange(shapes);
    }

    private void PushUndo(List<Annotation> state)
    {
        _undo.Add(state);
        if (_undo.Count > MaxHistory)
            _undo.RemoveAt(0);
    }

    private void PushRedo(List<Annotation> state)
    {
        _redo.Add(state);
        if (_redo.Count > MaxHistory)
            _redo.RemoveAt(0);
    }

    public static bool HitTest(Annotation annotation, Point point, double radius)
    {
        var bounds = annotation.GetBounds();
        var slack = radius + annotation.Thickness + 4;
        if (!bounds.Inflate(slack).Contains(point))
            return false;

        switch (annotation.Kind)
        {
            case ShapeKind.Ink:
            {
                // Only the parts that are still visible can be hit.
                foreach (var run in EraseMath.VisibleRuns(annotation))
                {
                    if (HitPolyline(run, point, radius + annotation.Thickness * 0.35))
                        return true;
                }
                return false;
            }
            case ShapeKind.Line:
            case ShapeKind.Arrow:
                return annotation.Points.Count >= 2 &&
                       DistanceToSegment(point, annotation.Points[0], annotation.Points[1]) <= radius + annotation.Thickness * 0.5;
            case ShapeKind.Rectangle:
            case ShapeKind.Ellipse:
                return bounds.Inflate(radius).Contains(point);
            default:
                return true;
        }
    }

    private static bool HitPolyline(IReadOnlyList<Point> points, Point p, double tolerance)
    {
        if (points.Count == 0)
            return false;
        if (points.Count == 1)
            return Distance(p, points[0]) <= tolerance;
        for (var i = 1; i < points.Count; i++)
        {
            if (DistanceToSegment(p, points[i - 1], points[i]) <= tolerance)
                return true;
        }
        return false;
    }

    private static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        if (Math.Abs(dx) < 0.0001 && Math.Abs(dy) < 0.0001)
            return Distance(p, a);
        var t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (dx * dx + dy * dy);
        t = Math.Clamp(t, 0, 1);
        return Distance(p, new Point(a.X + t * dx, a.Y + t * dy));
    }
}
