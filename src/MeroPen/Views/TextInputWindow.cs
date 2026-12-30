using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeroPen.Rendering;
using MeroPen.Services;

namespace MeroPen.Views;

public sealed class TextInputWindow : Window
{
    private readonly TextBox _input;
    private readonly TaskCompletionSource<string?> _result = new();
    private PixelRect _screenPixels;
    private bool _positioned;
    private bool _finished;

    public TextInputWindow(Color color, double fontSize, string? initialText = null)
    {
        Title = "MeroPen Text";
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = true;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = AppFonts.Family;
        FlowDirection = FlowDirection.RightToLeft;

        _input = new TextBox
        {
            Width = 380,
            MinHeight = 44,
            FontFamily = AppFonts.Family,
            FontSize = Math.Clamp(fontSize, 16, 42),
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(color),
            Background = new SolidColorBrush(Color.Parse("#1AFFFFFF")),
            BorderBrush = new SolidColorBrush(Color.Parse("#337A8BA5")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8),
            CaretBrush = new SolidColorBrush(Color.Parse("#22D3EE")),
            Watermark = "اكتب النص هنا…"
        };

        var hint = new TextBlock
        {
            Text = "نص جديد  •  Enter للإضافة  •  Esc للإلغاء",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#94A3B8")),
            Margin = new Thickness(2, 0, 2, 7)
        };

        var confirm = new Button
        {
            Content = "إضافة",
            MinWidth = 76,
            Height = 32,
            Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.Parse("#2B22D3EE")),
            Foreground = new SolidColorBrush(Color.Parse("#A5F3FC")),
            BorderThickness = new Thickness(0),
            FontFamily = AppFonts.Family,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Focusable = false
        };
        confirm.Click += (_, _) => Commit();

        var cancel = new Button
        {
            Content = "إلغاء",
            MinWidth = 68,
            Height = 32,
            Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.Parse("#14FFFFFF")),
            Foreground = new SolidColorBrush(Color.Parse("#DCE5F0")),
            BorderThickness = new Thickness(0),
            FontFamily = AppFonts.Family,
            FontSize = 12,
            Focusable = false
        };
        cancel.Click += (_, _) => Cancel();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Margin = new Thickness(0, 9, 0, 0),
            FlowDirection = FlowDirection.RightToLeft
        };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);

        var panel = new StackPanel
        {
            Spacing = 0
        };
        panel.Children.Add(hint);
        panel.Children.Add(_input);
        panel.Children.Add(buttons);

        Content = new Border
        {
            Margin = new Thickness(16),
            Background = new SolidColorBrush(Color.Parse("#F5131720")),
            BorderBrush = new SolidColorBrush(Color.Parse("#33FFFFFF")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12),
            BoxShadow = BoxShadows.Parse("0 10 28 0 #99000000"),
            Child = panel
        };

        if (!string.IsNullOrEmpty(initialText))
            _input.Text = initialText;

        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Cancel();
                e.Handled = true;
            }
        };

        Opened += (_, _) =>
        {
            Activate();
            _input.Focus();
            if (!string.IsNullOrEmpty(_input.Text))
                _input.CaretIndex = _input.Text!.Length;
            // Bounds are not final inside Opened when SizeToContent is used; clamp once
            // the first layout pass has produced the real window size.
            Dispatcher.UIThread.Post(ClampToScreen, DispatcherPriority.Loaded);
        };

        // Clicking outside the box (another window becomes active) finishes it: commit when
        // something was typed, otherwise cancel. The post lets a transient deactivate/
        // reactivate pair (e.g. while the window is still opening) settle first.
        Deactivated += (_, _) =>
        {
            if (_finished)
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_finished && !IsActive)
                    FinishFromOutside();
            }, DispatcherPriority.Background);
        };

        Closed += (_, _) =>
        {
            _finished = true;
            if (!_result.Task.IsCompleted)
                _result.TrySetResult(null);
        };
    }

    /// <summary>
    /// Finishes the box because the user clicked outside it: keeps the text if there is
    /// any, otherwise closes without adding anything.
    /// </summary>
    public void FinishFromOutside()
    {
        if (_finished)
            return;
        var text = _input.Text?.Trim();
        if (string.IsNullOrEmpty(text))
            Cancel();
        else
            Commit();
    }

    public void ShowNear(PixelPoint anchor, PixelRect screenPixels)
    {
        _screenPixels = screenPixels;
        Position = new PixelPoint(anchor.X + 8, anchor.Y + 10);
        Show();
    }

    public Task<string?> WaitForResultAsync() => _result.Task;

    private void ClampToScreen()
    {
        if (_positioned)
            return;
        _positioned = true;
        var scaling = RenderScaling > 0 ? RenderScaling : 1.0;
        var width = (int)Math.Ceiling(Bounds.Width * scaling);
        var height = (int)Math.Ceiling(Bounds.Height * scaling);
        DebugLog.Write($"[text] clamp pos={Position} bounds={Bounds.Width:0}x{Bounds.Height:0} scaling={scaling} screen={_screenPixels}");
        if (width <= 0 || height <= 0)
            return;
        var x = Position.X;
        var y = Position.Y;
        if (x + width > _screenPixels.Right - 8)
            x = _screenPixels.Right - width - 8;
        if (y + height > _screenPixels.Bottom - 8)
            y = Position.Y - height - 28;
        if (x < _screenPixels.X + 8)
            x = _screenPixels.X + 8;
        if (y < _screenPixels.Y + 8)
            y = _screenPixels.Y + 8;
        Position = new PixelPoint(x, y);
    }

    private void Commit()
    {
        if (_finished)
            return;
        _finished = true;
        var text = _input.Text?.Trim();
        _result.TrySetResult(string.IsNullOrEmpty(text) ? null : text);
        Close();
    }

    private void Cancel()
    {
        if (_finished)
            return;
        _finished = true;
        _result.TrySetResult(null);
        Close();
    }
}
