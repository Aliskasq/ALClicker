using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ALClicker.Models;

namespace ALClicker.Services;

/// <summary>
/// Воспроизведение записанных действий мыши через SendInput.
/// Все точки траектории передаются в исходной последовательности.
/// </summary>
public class Player : IDisposable
{
    private CancellationTokenSource? _cts;
    private Task? _playTask;

    // Состояние зажатых кнопок, чтобы при остановке их отпустить.
    private bool _leftDown, _rightDown, _middleDown;

    public event Action<int, int>? RepeatProgress;      // текущий повтор, всего (0 = бесконечно)
    public event Action<string>? StatusChanged;
    public event Action? Completed;
    public event Action? Stopped;

    public bool IsPlaying => _playTask != null && !_playTask.IsCompleted;

    public Player() { }

    public async Task PlayAsync(List<ClickEvent> events, double speed,
        RepeatMode repeatMode, int repeatCount, CancellationToken externalToken = default)
    {
        if (IsPlaying) return;
        if (events == null || events.Count == 0) return;

        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        var token = _cts.Token;

        StatusChanged?.Invoke("Воспроизведение...");
        _playTask = Task.Run(() => RunLoop(events, speed, repeatMode, repeatCount, token), token);

        try { await _playTask; }
        catch (OperationCanceledException) { /* остановка по запросу */ }
        finally
        {
            ReleaseAllButtons();
            _playTask = null;
            _cts = null;
            StatusChanged?.Invoke("Готово");
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
    }

    /// <summary>
    /// Отменить воспроизведение и дождаться завершения задачи (максимум timeoutMs).
    /// Безопасно вызывать перед Dispose, чтобы не уничтожить CancellationTokenSource
    /// до окончания работы Task.Delay внутри задачи.
    /// </summary>
    public bool StopAndWait(int timeoutMs = 2000)
    {
        Stop();
        if (_playTask == null) return true;
        return _playTask.Wait(timeoutMs);
    }

    private async Task RunLoop(IReadOnlyList<ClickEvent> events, double speed,
        RepeatMode repeatMode, int repeatCount, CancellationToken token)
    {
        int repeatIndex = 0;
        bool infinite = repeatMode == RepeatMode.Infinite;

        while (true)
        {
            if (token.IsCancellationRequested)
            {
                Stopped?.Invoke();
                return;
            }

            repeatIndex++;
            int totalForDisplay = infinite ? 0 : repeatCount;
            RepeatProgress?.Invoke(repeatIndex, totalForDisplay);

            await PlayOnce(events, speed, token);

            if (token.IsCancellationRequested)
            {
                Stopped?.Invoke();
                return;
            }

            if (!infinite && repeatIndex >= repeatCount)
            {
                Completed?.Invoke();
                return;
            }
            // между повторами нет искусственной задержки — следующий начинается сразу
        }
    }

    private async Task PlayOnce(IReadOnlyList<ClickEvent> events, double speed, CancellationToken token)
    {
        var vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        var vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        var vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        var vh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        var scaleX = vw > 1 ? 65535.0 / (vw - 1) : 1.0;
        var scaleY = vh > 1 ? 65535.0 / (vh - 1) : 1.0;

        foreach (var evt in events)
        {
            if (token.IsCancellationRequested) return;

            SendEvent(evt, vx, vy, scaleX, scaleY);

            if (token.IsCancellationRequested) return;

            // задержка до следующего события, с учётом коэффициента скорости
            int delayMs = (int)(evt.DelayMs / speed);
            if (delayMs < 0) delayMs = 0;
            await DelayWithCancel(delayMs, token);
        }
    }

    private void SendEvent(ClickEvent evt, int vx, int vy, double scaleX, double scaleY)
    {
        var input = new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE };

        switch (evt.Type)
        {
            case EventType.Move:
            {
                input.mi.dx = (int)((evt.X - vx) * scaleX);
                input.mi.dy = (int)((evt.Y - vy) * scaleY);
                input.mi.dwFlags = NativeMethods.MOUSEEVENTF_MOVE | NativeMethods.MOUSEEVENTF_ABSOLUTE;
                break;
            }
            case EventType.LeftDown:
                input.mi.dwFlags = NativeMethods.MOUSEEVENTF_LEFTDOWN | NativeMethods.MOUSEEVENTF_ABSOLUTE;
                input.mi.dx = (int)((evt.X - vx) * scaleX);
                input.mi.dy = (int)((evt.Y - vy) * scaleY);
                _leftDown = true;
                break;
            case EventType.LeftUp:
                input.mi.dwFlags = NativeMethods.MOUSEEVENTF_LEFTUP | NativeMethods.MOUSEEVENTF_ABSOLUTE;
                input.mi.dx = (int)((evt.X - vx) * scaleX);
                input.mi.dy = (int)((evt.Y - vy) * scaleY);
                _leftDown = false;
                break;
            case EventType.RightDown:
                input.mi.dwFlags = NativeMethods.MOUSEEVENTF_RIGHTDOWN | NativeMethods.MOUSEEVENTF_ABSOLUTE;
                input.mi.dx = (int)((evt.X - vx) * scaleX);
                input.mi.dy = (int)((evt.Y - vy) * scaleY);
                _rightDown = true;
                break;
            case EventType.RightUp:
                input.mi.dwFlags = NativeMethods.MOUSEEVENTF_RIGHTUP | NativeMethods.MOUSEEVENTF_ABSOLUTE;
                input.mi.dx = (int)((evt.X - vx) * scaleX);
                input.mi.dy = (int)((evt.Y - vy) * scaleY);
                _rightDown = false;
                break;
            case EventType.MiddleDown:
                input.mi.dwFlags = NativeMethods.MOUSEEVENTF_MIDDLEDOWN | NativeMethods.MOUSEEVENTF_ABSOLUTE;
                input.mi.dx = (int)((evt.X - vx) * scaleX);
                input.mi.dy = (int)((evt.Y - vy) * scaleY);
                _middleDown = true;
                break;
            case EventType.MiddleUp:
                input.mi.dwFlags = NativeMethods.MOUSEEVENTF_MIDDLEUP | NativeMethods.MOUSEEVENTF_ABSOLUTE;
                input.mi.dx = (int)((evt.X - vx) * scaleX);
                input.mi.dy = (int)((evt.Y - vy) * scaleY);
                _middleDown = false;
                break;
            case EventType.Wheel:
                input.mi.dwFlags = NativeMethods.MOUSEEVENTF_WHEEL;
                input.mi.mouseData = (uint)evt.WheelDelta;
                input.mi.dx = 0;
                input.mi.dy = 0;
                break;
        }

        NativeMethods.SendInput(1, new[] { input }, System.Runtime.InteropServices.Marshal.SizeOf(input));
    }

