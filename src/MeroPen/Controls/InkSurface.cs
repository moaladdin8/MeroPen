using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering;
using MeroPen.Models;
using MeroPen.Rendering;
using MeroPen.Services;

namespace MeroPen.Controls;

public sealed class InkSurface : Control, ICustomHitTest
{
    private readonly InkDocument _document;
    private Annotation? _draft;
    private BackgroundMode _mode = BackgroundMode.Live;
    private Bitmap? _background;
    private List<Annotation>? _eraseBefore;
    private bool _drawing;
    private Point _lastErasePoint;
    private ToolKind _tool = ToolKind.Pen;
    private bool _drawingEnabled = true;
    private long _strokeStartTicks;
    private bool _firstStrokeLogged;

    public event Action<Point>? TextRequested;

    public InkSurface(InkDocument document)
    {
        _document = document;
        ClipToBounds = true;
        Focusable = false;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public ToolKind Tool
    {
        get => _tool;
        set
        {
            _tool = value;
            Cursor = new Cursor(value == ToolKind.Text ? StandardCursorType.Ibeam : StandardCursorType.Cross);
        }
    }

    public Color Color { get; set; } = Color.Parse("#FF4D4F");
    public double Thickness { get; set; } = 4.5;

    public bool DrawingEnabled
    {
        get => _drawingEnabled;
        set
        {
            if (_drawingEnabled == value)
                return;
            _drawingEnabled = value;
            if (!value)
                CancelInteraction();
        }
    }

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    public BackgroundMode Mode => _mode;

    public void SetBackground(BackgroundMode mode, Bitmap? background)
    {
        _mode = mode;
        _background = background;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);

        switch (_mode)
        {
            case BackgroundMode.Freeze:
                if (_background is not null)
                    context.DrawImage(_background, bounds);
                else
                    context.FillRectangle(new SolidColorBrush(Color.Parse("#0B0F17")), bounds);
                break;
            case BackgroundMode.Whiteboard:
                context.FillRectangle(Brushes.White, bounds);
                break;
            case BackgroundMode.Blackboard:
                context.FillRectangle(new SolidColorBrush(Color.Parse("#0B0D12")), bounds);
                break;
        }

        foreach (var annotation in _document.Shapes)
            AnnotationRenderer.Render(context, annotation);

        if (_draft is not null)
        {
            AnnotationRenderer.Render(context, _draft);
            if (!_firstStrokeLogged)
            {
                _firstStrokeLogged = true;
                PerfLog.Elapsed("first_stroke_ms", _strokeStartTicks);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var current = e.GetCurrentPoint(this);
        DebugLog.Write($"[surface] pressed enabled={_drawingEnabled} tool={_tool} left={current.Properties.IsLeftButtonPressed} pos={current.Position}");
        if (!_drawingEnabled)
            return;

        if (!current.Properties.IsLeftButtonPressed)
            return;

        var point = e.GetPosition(this);
        if (_tool == ToolKind.Text)
        {
            TextRequested?.Invoke(point);
            e.Handled = true;
            return;
        }

        e.Pointer.Capture(this);
        _drawing = true;
        e.Handled = true;

        if (_tool == ToolKind.Eraser)
        {
            _eraseBefore = _document.BeginErase();
            _lastErasePoint = point;
            _document.EraseAt(point, EraseRadius);
            return;
        }

        _draft = CreateDraft(point);
        _strokeStartTicks = Stopwatch.GetTimestamp();
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_drawing || !_drawingEnabled)
            return;

        var point = e.GetPosition(this);
        if (_tool == ToolKind.Eraser)
        {
            if (Distance(point, _lastErasePoint) >= 2)
            {
                _lastErasePoint = point;
                _document.EraseAt(point, EraseRadius);
            }
            e.Handled = true;
            return;
        }

        if (_draft is null)
            return;

        if (_draft.Kind == ShapeKind.Ink)
        {
            var last = _draft.Points[^1];
            if (Distance(last, point) >= 1.2)
            {
                _draft.Points.Add(point);
                InvalidateVisual();
            }
        }
        else if (_draft.Points.Count >= 2)
        {
            _draft.Points[1] = point;
            InvalidateVisual();
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        DebugLog.Write($"[surface] released drawing={_drawing} pos={e.GetPosition(this)}");
        if (!_drawing)
            return;

        e.Handled = true;

        // Stop the interaction BEFORE releasing capture: releasing capture raises
        // OnPointerCaptureLost synchronously, which would otherwise cancel the draft.
        var finishedDraft = _draft;
        var isEraser = _tool == ToolKind.Eraser;
        _drawing = false;
        _draft = null;
        e.Pointer.Capture(null);

        if (isEraser)
        {
            if (_eraseBefore is not null)
                _document.EndErase(_eraseBefore);
            _eraseBefore = null;
            InvalidateVisual();
            return;
        }

        if (finishedDraft is not null && IsValidDraft(finishedDraft))
            _document.Add(finishedDraft);

        DebugLog.Write($"[surface] committed draftPoints={finishedDraft?.Points.Count ?? -1} docCount={_document.Count}");
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        CancelInteraction();
    }

    private void CancelInteraction()
    {
        if (!_drawing)
            return;
        if (_eraseBefore is not null)
        {
            _document.EndErase(_eraseBefore);
            _eraseBefore = null;
        }
        _draft = null;
        _drawing = false;
        InvalidateVisual();
    }

    private Annotation CreateDraft(Point point)
    {
        ShapeKind kind;
        switch (_tool)
        {
            case ToolKind.Highlighter:
                kind = ShapeKind.Ink;
                break;
            case ToolKind.Line:
                kind = ShapeKind.Line;
                break;
            case ToolKind.Arrow:
                kind = ShapeKind.Arrow;
                break;
            case ToolKind.Rectangle:
                kind = ShapeKind.Rectangle;
                break;
            case ToolKind.Ellipse:
                kind = ShapeKind.Ellipse;
                break;
            default:
                kind = ShapeKind.Ink;
                break;
        }

        var highlighter = _tool == ToolKind.Highlighter;
        var annotation = new Annotation
        {
            Kind = kind,
            Color = Color,
            Thickness = highlighter ? Math.Max(10, Thickness * 4.2) : Thickness,
            IsHighlighter = highlighter
        };
        annotation.Points.Add(point);
        if (kind != ShapeKind.Ink)
            annotation.Points.Add(point);
        return annotation;
    }

    private double EraseRadius => Math.Max(14, Thickness * 2.2);

    private static bool IsValidDraft(Annotation draft)
    {
        if (draft.Kind == ShapeKind.Ink)
            return draft.Points.Count > 0;
        if (draft.Points.Count < 2)
            return false;
        var d = Distance(draft.Points[0], draft.Points[1]);
        return draft.Kind is ShapeKind.Line or ShapeKind.Arrow ? d >= 3 : d >= 1.5;
    }

    private static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
