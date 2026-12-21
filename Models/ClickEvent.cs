using System;
using System.Text.Json.Serialization;

namespace ALClicker.Models;

/// <summary>
/// Одно зарегистрированное действие мыши.
/// Какое событие, где (экранные координаты X/Y), задержка до предыдущего события,
/// и для колёса — величина прокрутки.
/// </summary>
public class ClickEvent
{
    public long DelayMs { get; set; }       // задержка с момента предыдущего события (мс)
    public EventType Type { get; set; }     // тип действия
    public int X { get; set; }              // экранная координата X
    public int Y { get; set; }              // экранная координата Y
    public int WheelDelta { get; set; }     // величина прокрутки (только для Wheel)

    [JsonConstructor]
    public ClickEvent(long delayMs, EventType type, int x, int y, int wheelDelta = 0)
    {
        DelayMs = delayMs;
        Type = type;
        X = x;
        Y = y;
        WheelDelta = wheelDelta;
    }
}

public enum EventType
{
    Move,
    LeftDown,
    LeftUp,
    RightDown,
    RightUp,
    MiddleDown,
    MiddleUp,
    Wheel
}
