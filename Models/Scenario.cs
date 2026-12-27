using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace ALClicker.Models;

/// <summary>
/// Сохранённый сценарий: название, события, настройки скорости и повторений.
/// </summary>
public class Scenario
{
    public Guid Id { get; set; } = Guid.NewGuid();    // уникальный идентификатор сценария
    public string Name { get; set; } = string.Empty;
    public List<ClickEvent> Events { get; set; } = new();
    public double Speed { get; set; } = 1.0;          // 1.0x .. 3.0x
    public RepeatMode RepeatMode { get; set; } = RepeatMode.Finite;
    public int RepeatCount { get; set; } = 1;         // используется при Finite
    public int CustomRepeatCount { get; set; } = 1;   // произвольное число

    [JsonConstructor]
    public Scenario() { }
}

public enum RepeatMode
{
    Finite,
    Infinite
}

public static class RepeatOptions
{
    /// <summary>
    /// Преддустановленные варианты количества повторений.
    /// </summary>
    public static readonly int[] Presets = { 1, 2, 3, 5, 10, 20, 50, 100 };

    public static string Label(int count) => count.ToString();
    public static string InfiniteLabel() => "Бесконечно";
}
