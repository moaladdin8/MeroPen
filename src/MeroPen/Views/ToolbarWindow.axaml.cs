using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using MeroPen.Models;
using MeroPen.Platform;

namespace MeroPen.Views;

public partial class ToolbarWindow : Window
{
    private readonly List<(Button Button, ToolKind Tool)> _toolButtons = new();
    private readonly List<(Button Button, string Hex)> _colorButtons = new();
    private readonly List<(Button Button, double Size)> _sizeButtons = new();
    private CancellationTokenSource? _toastCts;

    public event Action<ToolKind>? ToolSelected;
    public event Action<Color>? ColorSelected;
    public event Action<double>? ThicknessSelected;
    public event Action<BackgroundMode>? ModeRequested;
    public event Action? UndoRequested;
    public event Action? RedoRequested;
    public event Action? ClearRequested;
    public event Action? SaveRequested;
    public event Action? CopyRequested;
    public event Action? ToggleEnabledRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public ToolbarWindow()
    {
        InitializeComponent();
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        if (OperatingSystem.IsWindows())
            Win32Properties.AddWindowStylesCallback(this, OnWindowStyles);

        RegisterTool(PenButton, ToolKind.Pen);
        RegisterTool(HighlighterButton, ToolKind.Highlighter);
        RegisterTool(EraserButton, ToolKind.Eraser);
        RegisterTool(LineButton, ToolKind.Line);
        RegisterTool(ArrowButton, ToolKind.Arrow);
        RegisterTool(RectangleButton, ToolKind.Rectangle);
        RegisterTool(EllipseButton, ToolKind.Ellipse);
        RegisterTool(TextButton, ToolKind.Text);

        RegisterColor(ColorWhite);
        RegisterColor(ColorYellow);
        RegisterColor(ColorOrange);
        RegisterColor(ColorRed);
        RegisterColor(ColorGreen);
        RegisterColor(ColorCyan);
        RegisterColor(ColorBlue);
        RegisterColor(ColorPurple);
        RegisterColor(ColorBlack);

        RegisterSize(Size1);
        RegisterSize(Size2);
        RegisterSize(Size3);
        RegisterSize(Size4);

        UndoButton.Click += (_, _) =>
        {
            Services.DebugLog.Write("[toolbar] click Undo");
            UndoRequested?.Invoke();
        };
        RedoButton.Click += (_, _) =>
        {
            Services.DebugLog.Write("[toolbar] click Redo");
            RedoRequested?.Invoke();
        };
        ClearButton.Click += (_, _) =>
        {
            Services.DebugLog.Write("[toolbar] click Clear");
            ClearRequested?.Invoke();
        };
        SaveButton.Click += (_, _) => SaveRequested?.Invoke();
        CopyButton.Click += (_, _) => CopyRequested?.Invoke();
        PowerButton.Click += (_, _) => ToggleEnabledRequested?.Invoke();
        SettingsButton.Click += (_, _) =>
        {
            Services.DebugLog.Write("[toolbar] click Settings");
            SettingsRequested?.Invoke();
        };
        ExitButton.Click += (_, _) => ExitRequested?.Invoke();

        LiveButton.Click += (_, _) => ModeRequested?.Invoke(BackgroundMode.Live);
        FreezeButton.Click += (_, _) => ModeRequested?.Invoke(BackgroundMode.Freeze);
        WhiteButton.Click += (_, _) => ModeRequested?.Invoke(BackgroundMode.Whiteboard);
        BlackButton.Click += (_, _) => ModeRequested?.Invoke(BackgroundMode.Blackboard);

        DragHandle.PointerPressed += OnDragHandlePressed;

        SetTool(ToolKind.Pen);
        SetColor("#FF4D4F");
        SetThickness(4.5);
        SetMode(BackgroundMode.Live);
        SetEnabledState(true);
        SetHistory(false, false);
    }

    public void SetTool(ToolKind tool)
    {
        foreach (var (button, kind) in _toolButtons)
            button.Classes.Set("active", kind == tool);
    }

    public void SetColor(string hex)
    {
        var target = NormalizeHex(hex);
        foreach (var (button, buttonHex) in _colorButtons)
            button.Classes.Set("selected", string.Equals(NormalizeHex(buttonHex), target, StringComparison.OrdinalIgnoreCase));
    }

    public void SetThickness(double thickness)
    {
        foreach (var (button, size) in _sizeButtons)
            button.Classes.Set("active", Math.Abs(size - thickness) < 0.01);
    }

    public void SetMode(BackgroundMode mode)
    {
        LiveButton.Classes.Set("active", mode == BackgroundMode.Live);
        FreezeButton.Classes.Set("active", mode == BackgroundMode.Freeze);
        WhiteButton.Classes.Set("active", mode == BackgroundMode.Whiteboard);
        BlackButton.Classes.Set("active", mode == BackgroundMode.Blackboard);
    }

    public void SetEnabledState(bool enabled)
    {
        PowerButton.Content = enabled ? "الرسم مفعّل" : "الرسم متوقف";
        PowerButton.Classes.Set("on", enabled);
        PowerButton.Classes.Set("off", !enabled);
    }

