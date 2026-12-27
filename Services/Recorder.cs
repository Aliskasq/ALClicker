using System;
using System.Collections.Generic;
using System.Threading;
using ALClicker.Models;

namespace ALClicker.Services;

/// <summary>
/// Запись действий мыши через низкоуровневый хук WH_MOUSE_LL.
/// Работает независимо от активного приложения.
/// </summary>
public class Recorder : IDisposable
{
    public const int MaxEvents = 100_000;

    private NativeMethods.HookProc? _hookProc;
    private IntPtr _hHook = IntPtr.Zero;
    private readonly object _lock = new();

    private bool _isRecording;
    private bool _isPlaying;        // во время воспроизведения не пишем собственные события
    private DateTime _lastEventTime;
    private readonly List<ClickEvent> _events = new();
    private IntPtr _ownerWnd = IntPtr.Zero;   // окно ALClicker, чтобы не записывать свои клики

    public event Action<ClickEvent>? EventRecorded;
    public event Action<int>? LimitReached;      // количество событий
    public event Action<bool>? StateChanged;     // isRecording

    public bool IsRecording
    {
        get => _isRecording;
        private set
        {
            if (_isRecording != value) { _isRecording = value; StateChanged?.Invoke(value); }
        }
    }
    public int EventCount => _events.Count;
    public IReadOnlyList<ClickEvent> Events => _events;

    public void SetPlaying(bool playing) => _isPlaying = playing;

    /// <summary>
    /// Указать окно ALClicker, события мыши внутри которого не записываются.
    /// </summary>
    public void SetOwnerWindow(IntPtr hWnd) => _ownerWnd = hWnd;

    public void StartRecording()
    {
        lock (_lock)
        {
            if (_isRecording) return;
            _events.Clear();
            _lastEventTime = DateTime.UtcNow;
            IsRecording = true;

            _hookProc = HookCallback;
            _hHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL, _hookProc,
                NativeMethods.GetModuleHandle(null), 0);

            if (_hHook == IntPtr.Zero)
            {
                IsRecording = false;
                throw new InvalidOperationException("Не удалось установить хук мыши.");
            }
        }
    }

    public void StopRecording()
    {
        lock (_lock)
        {
            if (!_isRecording) return;
            IsRecording = false;
            if (_hHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hHook);
                _hHook = IntPtr.Zero;
            }
            _hookProc = null;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _isRecording && !_isPlaying)
        {
            var info = MarshalHelper.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);

            // Не записываем события, произошедшие внутри собственного окна ALClicker,
            // чтобы интерфейс не зациклился на своих кликах/перемещениях.
            if (_ownerWnd != IntPtr.Zero)
            {
                if (NativeMethods.GetWindowRect(_ownerWnd, out var rect))
                {
                    if (info.pt.X >= rect.Left && info.pt.X < rect.Right &&
                        info.pt.Y >= rect.Top && info.pt.Y < rect.Bottom)
                    {
                        return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
                    }
                }
            }

            var evt = ConvertEvent(wParam, info);
            if (evt != null)
            {
                lock (_lock)
                {
                    if (!_isRecording) return IntPtr.Zero;
                    long delay = (long)(DateTime.UtcNow - _lastEventTime).TotalMilliseconds;
                    if (delay < 0) delay = 0;
                    evt.DelayMs = delay;
                    _lastEventTime = DateTime.UtcNow;

                    _events.Add(evt);
                    EventRecorded?.Invoke(evt);

                    if (_events.Count >= MaxEvents)
                    {
                        IsRecording = false;
                        NativeMethods.UnhookWindowsHookEx(_hHook);
                        _hHook = IntPtr.Zero;
                        _hookProc = null;
                        LimitReached?.Invoke(_events.Count);
                    }
                }
            }
        }
        return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private static ClickEvent? ConvertEvent(IntPtr wParam, NativeMethods.MSLLHOOKSTRUCT info)
    {
        var msg = (int)wParam;

        return msg switch
        {
            NativeMethods.WM_MOUSEMOVE => new ClickEvent(0, EventType.Move, info.pt.X, info.pt.Y),
            NativeMethods.WM_LBUTTONDOWN => new ClickEvent(0, EventType.LeftDown, info.pt.X, info.pt.Y),
            NativeMethods.WM_LBUTTONUP => new ClickEvent(0, EventType.LeftUp, info.pt.X, info.pt.Y),
            NativeMethods.WM_RBUTTONDOWN => new ClickEvent(0, EventType.RightDown, info.pt.X, info.pt.Y),
            NativeMethods.WM_RBUTTONUP => new ClickEvent(0, EventType.RightUp, info.pt.X, info.pt.Y),
            NativeMethods.WM_MBUTTONDOWN => new ClickEvent(0, EventType.MiddleDown, info.pt.X, info.pt.Y),
            NativeMethods.WM_MBUTTONUP => new ClickEvent(0, EventType.MiddleUp, info.pt.X, info.pt.Y),
            NativeMethods.WM_MOUSEWHEEL =>
                new ClickEvent(0, EventType.Wheel, info.pt.X, info.pt.Y, GetWheelDelta(info.mouseData)),
            _ => null
        };
    }

    private static int GetWheelDelta(int mouseData) => (short)(mouseData >> 16);

    public void Dispose()
    {
        StopRecording();
        GC.SuppressFinalize(this);
    }
}

// Минимальный маршаллер структуры из IntPtr (без зависимости от Marshaling в целевой сборке)
internal static class MarshalHelper
{
    public static T PtrToStructure<T>(IntPtr ptr) where T : struct
    {
        var obj = new T();
        var size = System.Runtime.InteropServices.Marshal.SizeOf(obj);
        var copy = new byte[size];
        System.Runtime.InteropServices.Marshal.Copy(ptr, copy, 0, size);
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(copy, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            return (T)System.Runtime.InteropServices.Marshal.PtrToStructure(handle.AddrOfPinnedObject(), typeof(T))!;
        }
        finally
        {
            handle.Free();
        }
    }
}
