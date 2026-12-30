using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MeroPen.Models;
using MeroPen.Platform;
using MeroPen.Rendering;
using MeroPen.Services;
using MeroPen.Views;

namespace MeroPen.Services;

public sealed class AppController
{
    private const string IntroMessage = "F9 يشغّل/يوقف الرسم  •  Esc يخرج  •  أنا في صندوق النظام";

    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly InkDocument _document = new();
    private readonly HotkeyManager _hotkeys = new();
    private readonly AppSettings _settings;

    private OverlayWindow _overlay = null!;
    private ToolbarWindow _toolbar = null!;
    private TrayIcon? _tray;
    private DispatcherTimer? _zOrderWatchdog;
    private Bitmap? _frozenBackground;
    private TextInputWindow? _activeTextWindow;

    private ToolKind _tool = ToolKind.Pen;
    private Color _color = Color.Parse("#FF4D4F");
    private double _thickness = 4.5;
    private BackgroundMode _mode = BackgroundMode.Live;
    private bool _enabled = true;
    private bool _exiting;
    private bool _hotkeysAttached;
    private bool _freezeBusy;
    private bool _toolbarPositioned;
    private bool _toolbarPositionApplied;
    private bool _autoStartEnabled;
    private bool _autoStartUpdating;
    private bool _mem30Logged;
    private SettingsWindow? _settingsWindow;
    private NativeMenuItem? _autoStartMenuItem;
    private readonly CancellationTokenSource _lifetimeCts = new();

    public AppController(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _desktop = desktop;
        _settings = SettingsService.Load();
    }

    public void Start()
    {
        LoadSettings();
        _document.Changed += OnDocumentChanged;

        _overlay = new OverlayWindow(_document);
        _overlay.HotkeyHandler = id => _hotkeys.Handle(id);
        _overlay.Surface.TextRequested += OnTextRequested;
        _overlay.Opened += (_, _) => AttachHotkeys();

        _toolbar = new ToolbarWindow();
        WireToolbar();
        _overlay.PassThroughPointHitTest = (x, y) =>
            _activeTextWindow is null && _toolbar.ContainsScreenPoint(x, y);
        _toolbar.Opened += (_, _) =>
        {
            PerfLog.MarkStartup("toolbar_opened");
            if (_toolbarPositioned)
                return;
            _toolbarPositioned = true;
            Dispatcher.UIThread.Post(PositionToolbar, DispatcherPriority.Loaded);
        };

        ApplyToolState();

        _overlay.Show();
        _overlay.SetClickThrough(false);
        if (_overlay.WindowHandle != IntPtr.Zero)
            AttachHotkeys();

        _toolbar.Show();
        SyncOverlayState();
        _toolbar.RaiseAboveOverlay();
        RegisterDynamicHotkeys();
        RepairAutoStart();
        SetupTray();

        // Keep the toolbar above the full-screen overlay even if Windows re-orders the
        // topmost windows behind our back.
        _zOrderWatchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _zOrderWatchdog.Tick += (_, _) =>
        {
            if (_exiting)
                return;
            var overlayHandle = _overlay.WindowHandle;
            if (overlayHandle != IntPtr.Zero)
                _toolbar.EnsureAboveOverlay(overlayHandle);
        };
        _zOrderWatchdog.Start();

        Dispatcher.UIThread.Post(PositionToolbar, DispatcherPriority.Loaded);
        ShowIntroIfNeeded();
        if (_settings.AutoCheckUpdates)
            _ = AutoCheckAfterStartupAsync();

        PerfLog.MarkStartup("ready");
        PerfLog.Memory("mem_startup");

        if (PerfLog.Enabled)
        {
            var memTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            memTimer.Tick += (_, _) =>
            {
                memTimer.Stop();
                PerfLog.Memory("mem_60s");
            };
            memTimer.Start();
        }
    }

    private void ShowIntroIfNeeded()
    {
        if (_settings.SeenIntro)
        {
            DebugLog.Write("[app] intro skipped (already seen)");
            return;
        }

        _settings.SeenIntro = true;
        // Write straight through SettingsService: the toolbar position is not applied yet,
        // and SaveSettings would persist a bogus (0,0) toolbar location.
        SettingsService.Save(_settings);
        DebugLog.Write("[app] intro shown");
        _toolbar.ShowToast(IntroMessage, 7000);
    }

