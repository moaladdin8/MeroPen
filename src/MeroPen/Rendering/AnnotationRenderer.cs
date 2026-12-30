using System.Globalization;
using Avalonia;
using Avalonia.Media;
using MeroPen.Models;

namespace MeroPen.Rendering;

public static class AnnotationRenderer
{
    private const double HighlighterAlpha = 0.36;

    public static void Render(DrawingContext context, Annotation annotation)
    {
        switch (annotation.Kind)
        {
            case ShapeKind.Ink:
                RenderInk(context, annotation);
                break;
            case ShapeKind.Line:
                RenderLine(context, annotation);
                break;
            case ShapeKind.Arrow:
                RenderArrow(context, annotation);
                break;
            case ShapeKind.Rectangle:
                RenderRectangle(context, annotation);
                break;
            case ShapeKind.Ellipse:
                RenderEllipse(context, annotation);
                break;
            case ShapeKind.Text:
                RenderText(context, annotation);
                break;
        }
    }

    public static FormattedText CreateFormattedText(string text, double fontSize, Color color)
    {
        var flow = ContainsArabic(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        var typeface = new Typeface(AppFonts.Family, FontStyle.Normal, FontWeight.SemiBold);
        return new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            flow,
            typeface,
            Math.Max(8, fontSize),
            new SolidColorBrush(color));
    }

    public static Size MeasureText(string text, double fontSize)
    {
        if (string.IsNullOrEmpty(text))
            return new Size(4, Math.Max(8, fontSize) * 1.5);
        var ft = CreateFormattedText(text, fontSize, Colors.White);
        return new Size(ft.Width + 4, ft.Height + 2);
    }

    private static void RenderInk(DrawingContext context, Annotation annotation)
    {
        if (annotation.Points.Count == 0)
            return;

        var alpha = annotation.IsHighlighter ? HighlighterAlpha : 1.0;
        var brush = CreateBrush(annotation.Color, alpha);
        var pen = new Pen(brush, annotation.Thickness)
        {
            LineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };

        if (annotation.ErasedRanges.Count == 0)
        {
            RenderInkRun(context, brush, pen, annotation.Points);
            return;
        }

        // Partial eraser: draw each still-visible run of the stroke separately.
        foreach (var run in EraseMath.VisibleRuns(annotation))
            RenderInkRun(context, brush, pen, run);
    }

    private static void RenderInkRun(DrawingContext context, IBrush brush, IPen pen, IReadOnlyList<Point> run)
    {
        if (run.Count == 0)
            return;
        if (run.Count == 1)
        {
            var radius = pen.Thickness / 2;
            context.DrawEllipse(brush, null, run[0], radius, radius);
            return;
        }

        context.DrawGeometry(null, pen, BuildInkGeometry(run));
    }

    private static StreamGeometry BuildInkGeometry(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        ctx.BeginFigure(points[0], false);
        if (points.Count == 2)
        {
            ctx.LineTo(points[1]);
        }
        else
        {
            for (var i = 1; i < points.Count - 1; i++)
            {
                var current = points[i];
                var next = points[i + 1];
                var mid = new Point((current.X + next.X) / 2, (current.Y + next.Y) / 2);
                ctx.QuadraticBezierTo(current, mid);
            }
            ctx.LineTo(points[^1]);
        }
        ctx.EndFigure(false);
        return geometry;
    }

    private static void RenderLine(DrawingContext context, Annotation annotation)
    {
        if (annotation.Points.Count < 2)
            return;
        var pen = CreatePen(annotation.Color, annotation.Thickness);
        context.DrawLine(pen, annotation.Points[0], annotation.Points[1]);
    }

    private static void RenderArrow(DrawingContext context, Annotation annotation)
    {
        if (annotation.Points.Count < 2)
            return;
        var start = annotation.Points[0];
        var end = annotation.Points[1];
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        if (dx * dx + dy * dy < 0.01)
            return;

        var pen = CreatePen(annotation.Color, annotation.Thickness);
        context.DrawLine(pen, start, end);

        var angle = Math.Atan2(dy, dx);
        var head = Math.Clamp(annotation.Thickness * 4.8, 12, 34);
        const double spread = Math.PI / 7;
        var h1 = new Point(end.X - head * Math.Cos(angle - spread), end.Y - head * Math.Sin(angle - spread));
        var h2 = new Point(end.X - head * Math.Cos(angle + spread), end.Y - head * Math.Sin(angle + spread));
        context.DrawLine(pen, end, h1);
        context.DrawLine(pen, end, h2);
    }

    private static void RenderRectangle(DrawingContext context, Annotation annotation)
    {
        if (annotation.Points.Count < 2)
            return;
        var rect = NormalizeRect(annotation.Points[0], annotation.Points[1]);
        if (rect.Width < 0.5 && rect.Height < 0.5)
            return;
        var pen = CreatePen(annotation.Color, annotation.Thickness);
        context.DrawRectangle(null, pen, rect);
    }

    private static void RenderEllipse(DrawingContext context, Annotation annotation)
    {
        if (annotation.Points.Count < 2)
            return;
        var rect = NormalizeRect(annotation.Points[0], annotation.Points[1]);
        if (rect.Width < 0.5 || rect.Height < 0.5)
            return;
        var pen = CreatePen(annotation.Color, annotation.Thickness);
        context.DrawEllipse(null, pen, rect.Center, rect.Width / 2, rect.Height / 2);
    }

    private static void RenderText(DrawingContext context, Annotation annotation)
    {
        if (string.IsNullOrEmpty(annotation.Text) || annotation.Points.Count == 0)
            return;
        var ft = CreateFormattedText(annotation.Text, annotation.FontSize, annotation.Color);
        context.DrawText(ft, annotation.Points[0]);
    }

    private static Rect NormalizeRect(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    private static IPen CreatePen(Color color, double thickness) =>
        new Pen(CreateBrush(color, 1.0), Math.Max(0.8, thickness))
        {
            LineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };

    private static IBrush CreateBrush(Color color, double opacity)
    {
        var alpha = (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255);
        return new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
    }

    public static bool ContainsArabic(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (var c in text)
        {
            if (c is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\u08A0' and <= '\u08FF' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF')
                return true;
        }
        return false;
    }
}
