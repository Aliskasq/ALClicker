using System;

namespace ALClicker.Services;

/// <summary>
/// Глобальные горячие клавиши через RegisterHotKey. Работают даже когда окно свёрнуто/неактивно,
/// так как сообщение WM_HOTKEY поступает в очередь сообщений основного окна приложения.
/// </summary>
public class HotkeyManager : IDisposable
{
    private readonly IntPtr _hWnd;
    private const int IdQ = 1; // Ctrl+Q — запуск/воспроизведение
    private const int IdZ = 2; // Ctrl+Z — остановка

    public event Action? HotkeyQ;
    public event Action? HotkeyZ;

    public bool QRegistered { get; private set; }
    public bool ZRegistered { get; private set; }

    public HotkeyManager(IntPtr hWnd) => _hWnd = hWnd;

    public bool Register()
    {
        bool okQ = NativeMethods.RegisterHotKey(_hWnd, IdQ, NativeMethods.MOD_CONTROL, NativeMethods.VK_Q);
        bool okZ = NativeMethods.RegisterHotKey(_hWnd, IdZ, NativeMethods.MOD_CONTROL, NativeMethods.VK_Z);
        QRegistered = okQ;
        ZRegistered = okZ;
        return okQ && okZ;
    }

    public void Unregister()
    {
        if (QRegistered) NativeMethods.UnregisterHotKey(_hWnd, IdQ);
        if (ZRegistered) NativeMethods.UnregisterHotKey(_hWnd, IdZ);
        QRegistered = false;
        ZRegistered = false;
    }

    /// <summary>
    /// Вызывать из WndProc главной формы при msg == WM_HOTKEY.
    /// </summary>
    public void OnHotkey(IntPtr wParam)
    {
        var id = (int)wParam;
        if (id == IdQ) HotkeyQ?.Invoke();
        else if (id == IdZ) HotkeyZ?.Invoke();
    }

    public void Dispose() => Unregister();
}
