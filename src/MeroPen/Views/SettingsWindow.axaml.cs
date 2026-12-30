using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MeroPen.Services;

namespace MeroPen.Views;

/// <summary>Callbacks the settings window uses to read and change app state.</summary>
public sealed class SettingsWindowContext
{
    public required Func<bool> GetAutoStart { get; init; }
    public required Func<bool, Task<bool>> SetAutoStartAsync { get; init; }
    public bool AutoStartSupported { get; init; } = true;
    public required Func<bool> GetAutoCheckUpdates { get; init; }
    public required Action<bool> SetAutoCheckUpdates { get; init; }
    public required Func<string> GetSaveFolder { get; init; }
    public required Action<string?> SetSaveFolder { get; init; }
    public required Func<CancellationToken, Task<UpdateCheckResult>> CheckForUpdates { get; init; }
    public required Func<string, bool> OpenReleasePage { get; init; }
    public required Func<bool> OpenProjectPage { get; init; }
    public required Action<string> ShowToast { get; init; }
}

public partial class SettingsWindow : Window
{
    private const string AutoStartNoteDefault = "اختياري ومتوقف افتراضيًا — لا يحتاج صلاحيات مدير (يُضاف إلى HKCU فقط).";

    private static readonly IBrush StatusNeutral = new SolidColorBrush(Color.Parse("#94A3B8"));
    private static readonly IBrush StatusBusy = new SolidColorBrush(Color.Parse("#BAE6FD"));
    private static readonly IBrush StatusGood = new SolidColorBrush(Color.Parse("#A7F3D0"));
    private static readonly IBrush StatusBad = new SolidColorBrush(Color.Parse("#FCA5A5"));

    private readonly SettingsWindowContext _ctx;
    private CancellationTokenSource? _checkCts;
    private bool _checking;
    private UpdateCheckResult? _available;
    private bool _syncing;

