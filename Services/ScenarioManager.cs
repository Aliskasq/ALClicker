using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ALClicker.Models;

namespace ALClicker.Services;

/// <summary>
/// Локальное хранение сценариев в пользовательском профиле Windows
/// (%APPDATA%\ALClicker\Scenarios\). Формат JSON.
/// </summary>
public class ScenarioManager : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _scenariosDir;
    private readonly object _lock = new();

    /// <summary>
    /// Максимальное количество одновременно хранящихся сценариев.
    /// Старые сценарии не удаляются и не перезаписываются автоматически.
    /// </summary>
    public const int MaxScenarios = 20;

    public ScenarioManager()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _scenariosDir = Path.Combine(appData, "ALClicker", "Scenarios");
        try { Directory.CreateDirectory(_scenariosDir); }
        catch { /* папка будет создана при первом сохранении */ }
        DiagnosticLogger.Log("Storage", $"ScenarioManager создан. ScenariosDir={_scenariosDir}");
    }

    public string ScenariosDir => _scenariosDir;

    /// <summary>
    /// Количество сохранённых сценариев.
    /// </summary>
    public int SavedCount
    {
        get
        {
            lock (_lock)
            {
                try { return ListScenarioNamesUnlocked().Count; }
                catch { return 0; }
            }
        }
    }

    private List<string> ListScenarioNamesUnlocked()
    {
        if (!Directory.Exists(_scenariosDir)) return new List<string>();
        var result = new List<string>();
        foreach (var file in Directory.GetFiles(_scenariosDir, "*.json"))
        {
            result.Add(Path.GetFileNameWithoutExtension(file));
        }
        result.Sort();
        return result;
    }

    public List<string> ListScenarioNames()
    {
        lock (_lock)
        {
            try
            {
                var result = ListScenarioNamesUnlocked();
                DiagnosticLogger.Log("Storage", $"ListScenarioNames: возвращено {result.Count} имён сценариев");
                return result;
            }
            catch { return new List<string>(); }
        }
    }

    public bool Exists(string name)
    {
        lock (_lock)
        {
            return File.Exists(PathFor(name));
        }
    }

    /// <summary>
    /// Загрузить сценарий с проверкой целостности.
    /// Возвращает null и сообщает об ошибке, если файл повреждён.
    /// </summary>
    public (Scenario? Scenario, string? Error) Load(string name)
    {
        lock (_lock)
        {
            var path = PathFor(name);
            if (!File.Exists(path))
            {
                DiagnosticLogger.Log("Storage", $"Load: сценарий \"{name}\" не найден по пути {path}");
                return (null, $"Сценарий «{name}» не найден.");
            }
            try
            {
                var json = File.ReadAllText(path);
                var scenario = JsonSerializer.Deserialize<Scenario>(json, JsonOptions);
                if (scenario == null || string.IsNullOrWhiteSpace(scenario.Name))
                    return (null, "Некорректные данные сценария (отсутствует название).");
                if (scenario.Events == null)
                    scenario.Events = new List<ClickEvent>();
                // Нормализация настроек
                if (scenario.Speed <= 0) scenario.Speed = 1.0;
                if (scenario.RepeatCount < 1) scenario.RepeatCount = 1;
                scenario.Name = scenario.Name.Trim();
                DiagnosticLogger.Log("Storage", $"Load: сценарий \"{scenario.Name}\" загружен, события={scenario.Events.Count}");
                return (scenario, null);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Log("Storage", $"Load: ошибка чтения сценария \"{name}\": {ex.Message}");
                return (null, $"Ошибка чтения сценария: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Сохранить (создать или перезаписать) сценарий.
    /// </summary>
    public (bool Success, string? Error) Save(Scenario scenario)
    {
        lock (_lock)
        {
            try
            {
                if (!Directory.Exists(_scenariosDir))
                    Directory.CreateDirectory(_scenariosDir);
                if (string.IsNullOrWhiteSpace(scenario.Name))
                    return (false, "Название сценария не может быть пустым.");
                scenario.Name = scenario.Name.Trim();
                var path = PathFor(scenario.Name);
                DiagnosticLogger.Log("Storage", $"Save: начало записи \"{scenario.Name}\" (события={scenario.Events.Count}) в {path}");
                try
                {
                    var json = JsonSerializer.Serialize(scenario, JsonOptions);
                    // Пишем во временный файл в той же папке, а затем атомарно замещаем цель.
                    // Так существующий сценарий не пострадает, если место на диске закончится
                    // в процессе записи нового файла.
                    var tempPath = path + ".tmp";
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, path, overwrite: true);
                    DiagnosticLogger.Log("Storage", $"Save: сценарий \"{scenario.Name}\" успешно сохранён в {path}");
                    return (true, null);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.IO.DriveNotFoundException)
                {
                    try { File.Delete(path + ".tmp"); } catch { }
                    DiagnosticLogger.Log("Storage", $"Save: ошибка записи сценария: {ex.Message}");
                    return (false, "Не удалось сохранить сценарий: не хватает памяти или места на диске. Старые сценарии не повреждены.");
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Log("Storage", $"Save: ошибка записи сценария: {ex.Message}");
                return (false, $"Ошибка сохранения: {ex.Message}");
            }
        }
    }

    public (bool Success, string? Error) Delete(string name)
    {
        lock (_lock)
        {
            try
            {
                var path = PathFor(name);
                if (!File.Exists(path))
                {
                    DiagnosticLogger.Log("Storage", $"Delete: файл не найден {path}");
                    return (false, "Файл не найден.");
                }
                File.Delete(path);
                DiagnosticLogger.Log("Storage", $"Delete: сценарий \"{name}\" удалён ({path})");
                return (true, null);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Log("Storage", $"Delete: ошибка удаления \"{name}\": {ex.Message}");
                return (false, $"Ошибка удаления: {ex.Message}");
            }
        }
    }

    public (bool Success, string? Error) Rename(string oldName, string newName)
    {
        lock (_lock)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(newName)) return (false, "Новое название не может быть пустым.");
                newName = newName.Trim();
                var oldPath = PathFor(oldName);
                var newPath = PathFor(newName);
                if (!File.Exists(oldPath))
                {
                    DiagnosticLogger.Log("Storage", $"Rename: исходный сценарий не найден {oldPath}");
                    return (false, "Исходный сценарий не найден.");
                }
                if (File.Exists(newPath))
                {
                    DiagnosticLogger.Log("Storage", $"Rename: цель уже существует {newPath}");
                    return (false, "Сценарий с таким названием уже существует.");
                }
                File.Move(oldPath, newPath);
                DiagnosticLogger.Log("Storage", $"Rename: \"{oldName}\" → \"{newName}\"");
                return (true, null);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Log("Storage", $"Rename: ошибка переименования \"{oldName}\" → \"{newName}\": {ex.Message}");
                return (false, $"Ошибка переименования: {ex.Message}");
            }
        }
    }

    private string PathFor(string name) => Path.Combine(_scenariosDir, SanitizeFileName(name) + ".json");

    private static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        if (string.IsNullOrEmpty(name)) name = "scenario";
        return name;
    }

    public void Dispose() { }
}