    private void LoadSettings()
    {
        if (Enum.TryParse<ToolKind>(_settings.Tool, true, out var tool))
            _tool = tool;
        try
        {
            _color = Color.Parse(_settings.ColorHex);
        }
        catch
        {
            _color = Color.Parse("#FF4D4F");
        }
        if (_settings.Thickness is >= 1 and <= 20)
            _thickness = _settings.Thickness;
    }

    private void WireToolbar()
    {
        _toolbar.ToolSelected += tool =>
        {
            _tool = tool;
            ApplyToolState();
            SaveSettings();
        };
        _toolbar.ColorSelected += color =>
        {
            _color = color;
            ApplyToolState();
            SaveSettings();
        };
        _toolbar.ThicknessSelected += thickness =>
        {
            _thickness = thickness;
            ApplyToolState();
            SaveSettings();
        };
        _toolbar.ModeRequested += SetMode;
        _toolbar.UndoRequested += () => { var ok = _document.Undo(); DebugLog.Write($"[app] undo ok={ok} count={_document.Count}"); };
        _toolbar.RedoRequested += () => { var ok = _document.Redo(); DebugLog.Write($"[app] redo ok={ok} count={_document.Count}"); };
        _toolbar.ClearRequested += ClearAll;
        _toolbar.SaveRequested += () => _ = SaveImageAsync();
        _toolbar.CopyRequested += () => _ = CopyImageAsync();
        _toolbar.ToggleEnabledRequested += () => SetEnabled(!_enabled);
        _toolbar.SettingsRequested += OpenSettings;
        _toolbar.ExitRequested += ExitApp;
    }

    private void ApplyToolState()
    {
        _overlay.Surface.Tool = _tool;
        _overlay.Surface.Color = _color;
        _overlay.Surface.Thickness = _thickness;
        _toolbar.SetTool(_tool);
        _toolbar.SetColor(ToHex(_color));
        _toolbar.SetThickness(_thickness);
    }

    private void OnDocumentChanged()
    {
        _overlay.Surface.InvalidateVisual();
        _toolbar.SetHistory(_document.CanUndo, _document.CanRedo);
        if (!_mem30Logged && _document.Count >= 30)
        {
            _mem30Logged = true;
            PerfLog.Memory("mem_30shapes");
        }
    }

    private void AttachHotkeys()
    {
        if (_hotkeysAttached)
            return;
        var hwnd = _overlay.WindowHandle;
        if (hwnd == IntPtr.Zero)
            return;
        _hotkeys.Attach(hwnd);
        _hotkeysAttached = true;

        // F9 is the only hotkey that is always registered. Everything else (including Esc
        // and the Ctrl shortcuts) exists only while drawing mode is enabled, and is
        // suspended while MeroPen is a guest in another window (text box / save dialog).
        var ok = _hotkeys.Register(HotkeyManager.IdToggle, 0, HotkeyManager.VkF9, () => SetEnabled(!_enabled));
        if (!ok && OperatingSystem.IsWindows() && !_exiting)
            _toolbar.ShowToast("F9 محجوز من تطبيق آخر — استخدم زر الرسم");
        if (_enabled)
            RegisterDynamicHotkeys();
    }

    private void RegisterDynamicHotkeys()
    {
        if (!_hotkeysAttached || !_enabled || _exiting)
            return;

        _hotkeys.Register(HotkeyManager.IdUndo, Win32.MOD_CONTROL, HotkeyManager.VkZ, () => _document.Undo());
        _hotkeys.Register(HotkeyManager.IdRedo, Win32.MOD_CONTROL, HotkeyManager.VkY, () => _document.Redo());
        _hotkeys.Register(HotkeyManager.IdSave, Win32.MOD_CONTROL, HotkeyManager.VkS, () => _ = SaveImageAsync());
        _hotkeys.Register(HotkeyManager.IdCopy, Win32.MOD_CONTROL, HotkeyManager.VkC, () => _ = CopyImageAsync());
        _hotkeys.Register(HotkeyManager.IdClear, Win32.MOD_CONTROL | Win32.MOD_SHIFT, HotkeyManager.VkE, ClearAll);
        _hotkeys.Register(HotkeyManager.IdExit, 0, HotkeyManager.VkEscape, () =>
        {
            // The Esc hotkey is registered globally, so it would otherwise steal Esc
            // from the settings window and turn off drawing mode behind it.
            if (_settingsWindow is { IsVisible: true } settings)
                settings.Close();
            else
                ExitDrawingMode();
        });
    }

