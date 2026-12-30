using Avalonia;
using Avalonia.Media;
using MeroPen.Rendering;

namespace MeroPen.Models;

public enum ToolKind
{
    Pen,
    Highlighter,
    Eraser,
    Line,
    Arrow,
    Rectangle,
    Ellipse,
    Text
}

public enum BackgroundMode
{
    Live,
    Freeze,
    Whiteboard,
    Blackboard
}

public enum ShapeKind
{
    Ink,
    Line,
    Arrow,
    Rectangle,
    Ellipse,
    Text
}

public sealed class Annotation
{
    public ShapeKind Kind { get; init; }
    public Color Color { get; init; }
    public double Thickness { get; init; }
    public bool IsHighlighter { get; init; }
    public List<Point> Points { get; } = new();
    public string? Text { get; set; }
    public double FontSize { get; set; }

    /// <summary>
    /// Erased intervals along the point path of an ink stroke. Empty for untouched strokes
    /// and for non-ink shapes. The points themselves are never removed.
    /// </summary>
    public List<EraseRange> ErasedRanges { get; } = new();

    /// <summary>
    /// Creates a copy that shares nothing mutable with this annotation. Used by the partial
    /// eraser (copy-on-write) so undo snapshots keep pointing at the untouched original.
    /// </summary>
    public Annotation CloneForErase()
    {
        var copy = new Annotation
        {
            Kind = Kind,
            Color = Color,
            Thickness = Thickness,
            IsHighlighter = IsHighlighter,
            Text = Text,
            FontSize = FontSize
        };
        copy.Points.AddRange(Points);
        copy.ErasedRanges.AddRange(ErasedRanges);
        return copy;
    }

    public Rect GetBounds()
    {
        if (Points.Count == 0)
            return default;

        switch (Kind)
        {
            case ShapeKind.Text:
            {
                var size = AnnotationRenderer.MeasureText(Text ?? string.Empty, FontSize);
                return new Rect(Points[0], size);
            }
            case ShapeKind.Ink:
            {
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;
                foreach (var p in Points)
                {
                    if (p.X < minX) minX = p.X;
                    if (p.Y < minY) minY = p.Y;
                    if (p.X > maxX) maxX = p.X;
                    if (p.Y > maxY) maxY = p.Y;
                }
                var pad = Thickness / 2;
                return new Rect(minX - pad, minY - pad, Math.Max(0, maxX - minX) + pad * 2, Math.Max(0, maxY - minY) + pad * 2);
            }
            default:
            {
                if (Points.Count < 2)
                    return new Rect(Points[0], new Size(0, 0));
                var p1 = Points[0];
                var p2 = Points[1];
                return new Rect(
                    Math.Min(p1.X, p2.X),
                    Math.Min(p1.Y, p2.Y),
                    Math.Abs(p2.X - p1.X),
                    Math.Abs(p2.Y - p1.Y));
            }
        }
    }
}
