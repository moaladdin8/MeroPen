using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MeroPen.Controls;
using MeroPen.Models;
using MeroPen.Platform;
using MeroPen.Services;

namespace MeroPen.Views;

public sealed class OverlayWindow : Window
{
    private static readonly IntPtr HwndTopmost = new(-1);

    private bool _clickThrough;
    private IntPtr _hwnd;
    private bool _hooksInstalled;

    public InkSurface Surface { get; }
    public Func<int, bool>? HotkeyHandler { get; set; }

    /// <summary>
    /// Optional screen-pixel test (x, y). When it returns true the overlay answers
    /// WM_NCHITTEST with HTTRANSPARENT so the click reaches the window underneath
    /// (the toolbar) even if Windows momentarily puts the overlay above it.
    /// </summary>
    public Func<int, int, bool>? PassThroughPointHitTest { get; set; }

    public IntPtr WindowHandle
    {
        get
        {
            if (_hwnd == IntPtr.Zero)
                _hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            return _hwnd;
        }
    }

    public OverlayWindow(InkDocument document)
    {
        Title = "MeroPen Overlay";
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        WindowState = WindowState.FullScreen;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        Surface = new InkSurface(document);
        Content = Surface;

        if (OperatingSystem.IsWindows())
        {
            Win32Properties.AddWindowStylesCallback(this, OnWindowStyles);
            Win32Properties.AddWndProcHookCallback(this, OnWndProc);
            _hooksInstalled = true;
        }

        Opened += (_, _) =>
        {
            _hwnd = WindowHandle;
            DebugLog.Write($"[overlay] opened hwnd=0x{_hwnd.ToInt64():X}");
            ApplyNativeStyles();
        };
    }

    public PixelRect GetPrimaryScreenPixels()
    {
        if (Screens.Primary is { } screen)
            return screen.Bounds;
        return new PixelRect(0, 0, 1920, 1080);
    }

    public double GetPrimaryScaling() => Screens.Primary?.Scaling ?? 1.0;

    /// <summary>
    /// Enables or disables mouse pass-through. The overlay is always kept at the top of
    /// the normal z-order (above application windows) while the toolbar floats above it.
    /// </summary>
    public void SetClickThrough(bool value)
    {
        _clickThrough = value;
        ApplyNativeStyles();
    }

    public void ShowOverlay()
    {
        var wasVisible = IsVisible;
        if (!wasVisible)
            Show();
        if (!wasVisible || _hwnd == IntPtr.Zero)
            ApplyNativeStyles();
    }

    public void HideOverlay()
    {
        if (IsVisible)
            Hide();
    }

    /// <summary>
    /// Re-asserts the native window flags on the overlay handle and brings the window
    /// back to the top of the topmost band. Safe to call repeatedly.
    /// </summary>
    public void ApplyNativeStyles()
    {
        if (!_hooksInstalled || !OperatingSystem.IsWindows())
            return;

        var hwnd = WindowHandle;
        if (hwnd == IntPtr.Zero)
            return;
        _hwnd = hwnd;

        var ex = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE).ToInt64();
        var updated = ex | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOPMOST | Win32.WS_EX_LAYERED;
        updated = _clickThrough
            ? updated | Win32.WS_EX_TRANSPARENT
            : updated & ~Win32.WS_EX_TRANSPARENT;

        Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, new IntPtr(updated));
        // A layered window is invisible until its opacity is set; keep it fully opaque so
        // the compositor's per-pixel transparency is preserved. WS_EX_LAYERED is what makes
        // WS_EX_TRANSPARENT skip this window during hit testing, so clicks reach the apps below.
        Win32.SetLayeredWindowAttributes(hwnd, 0, 255, Win32.LWA_ALPHA);
        Win32.SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED);

        var after = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE).ToInt64();
        DebugLog.Write($"[overlay] styles -> clickThrough={_clickThrough} ex=0x{after:X}");
    }

    private (uint style, uint exStyle) OnWindowStyles(uint style, uint exStyle)
    {
        exStyle |= (uint)(Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED);
        if (_clickThrough)
            exStyle |= (uint)Win32.WS_EX_TRANSPARENT;
        return (style, exStyle);
    }

    private IntPtr OnWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Win32.WM_HOTKEY:
                if (HotkeyHandler?.Invoke(wParam.ToInt32()) == true)
                {
                    handled = true;
                    return IntPtr.Zero;
                }
                break;
            case Win32.WM_MOUSEACTIVATE:
                handled = true;
                return new IntPtr(Win32.MA_NOACTIVATE);
            case Win32.WM_NCHITTEST when _clickThrough:
                // WS_EX_TRANSPARENT alone does not pass mouse input through a
                // non-layered (DirectComposition) window; answering HTTRANSPARENT makes
                // Windows route the click to whatever app is underneath us.
                handled = true;
                return new IntPtr(Win32.HTTRANSPARENT);
            case Win32.WM_NCHITTEST when PassThroughPointHitTest is not null:
                // While drawing is enabled, never swallow a click that is meant for the
                // toolbar: if the overlay happens to sit above the toolbar at this exact
                // moment, hand the click down to the toolbar instead of inking on it.
                var lp = lParam.ToInt64();
                var sx = unchecked((short)(lp & 0xFFFF));
                var sy = unchecked((short)((lp >> 16) & 0xFFFF));
                if (PassThroughPointHitTest(sx, sy))
                {
                    handled = true;
                    return new IntPtr(Win32.HTTRANSPARENT);
                }
                break;
        }

        return IntPtr.Zero;
    }
}