    private void UnregisterDynamicHotkeys()
    {
        _hotkeys.Unregister(HotkeyManager.IdUndo);
        _hotkeys.Unregister(HotkeyManager.IdRedo);
        _hotkeys.Unregister(HotkeyManager.IdSave);
        _hotkeys.Unregister(HotkeyManager.IdCopy);
        _hotkeys.Unregister(HotkeyManager.IdClear);
        _hotkeys.Unregister(HotkeyManager.IdExit);
    }

    /// <summary>Esc while drawing: hand the mouse and keyboard back to the desktop.</summary>
    private void ExitDrawingMode()
    {
        if (!_enabled)
            return;
        SetEnabled(false);
        _toolbar.ShowToast("توقف الرسم — النقرات عادت لبرامجك");
    }

    private void SetEnabled(bool enabled)
    {
        DebugLog.Write($"[app] SetEnabled({enabled})");
        if (_exiting)
            return;
        var started = Stopwatch.GetTimestamp();
        _enabled = enabled;
        _overlay.Surface.DrawingEnabled = enabled;
        _toolbar.SetEnabledState(enabled);
        if (enabled)
            RegisterDynamicHotkeys();
        else
            UnregisterDynamicHotkeys();
        SyncOverlayState();
        _toolbar.RaiseAboveOverlay();
        PerfLog.Elapsed("toggle_ms", started);
    }

    private void SetMode(BackgroundMode mode)
    {
        if (_exiting)
            return;
        if (mode == BackgroundMode.Freeze)
        {
            _ = EnterFreezeAsync();
            return;
        }

        try
        {
            _mode = mode;
            if (!_enabled)
            {
                _enabled = true;
                _toolbar.SetEnabledState(true);
                RegisterDynamicHotkeys();
            }
            _overlay.Surface.DrawingEnabled = true;
            _overlay.Surface.SetBackground(mode, null);
            // Leaving freeze: release the captured frame (about 9 MB at 1080p) right away.
            if (_frozenBackground is not null)
            {
                _frozenBackground.Dispose();
                _frozenBackground = null;
            }
            _toolbar.SetMode(mode);
            SyncOverlayState();
            _toolbar.RaiseAboveOverlay();
        }
        catch (Exception ex)
        {
            ReportUnexpected(ex, "mode", "تعذر تغيير وضع الخلفية — التفاصيل في error.log");
        }
    }

    private async Task EnterFreezeAsync()
    {
        if (_freezeBusy || _exiting)
            return;
        _freezeBusy = true;
        var oldMode = _mode;

        try
        {
            _overlay.HideOverlay();
            _toolbar.Hide();
            await Task.Delay(110);

            var bounds = _overlay.GetPrimaryScreenPixels();
            var shot = ScreenCaptureService.Capture(bounds);
            var oldShot = _frozenBackground;
            _frozenBackground = shot;
            if (!ReferenceEquals(oldShot, shot))
                oldShot?.Dispose();

            _mode = BackgroundMode.Freeze;
            _enabled = true;
            _overlay.Surface.DrawingEnabled = true;
            _overlay.Surface.SetBackground(BackgroundMode.Freeze, _frozenBackground);
            _toolbar.Show();
            _toolbar.SetMode(BackgroundMode.Freeze);
            _toolbar.SetEnabledState(true);
            RegisterDynamicHotkeys();
            SyncOverlayState();
            _toolbar.RaiseAboveOverlay();
            _toolbar.ShowToast("تم تجميد الشاشة — ارسم فوقها الآن");
            PerfLog.Memory("mem_after_freeze");
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            ErrorLog.Write("freeze", ex);
            _mode = oldMode;
            _toolbar.Show();
            _toolbar.SetMode(oldMode);
            _toolbar.SetEnabledState(_enabled);
            if (!_enabled)
                UnregisterDynamicHotkeys();
            SyncOverlayState();
            _toolbar.RaiseAboveOverlay();
            _toolbar.ShowToast("تجميد الشاشة متاح حاليًا على Windows فقط");
        }
        finally
        {
            _freezeBusy = false;
        }
    }