    public void SetHistory(bool canUndo, bool canRedo)
    {
        UndoButton.IsEnabled = canUndo;
        RedoButton.IsEnabled = canRedo;
    }

    public async void ShowToast(string message, int durationMs = 2600)
    {
        try
        {
            _toastCts?.Cancel();
            var cts = new CancellationTokenSource();
            _toastCts = cts;
            ToastText.Text = message;
            ToastBorder.IsVisible = true;
            await Task.Delay(Math.Max(300, durationMs), cts.Token);
            if (!cts.IsCancellationRequested)
                ToastBorder.IsVisible = false;
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // A toast must never take the app down.
        }
    }

    /// <summary>
    /// Re-raises the toolbar above the overlay without activating it. Does nothing when the
    /// toolbar is hidden (e.g. the user hid it from the tray menu).
    /// </summary>
    public void RaiseAboveOverlay()
    {
        if (!IsVisible)
            return;
        if (OperatingSystem.IsWindows())
        {
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            Services.DebugLog.Write($"[toolbar] RaiseAboveOverlay hwnd=0x{hwnd.ToInt64():X}");
            if (hwnd != IntPtr.Zero)
            {
                Win32.RaiseToTopmost(hwnd);
                return;
            }
        }
        Topmost = false;
        Topmost = true;
    }

    public void ShowAboveOverlay()
    {
        if (!IsVisible)
            Show();
        RaiseAboveOverlay();
    }

    /// <summary>
    /// Watchdog used by the controller: if the overlay has been re-raised above the
    /// toolbar (Windows occasionally does this for topmost windows), bring the toolbar
    /// back to the top. Does nothing while any other window (text box, tooltip, dialog)
    /// is legitimately on top of the toolbar.
    /// </summary>
    public void EnsureAboveOverlay(IntPtr overlayHandle)
    {
        if (!IsVisible || overlayHandle == IntPtr.Zero || !OperatingSystem.IsWindows())
            return;
        var toolbarHandle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (toolbarHandle == IntPtr.Zero)
            return;

        var scale = Screens.Primary?.Scaling ?? 1.0;
        if (scale <= 0)
            scale = 1.0;
        var center = new Win32.POINT
        {
            X = Position.X + (int)Math.Round(Bounds.Width * scale / 2),
            Y = Position.Y + (int)Math.Round(Bounds.Height * scale / 2)
        };
        var hit = Win32.WindowFromPoint(center);
        var root = Win32.GetAncestor(hit, Win32.GA_ROOT);
        if (root == overlayHandle)
            Win32.RaiseToTopmost(toolbarHandle);
    }

    private void RegisterTool(Button button, ToolKind tool)
    {
        _toolButtons.Add((button, tool));
        button.Click += (_, _) =>
        {
            Services.DebugLog.Write($"[toolbar] click Tool {tool}");
            ToolSelected?.Invoke(tool);
        };
    }

    private void RegisterColor(Button button)
    {
        var hex = button.Tag as string ?? "#FFFFFF";
        _colorButtons.Add((button, hex));
        button.Click += (_, _) =>
        {
            Services.DebugLog.Write($"[toolbar] click Color {hex}");
            ColorSelected?.Invoke(Color.Parse(hex));
        };
    }

    private void RegisterSize(Button button)
    {
        var text = button.Tag as string ?? "4.5";
        var size = double.Parse(text, CultureInfo.InvariantCulture);
        _sizeButtons.Add((button, size));
        button.Click += (_, _) =>
        {
            Services.DebugLog.Write($"[toolbar] click Size {text}");
            ThicknessSelected?.Invoke(size);
        };
    }

    /// <summary>
    /// True when a screen pixel falls on the visible toolbar body (not the empty toast row
    /// or the transparent outer margin). Used by the overlay to let clicks through to the
    /// toolbar even during the brief moment Windows puts the overlay above it.
    /// </summary>
    public bool ContainsScreenPoint(int x, int y)
    {
        if (!IsVisible)
            return false;
        var scale = Screens.Primary?.Scaling ?? 1.0;
        if (scale <= 0)
            scale = 1.0;
        var body = MainBar.Bounds;
        if (body.Width <= 0 || body.Height <= 0)
            return false;
        var left = Position.X + body.X * scale;
        var top = Position.Y + body.Y * scale;
        return x >= left && x < left + body.Width * scale && y >= top && y < top + body.Height * scale;
    }

    private void OnDragHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        try
        {
            BeginMoveDrag(e);
        }
        catch
        {
            // Ignore drag errors; never crash the toolbar.
        }
    }

    private (uint style, uint exStyle) OnWindowStyles(uint style, uint exStyle)
    {
        exStyle |= (uint)(Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE);
        return (style, exStyle);
    }

    private static string NormalizeHex(string hex)
    {
        var value = hex.Trim();
        if (!value.StartsWith('#'))
            value = "#" + value;
        return value.Length == 9 ? "#" + value[3..] : value;
    }
}