    private static async Task DelayWithCancel(int milliseconds, CancellationToken token)
    {
        if (milliseconds <= 0) return;
        // спим маленькими порциями, чтобы реагировать на отмену быстро
        int slept = 0;
        while (slept < milliseconds && !token.IsCancellationRequested)
        {
            int chunk = Math.Min(25, milliseconds - slept);
            await Task.Delay(chunk, token);
            slept += chunk;
        }
    }

    private void ReleaseAllButtons()
    {
        var inputs = new List<NativeMethods.INPUT>();
        void Add(uint flags) =>
            inputs.Add(new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE, mi = { dwFlags = flags | NativeMethods.MOUSEEVENTF_ABSOLUTE, dx = 0, dy = 0 } });

        if (_leftDown) Add(NativeMethods.MOUSEEVENTF_LEFTUP);
        if (_rightDown) Add(NativeMethods.MOUSEEVENTF_RIGHTUP);
        if (_middleDown) Add(NativeMethods.MOUSEEVENTF_MIDDLEUP);

        _leftDown = _rightDown = _middleDown = false;

        if (inputs.Count > 0)
        {
            NativeMethods.SendInput((uint)inputs.Count, inputs.ToArray(),
                System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }
    }

    public void Dispose()
    {
        StopAndWait(2000);      // дождемся завершения задачи перед уничтожением токена
        _cts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
