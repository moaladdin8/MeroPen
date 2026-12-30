using MeroPen.Platform;

namespace MeroPen.Services;

public sealed class HotkeyManager : IDisposable
{
    public const int IdToggle = 1;
    public const int IdUndo = 2;
    public const int IdRedo = 3;
    public const int IdSave = 4;
    public const int IdCopy = 5;
    public const int IdClear = 6;
    public const int IdExit = 7;

    public const uint VkF9 = 0x78;
    public const uint VkEscape = 0x1B;
    public const uint VkZ = 0x5A;
    public const uint VkY = 0x59;
    public const uint VkS = 0x53;
    public const uint VkC = 0x43;
    public const uint VkE = 0x45;

    private readonly Dictionary<int, Action> _actions = new();
    private readonly HashSet<int> _registered = new();
    private IntPtr _hwnd;

    public bool IsAttached => _hwnd != IntPtr.Zero;

    public void Attach(IntPtr hwnd)
    {
        _hwnd = hwnd;
    }

    public bool Register(int id, uint modifiers, uint virtualKey, Action action)
    {
        if (_hwnd == IntPtr.Zero || !OperatingSystem.IsWindows())
            return false;

        if (_registered.Contains(id))
        {
            _actions[id] = action;
            return true;
        }

        if (!Win32.RegisterHotKey(_hwnd, id, modifiers | Win32.MOD_NOREPEAT, virtualKey))
        {
            var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            DebugLog.Write($"[hotkeys] RegisterHotKey failed id={id} mod=0x{modifiers:X} vk=0x{virtualKey:X} error={error}");
            return false;
        }

        DebugLog.Write($"[hotkeys] RegisterHotKey ok id={id} mod=0x{modifiers:X} vk=0x{virtualKey:X}");
        _registered.Add(id);
        _actions[id] = action;
        return true;
    }

    public void Unregister(int id)
    {
        if (!_registered.Remove(id))
            return;

        if (_hwnd != IntPtr.Zero && OperatingSystem.IsWindows())
            Win32.UnregisterHotKey(_hwnd, id);
    }

    public void UnregisterAll()
    {
        foreach (var id in _registered.ToArray())
            Unregister(id);
    }

    public bool Handle(int id)
    {
        DebugLog.Write($"[hotkeys] WM_HOTKEY id={id} known={_actions.ContainsKey(id)}");
        if (!_actions.TryGetValue(id, out var action))
            return false;
        action();
        return true;
    }

    public void Dispose()
    {
        UnregisterAll();
        _actions.Clear();
        _hwnd = IntPtr.Zero;
    }
}