    /// <summary>Parameterless constructor for the XAML runtime loader / previewer.</summary>
    public SettingsWindow() : this(new SettingsWindowContext
    {
        GetAutoStart = static () => false,
        SetAutoStartAsync = static _ => Task.FromResult(false),
        GetAutoCheckUpdates = static () => true,
        SetAutoCheckUpdates = static _ => { },
        GetSaveFolder = static () => "",
        SetSaveFolder = static _ => { },
        CheckForUpdates = static _ => Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.Failed)),
        OpenReleasePage = static _ => false,
        OpenProjectPage = static () => false,
        ShowToast = static _ => { }
    })
    {
    }

    public SettingsWindow(SettingsWindowContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };

        CurrentVersionText.Text = $"الإصدار الحالي: {UpdateService.CurrentVersion}";
        AboutVersionText.Text = $"الإصدار {UpdateService.CurrentVersion} • رخصة MIT • الخط IBM Plex Sans Arabic (SIL OFL 1.1)";

        HeaderDrag.PointerPressed += OnHeaderPressed;
        CloseXButton.Click += (_, _) => Close();
        CloseButton.Click += (_, _) => Close();

        CheckUpdatesButton.Click += async (_, _) => await RunCheckAsync();
        OpenReleaseButton.Click += (_, _) =>
        {
            if (_available?.TagName is { } tag && !_ctx.OpenReleasePage(tag))
                _ctx.ShowToast("تعذر فتح المتصفح");
        };

        AutoCheckBox.Click += (_, _) =>
        {
            if (_syncing)
                return;
            _ctx.SetAutoCheckUpdates(AutoCheckBox.IsChecked == true);
        };

        AutoStartBox.Click += async (_, _) =>
        {
            if (_syncing)
                return;
            var desired = AutoStartBox.IsChecked == true;
            AutoStartBox.IsEnabled = false;
            AutoStartNoteText.Text = "جارٍ التطبيق…";
            AutoStartNoteText.Foreground = StatusNeutral;
            try
            {
                var ok = await _ctx.SetAutoStartAsync(desired);
                AutoStartNoteText.Text = ok ? AutoStartNoteDefault : "تعذر تغيير التشغيل التلقائي مع Windows — التفاصيل في error.log";
                AutoStartNoteText.Foreground = ok ? StatusNeutral : StatusBad;
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[settings] autostart toggle failed: {ex.GetType().Name}: {ex.Message}");
                AutoStartNoteText.Text = "تعذر تغيير التشغيل التلقائي مع Windows — التفاصيل في error.log";
                AutoStartNoteText.Foreground = StatusBad;
            }
            finally
            {
                AutoStartBox.IsEnabled = _ctx.AutoStartSupported;
            }
        };

        ChangeFolderButton.Click += async (_, _) => await PickFolderAsync();
        ResetFolderButton.Click += (_, _) =>
        {
            _ctx.SetSaveFolder(null);
            RefreshSaveFolder();
        };

        ProjectLinkButton.Click += (_, _) =>
        {
            if (!_ctx.OpenProjectPage())
                _ctx.ShowToast("تعذر فتح المتصفح");
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };

        Closed += (_, _) =>
        {
            try
            {
                _checkCts?.Cancel();
            }
            catch
            {
                // Ignore cancellation failures while closing.
            }
            _checkCts?.Dispose();
            _checkCts = null;
        };

        RefreshAll();
    }

    /// <summary>Keeps the checkbox in sync when auto-start is toggled from the tray menu.</summary>
    public void SyncAutoStart(bool enabled)
    {
        _syncing = true;
        AutoStartBox.IsChecked = enabled;
        _syncing = false;
    }

    /// <summary>Shows a busy state while the registry write runs in the background.&lt;/summary&gt;
    public void SetAutoStartBusy(bool busy)
    {
        AutoStartBox.IsEnabled = !busy && _ctx.AutoStartSupported;
        if (!_ctx.AutoStartSupported)
            return;
        AutoStartNoteText.Text = busy ? "جارٍ التطبيق…" : AutoStartNoteDefault;
        AutoStartNoteText.Foreground = StatusNeutral;
    }

    /// <summary>Shows "update available" when the background check finds a newer release.</summary>
    public void ShowUpdateAvailable(UpdateCheckResult result)
    {
        if (_checking)
            return;
        ApplyResult(result);
    }

    private void RefreshAll()
    {
        _syncing = true;
        AutoCheckBox.IsChecked = _ctx.GetAutoCheckUpdates();
        AutoStartBox.IsChecked = _ctx.GetAutoStart();
        if (!_ctx.AutoStartSupported)
        {
            AutoStartBox.IsEnabled = false;
            AutoStartNoteText.Text = "التشغيل التلقائي متاح على Windows فقط.";
        }
        _syncing = false;
        RefreshSaveFolder();
    }

    private void RefreshSaveFolder()
    {
        var folder = _ctx.GetSaveFolder();
        SaveFolderText.Text = folder;
        ToolTip.SetTip(SaveFolderText, folder);
    }

    private async Task PickFolderAsync()
    {
        try
        {
            IStorageFolder? start = null;
            var current = _ctx.GetSaveFolder();
            if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
            {
                try
                {
                    start = await StorageProvider.TryGetFolderFromPathAsync(current);
                }
                catch
                {
                    start = null;
                }
            }

            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "اختر مجلد الحفظ",
                AllowMultiple = false,
                SuggestedStartLocation = start
            });
            if (folders.Count == 0)
                return;
            var path = folders[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
                return;
            _ctx.SetSaveFolder(path);
            RefreshSaveFolder();
            _ctx.ShowToast("تم تعيين مجلد الحفظ");
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[settings] folder picker failed: {ex.GetType().Name}: {ex.Message}");
            _ctx.ShowToast("تعذر فتح نافذة اختيار المجلد");
        }
    }

    private async Task RunCheckAsync()
    {
        if (_checking)
            return;
        _checking = true;
        _checkCts?.Cancel();
        _checkCts?.Dispose();
        _checkCts = new CancellationTokenSource();
        var ct = _checkCts.Token;

        CheckUpdatesButton.IsEnabled = false;
        OpenReleaseButton.IsVisible = false;
        SetStatus("جارٍ التحقق من وجود تحديث جديد…", StatusBusy);
        try
        {
            var result = await _ctx.CheckForUpdates(ct);
            if (ct.IsCancellationRequested)
                return;
            ApplyResult(result);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[settings] update check failed: {ex.GetType().Name}: {ex.Message}");
            ApplyResult(new UpdateCheckResult(UpdateCheckStatus.Failed, Error: ex.Message));
        }
        finally
        {
            _checking = false;
            if (IsVisible)
                CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void ApplyResult(UpdateCheckResult result)
    {
        _available = result.Status == UpdateCheckStatus.UpdateAvailable ? result : null;
        OpenReleaseButton.IsVisible = _available is not null;
        switch (result.Status)
        {
            case UpdateCheckStatus.UpdateAvailable:
                SetStatus($"يوجد إصدار جديد: {result.LatestVersion} (لديك {UpdateService.CurrentVersion})", StatusGood);
                break;
            case UpdateCheckStatus.UpToDate:
                SetStatus($"أنت على أحدث إصدار ({UpdateService.CurrentVersion})", StatusGood);
                break;
            default:
                SetStatus("تعذر التحقق من التحديثات — تأكد من اتصالك بالإنترنت وحاول مجددًا.", StatusBad);
                break;
        }
    }

    private void SetStatus(string text, IBrush brush)
    {
        UpdateStatusText.Text = text;
        UpdateStatusText.Foreground = brush;
    }

    private void OnHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        try
        {
            BeginMoveDrag(e);
        }
        catch
        {
            // Ignore drag errors; never crash the settings window.
        }
    }
}