    private void SyncOverlayState()
    {
        DebugLog.Write($"[app] sync enabled={_enabled} mode={_mode} clickThrough={_overlay.Surface.DrawingEnabled == false}");
        if (_enabled)
        {
            _overlay.Surface.DrawingEnabled = true;
            _overlay.ShowOverlay();
            _overlay.SetClickThrough(false);
            return;
        }

        if (_mode == BackgroundMode.Live)
        {
            _overlay.ShowOverlay();
            _overlay.SetClickThrough(true);
        }
        else
        {
            _overlay.HideOverlay();
        }
    }

    private void ClearAll()
    {
        DebugLog.Write($"[app] ClearAll requested count={_document.Count}");
        if (_document.Count == 0)
            return;
        _document.Clear();
        _toolbar.ShowToast("تم مسح الكل — Ctrl+Z للتراجع");
    }

    private async void OnTextRequested(Point point)
    {
        // The overlay never takes focus, so clicking on it while the text box is open does
        // not deactivate the box. A second TextRequested therefore means "click outside":
        // finish the open box (commit if it has text, cancel if empty) instead of opening
        // another one.
        if (_activeTextWindow is { } existing)
        {
            existing.FinishFromOutside();
            return;
        }

        if (!_enabled || _exiting)
            return;

        try
        {
            UnregisterDynamicHotkeys();
            var fontSize = FontSizeForThickness(_thickness);
            string? text;
            try
            {
                var window = new TextInputWindow(_color, fontSize);
                _activeTextWindow = window;
                var anchor = _overlay.PointToScreen(point);
                window.ShowNear(anchor, _overlay.GetPrimaryScreenPixels());
                text = await window.WaitForResultAsync();
            }
            finally
            {
                _activeTextWindow = null;
                if (!_exiting && _enabled)
                    RegisterDynamicHotkeys();
            }

            if (!_exiting && _enabled && !string.IsNullOrWhiteSpace(text))
            {
                var anchorPoint = ClampTextAnchor(point, text, fontSize);
                var annotation = new Annotation
                {
                    Kind = ShapeKind.Text,
                    Color = _color,
                    Thickness = Math.Max(1, _thickness),
                    Text = text,
                    FontSize = fontSize
                };
                annotation.Points.Add(anchorPoint);
                _document.Add(annotation);
                var size = AnnotationRenderer.MeasureText(text, fontSize);
                DebugLog.Write($"[text] committed click={point} anchor={anchorPoint} size={size.Width:0}x{size.Height:0}");
                _toolbar.ShowToast("تمت إضافة النص");
            }
        }
        catch (Exception ex)
        {
            ReportUnexpected(ex, "text", "حدث خطأ أثناء إضافة النص — التفاصيل في error.log");
        }
    }

    /// <summary>
    /// Turns the click point into a text origin that always stays inside the screen:
    /// Arabic text grows leftwards from the click (natural RTL), other text grows rightwards,
    /// and the result is clamped to the screen with an 8 px margin.
    /// </summary>
    private Point ClampTextAnchor(Point click, string text, double fontSize)
    {
        const double margin = 8;
        var size = AnnotationRenderer.MeasureText(text, fontSize);
        var scaling = _overlay.GetPrimaryScaling();
        if (scaling <= 0)
            scaling = 1.0;
        var pixels = _overlay.GetPrimaryScreenPixels();
        var width = _overlay.ClientSize.Width > 10 ? _overlay.ClientSize.Width : pixels.Width / scaling;
        var height = _overlay.ClientSize.Height > 10 ? _overlay.ClientSize.Height : pixels.Height / scaling;

        var x = AnnotationRenderer.ContainsArabic(text) ? click.X - size.Width : click.X;
        var y = click.Y;
        var maxX = Math.Max(margin, width - size.Width - margin);
        var maxY = Math.Max(margin, height - size.Height - margin);
        x = Math.Clamp(x, margin, maxX);
        y = Math.Clamp(y, margin, maxY);
        return new Point(x, y);
    }

