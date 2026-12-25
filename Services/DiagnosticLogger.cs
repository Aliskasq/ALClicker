using System;
using System.Diagnostics;
using System.IO;

namespace ALClicker.Services;

/// <summary>
/// Простой диагностический логгер ALClicker.
/// Каждая запись содержит метку времени, категорию и сообщение.
/// Пишется в файл %APPDATA%\ALClicker\alclicker.log и в отладчик (Debug.WriteLine),
/// чтобы на целевой машине Windows можно было отследить, на каком именно этапе
/// прерывается создание или сохранение сценария.
/// Логирование никогда не должно прерывать работу приложения.
/// </summary>
public static class DiagnosticLogger
{
    private static readonly object _lock = new();
    private static string? _logPath;

    public static string LogPath
    {
        get
        {
            if (_logPath == null)
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                var dir = Path.Combine(appData, "ALClicker");
                try { Directory.CreateDirectory(dir); }
                catch { /* папку логов создать не удалось — пишем только в отладчик */ }
                _logPath = Path.Combine(dir, "alclicker.log");
            }
            return _logPath;
        }
    }

    public static void Log(string category, string message)
    {
        var line = $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff}] [{category}] {message}";

        try
        {
            Debug.WriteLine(line);
        }
        catch { }

        if (string.IsNullOrEmpty(LogPath)) return;
        try
        {
            lock (_lock)
            {
                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
        }
        catch { /* запись в лог не должна ломать работу приложения */ }
    }
}