    private async Task SaveImageAsync()
    {
        if (_exiting)
            return;
        try
        {
            _overlay.HideOverlay();
            _toolbar.Hide();
            // Suspend the global Ctrl/Esc hotkeys while the dialog is open so they work
            // normally inside the dialog instead of reaching MeroPen.
            UnregisterDynamicHotkeys();
            FilePickerSaveOptions options = new()
            {
                Title = "حفظ الصورة",
                SuggestedFileName = $"MeroPen_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                DefaultExtension = "png",
                ShowOverwritePrompt = true,
                SuggestedStartLocation = await ResolveSaveStartFolderAsync(),
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("صورة PNG")
                    {
                        Patterns = new[] { "*.png" }
                    }
                }
            };

            IStorageFile? file = null;
            try
            {
                file = await _toolbar.StorageProvider.SaveFilePickerAsync(options);
            }
            finally
            {
                _toolbar.Show();
                SyncOverlayState();
                _toolbar.RaiseAboveOverlay();
                if (_enabled && !_exiting)
                    RegisterDynamicHotkeys();
            }

            if (file is null)
                return;

            using var rendered = RenderCurrent();
            await using (var stream = await file.OpenWriteAsync())
                rendered.Save(stream);
            RememberSaveFolder(file);
            _toolbar.ShowToast("تم حفظ الصورة بنجاح");
        }
        catch (Exception ex)
        {
            ReportUnexpected(ex, "save", null);
            try
            {
                _toolbar.Show();
                SyncOverlayState();
                _toolbar.RaiseAboveOverlay();
                if (_enabled && !_exiting)
                    RegisterDynamicHotkeys();
                _toolbar.ShowToast("تعذر حفظ الصورة — التفاصيل في error.log");
            }
            catch
            {
                // Already logged; never let error recovery crash the app.
            }
        }
    }

    /// <summary>Start folder for the save dialog: last used folder, else Pictures.</summary>
    private async Task<IStorageFolder?> ResolveSaveStartFolderAsync()
    {
        var candidates = new List<string?>();
        if (!string.IsNullOrWhiteSpace(_settings.LastSaveDir))
            candidates.Add(_settings.LastSaveDir);
        candidates.Add(SafePicturesFolder());

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate))
                continue;
            try
            {
                var folder = await _toolbar.StorageProvider.TryGetFolderFromPathAsync(candidate!);
                if (folder is not null)
                    return folder;
            }
            catch
            {
                // Try the next candidate.
            }
        }

        return null;
    }

    private static string? SafePicturesFolder()
    {
        try
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        }
        catch
        {
            return null;
        }
    }

    private void RememberSaveFolder(IStorageFile file)
    {
        try
        {
            var path = file.TryGetLocalPath();
            var dir = string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir))
                return;
            if (string.Equals(_settings.LastSaveDir, dir, StringComparison.OrdinalIgnoreCase))
                return;
            _settings.LastSaveDir = dir;
            SaveSettings();
            DebugLog.Write($"[app] last save dir -> {dir}");
        }
        catch
        {
            // Remembering the folder is best-effort.
        }
    }

    private async Task CopyImageAsync()
    {
        if (_exiting)
            return;
        try
        {
            DebugLog.MaybeThrowFault("copy");
            using var rendered = RenderCurrent();
            await using var stream = new MemoryStream();
            rendered.Save(stream);
            var bytes = stream.ToArray();
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("Image clipboard is currently implemented for Windows.");
            WindowsClipboard.SetPngImage(bytes);
            _toolbar.ShowToast("تم نسخ الصورة إلى الحافظة");
        }
        catch (Exception ex)
        {
            ReportUnexpected(ex, "copy", "تعذر النسخ إلى الحافظة — التفاصيل في error.log");
        }
    }

    private RenderTargetBitmap RenderCurrent()
    {
        var scaling = _overlay.GetPrimaryScaling();
        var width = _overlay.ClientSize.Width;
        var height = _overlay.ClientSize.Height;
        if (width < 10 || height < 10)
        {
            var pixels = _overlay.GetPrimaryScreenPixels();
            width = pixels.Width / scaling;
            height = pixels.Height / scaling;
        }

        return ExportService.Render(_mode, _frozenBackground, _document.Shapes, width, height, scaling);
    }

    private void RepairAutoStart()
    {
        _autoStartEnabled = AutoStartService.IsEnabled();
        if (AutoStartService.IsSupported)
            DebugLog.Write($"[app] autostart enabled={_autoStartEnabled} path={AutoStartService.QuotedExecutablePath}");
        // The repair write goes to the registry, which can occasionally stall for a
        // long time (security software inspects Run entries). Never do it on the UI thread.
        _ = Task.Run(() =>
        {
            try
            {
                AutoStartService.RepairIfEnabled();
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[app] autostart repair failed: {ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    private void SetupTray()
    {
        try
        {
            var icon = new WindowIcon(AssetLoader.Open(new Uri("avares://MeroPen/Assets/icon.png")));
            _tray = new TrayIcon
            {
                Icon = icon,
                ToolTipText = "MeroPen — الكتابة والرسم فوق الشاشة",
                IsVisible = true
            };

            var menu = new NativeMenu();
            var showItem = new NativeMenuItem("إظهار / إخفاء شريط الأدوات");
            showItem.Click += (_, _) => ToggleToolbarVisibility();
            menu.Items.Add(showItem);

            var toggleItem = new NativeMenuItem("تشغيل / إيقاف الرسم (F9)");
            toggleItem.Click += (_, _) => SetEnabled(!_enabled);
            menu.Items.Add(toggleItem);

            var freezeItem = new NativeMenuItem("تجميد الشاشة");
            freezeItem.Click += (_, _) => _ = EnterFreezeAsync();
            menu.Items.Add(freezeItem);

            menu.Items.Add(new NativeMenuItemSeparator());

            var saveItem = new NativeMenuItem("حفظ PNG…");
            saveItem.Click += (_, _) => _ = SaveImageAsync();
            menu.Items.Add(saveItem);

            var copyItem = new NativeMenuItem("نسخ الصورة");
            copyItem.Click += (_, _) => _ = CopyImageAsync();
            menu.Items.Add(copyItem);

            var clearItem = new NativeMenuItem("مسح الكل");
            clearItem.Click += (_, _) => ClearAll();
            menu.Items.Add(clearItem);

            menu.Items.Add(new NativeMenuItemSeparator());

            var autoStartItem = new NativeMenuItem("تشغيل MeroPen مع Windows")
            {
                ToggleType = NativeMenuItemToggleType.CheckBox,
                IsChecked = _autoStartEnabled
            };
            autoStartItem.Click += (_, _) => ToggleAutoStart(autoStartItem);
            _autoStartMenuItem = autoStartItem;
            menu.Items.Add(autoStartItem);

            menu.Items.Add(new NativeMenuItemSeparator());

            var settingsItem = new NativeMenuItem("الإعدادات…");
            settingsItem.Click += (_, _) => OpenSettings();
            menu.Items.Add(settingsItem);

            var exitItem = new NativeMenuItem("إغلاق MeroPen");
            exitItem.Click += (_, _) => ExitApp();
            menu.Items.Add(exitItem);

            _tray.Menu = menu;
            _tray.Clicked += (_, _) => ToggleToolbarVisibility();
            TrayIcon.SetIcons(Application.Current!, new TrayIcons { _tray });
            DebugLog.Write("[app] tray icon registered");
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Tray icon unavailable: " + ex);
            DebugLog.Write("[app] tray icon failed: " + ex.Message);
            ErrorLog.Write("tray", ex);
            _tray = null;
        }
    }

    private async void ToggleAutoStart(NativeMenuItem item)
    {
        // The registry is the single source of truth: toggle against the tracked
        // registry state, not against IsChecked, so native menu auto-toggling cannot
        // make the two disagree.
        if (_autoStartUpdating)
        {
            item.IsChecked = _autoStartEnabled;
            return;
        }
        await SetAutoStartAsync(!_autoStartEnabled);
        item.IsChecked = _autoStartEnabled;
    }

    /// <summary>
    /// Writes the Run key on a background thread. On some machines the registry write
    /// blocks for tens of seconds while security software inspects the new startup
    /// entry, so the UI thread must never wait for it.
    /// </summary>
    private async Task<bool> SetAutoStartAsync(bool target)
    {
        if (_autoStartUpdating)
        {
            _settingsWindow?.SyncAutoStart(_autoStartEnabled);
            return false;
        }

        _autoStartUpdating = true;
        _settingsWindow?.SetAutoStartBusy(true);
        var ok = false;
        try
        {
            var t0 = Stopwatch.GetTimestamp();
            (ok, _autoStartEnabled) = await Task.Run(() =>
            {
                var written = AutoStartService.SetEnabled(target);
                return (written, AutoStartService.IsEnabled());
            });
            var elapsedMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            DebugLog.Write($"[app] autostart toggle target={target} ok={ok} now={_autoStartEnabled} ms={elapsedMs:0.0}");
            if (!ok && target)
                _toolbar.ShowToast("تعذر تغيير التشغيل التلقائي مع Windows");
            else if (ok)
                _toolbar.ShowToast(_autoStartEnabled ? "سيعمل MeroPen تلقائيًا مع Windows" : "تم إلغاء التشغيل التلقائي مع Windows");
        }
        catch (Exception ex)
        {
            _autoStartEnabled = AutoStartService.IsEnabled();
            ReportUnexpected(ex, "autostart", "تعذر تغيير التشغيل التلقائي مع Windows");
        }
        finally
        {
            _autoStartUpdating = false;
            if (_autoStartMenuItem is not null)
                _autoStartMenuItem.IsChecked = _autoStartEnabled;
            _settingsWindow?.SyncAutoStart(_autoStartEnabled);
            _settingsWindow?.SetAutoStartBusy(false);
        }
        return ok;
    }

    private void OpenSettings()
    {
        if (_exiting)
            return;
        try
        {
            if (_settingsWindow is { } existing)
            {
                existing.Activate();
                return;
            }

            var window = new SettingsWindow(new SettingsWindowContext
            {
                GetAutoStart = () => _autoStartEnabled,
                SetAutoStartAsync = SetAutoStartAsync,
                AutoStartSupported = AutoStartService.IsSupported,
                GetAutoCheckUpdates = () => _settings.AutoCheckUpdates,
                SetAutoCheckUpdates = SetAutoCheckUpdates,
                GetSaveFolder = GetSaveFolderDisplay,
                SetSaveFolder = SetSaveFolderFromSettings,
                CheckForUpdates = CheckForUpdatesFromSettingsAsync,
                OpenReleasePage = tag =>
                {
                    var ok = UpdateService.OpenReleasePage(tag);
                    DebugLog.Write($"[app] open release page ok={ok} tag={tag}");
                    return ok;
                },
                OpenProjectPage = () =>
                {
                    var ok = UpdateService.OpenProjectPage();
                    DebugLog.Write($"[app] open project page ok={ok}");
                    return ok;
                },
                ShowToast = message => _toolbar.ShowToast(message)
            });
            _settingsWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_settingsWindow, window))
                    _settingsWindow = null;
                DebugLog.Write("[app] settings closed");
            };
            DebugLog.Write("[app] settings opened");
            window.Show();
            window.Activate();
        }
        catch (Exception ex)
        {
            _settingsWindow = null;
            ReportUnexpected(ex, "settings", "تعذر فتح الإعدادات — التفاصيل في error.log");
        }
    }

    private void SetAutoCheckUpdates(bool enabled)
    {
        if (_settings.AutoCheckUpdates == enabled)
            return;
        _settings.AutoCheckUpdates = enabled;
        SaveSettings();
        DebugLog.Write($"[app] auto check updates={enabled}");
        if (enabled)
            _ = AutoCheckAfterStartupAsync();
    }

    private string GetSaveFolderDisplay()
    {
        var dir = _settings.LastSaveDir;
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            return dir;
        return SafePicturesFolder() ?? "";
    }

    private void SetSaveFolderFromSettings(string? path)
    {
        var normalized = string.IsNullOrWhiteSpace(path) ? null : path;
        if (string.Equals(_settings.LastSaveDir, normalized, StringComparison.OrdinalIgnoreCase))
            return;
        _settings.LastSaveDir = normalized;
        SaveSettings();
        DebugLog.Write($"[app] save folder -> {normalized ?? "(default)"}");
    }

    private async Task<UpdateCheckResult> CheckForUpdatesFromSettingsAsync(CancellationToken ct)
    {
        var result = await UpdateService.CheckForUpdatesAsync(ct);
        if (ct.IsCancellationRequested)
            return result;
        RememberUpdateCheck(result);
        return result;
    }

    private void RememberUpdateCheck(UpdateCheckResult result)
    {
        _settings.LastAutoUpdateCheckUtc = DateTime.UtcNow;
        SaveSettings();
        var error = result.Error is null ? "" : $" error={result.Error}";
        DebugLog.Write($"[update] check status={result.Status} latest={result.LatestVersion ?? "-"} tag={result.TagName ?? "-"}{error}");
    }

    private async Task AutoCheckAfterStartupAsync()
    {
        try
        {
            await Task.Delay(3500, _lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_exiting || !_settings.AutoCheckUpdates)
            return;

        if (_settings.LastAutoUpdateCheckUtc is { } last)
        {
            var elapsed = DateTime.UtcNow - last;
            if (elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromHours(24))
            {
                DebugLog.Write("[update] auto check skipped (checked within 24h)");
                return;
            }
        }

        try
        {
            var result = await UpdateService.CheckForUpdatesAsync(_lifetimeCts.Token);
            if (_exiting || _lifetimeCts.IsCancellationRequested)
                return;
            RememberUpdateCheck(result);
            if (result.Status == UpdateCheckStatus.UpdateAvailable && result.LatestVersion is not null)
            {
                _toolbar.ShowToast($"يتوفر إصدار جديد {result.LatestVersion} — افتح الإعدادات ← التحديثات", 7000);
                _settingsWindow?.ShowUpdateAvailable(result);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[update] auto check failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void ToggleToolbarVisibility()
    {
        if (_exiting)
            return;
        if (_toolbar.IsVisible)
        {
            _toolbar.Hide();
        }
        else
        {
            _toolbar.Show();
            _toolbar.RaiseAboveOverlay();
        }
    }

    private void PositionToolbar()
    {
        if (_exiting || !_toolbar.IsVisible)
            return;

        PixelRect area;
        double scale;
        if (_toolbar.Screens.Primary is { } screen)
        {
            area = screen.WorkingArea;
            scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        }
        else
        {
            area = _overlay.GetPrimaryScreenPixels();
            scale = _overlay.GetPrimaryScaling();
        }

        var width = _toolbar.Bounds.Width > 0 ? _toolbar.Bounds.Width : 920;
        var height = _toolbar.Bounds.Height > 0 ? _toolbar.Bounds.Height : 130;
        var pixelWidth = (int)Math.Ceiling(width * scale);
        var pixelHeight = (int)Math.Ceiling(height * scale);

        int x;
        int y;
        if (_settings.ToolbarX is int savedX && _settings.ToolbarY is int savedY)
        {
            x = Math.Clamp(savedX, area.X, Math.Max(area.X, area.Right - pixelWidth));
            y = Math.Clamp(savedY, area.Y, Math.Max(area.Y, area.Bottom - pixelHeight));
        }
        else
        {
            x = area.X + Math.Max(0, (area.Width - pixelWidth) / 2);
            y = area.Y + (int)Math.Round(14 * scale);
        }

        _toolbar.Position = new PixelPoint(x, y);
        _toolbarPositionApplied = true;
    }

    private void SaveSettings()
    {
        _settings.Tool = _tool.ToString();
        _settings.ColorHex = ToHex(_color);
        _settings.Thickness = _thickness;
        // Only persist the toolbar position once PositionToolbar has actually placed it.
        if (_toolbar is { IsVisible: true } && _toolbarPositionApplied)
        {
            _settings.ToolbarX = _toolbar.Position.X;
            _settings.ToolbarY = _toolbar.Position.Y;
        }
        SettingsService.Save(_settings);
    }

    /// <summary>Called by the global exception guards to log and inform the user.</summary>
    public void ReportUnexpectedError(Exception ex, string context)
    {
        ErrorLog.Write(context, ex);
        try
        {
            _toolbar?.ShowToast("حدث خطأ غير متوقع — التفاصيل في error.log");
        }
        catch
        {
            // Ignore UI failures while reporting an error.
        }
    }

    private void ReportUnexpected(Exception ex, string context, string? userMessage)
    {
        ErrorLog.Write(context, ex);
        if (!string.IsNullOrEmpty(userMessage))
        {
            try
            {
                _toolbar.ShowToast(userMessage);
            }
            catch
            {
                // Ignore UI failures while reporting an error.
            }
        }
    }

    private void ExitApp()
    {
        if (_exiting)
            return;
        _exiting = true;
        SaveSettings();
        try
        {
            _lifetimeCts.Cancel();
        }
        catch
        {
            // Ignore cancellation failures while exiting.
        }
        if (_zOrderWatchdog is not null)
        {
            _zOrderWatchdog.Stop();
            _zOrderWatchdog = null;
        }
        UnregisterDynamicHotkeys();
        _hotkeys.Dispose();
        try
        {
            _tray?.Dispose();
        }
        catch
        {
            // Ignore tray cleanup failures.
        }
        _tray = null;
        _frozenBackground?.Dispose();
        _frozenBackground = null;
        _desktop.Shutdown();
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static double FontSizeForThickness(double thickness) => Math.Clamp(16 + thickness * 2.2, 18, 52);
}
