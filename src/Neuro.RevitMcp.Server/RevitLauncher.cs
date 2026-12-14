// [ai-assisted]
using System.Diagnostics;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Запускает копию Revit, если такой год ещё не открыт. Уже запущенный Revit не закрывает.
/// </summary>
public static class RevitLauncher
{
    /// <summary>
    /// Запускает Revit выбранного года. По умолчанию это полный Revit. viewer запускает режим просмотра.
    /// При forceNewInstance разрешает отдельную копию рядом с уже запущенной.
    /// </summary>
    public static string Launch(
        int year,
        string? modelPath,
        bool forceNewInstance = false,
        bool autoCloseStartupDialogs = true,
        bool viewer = false,
        int startupTimeoutSeconds = 120)
    {
        if (year < 2020 || year > 2027)
        {
            return "Год Revit должен быть от 2020 до 2027.";
        }

        if (startupTimeoutSeconds is < 1 or > 900)
        {
            return "startupTimeoutSeconds должен быть в диапазоне 1–900.";
        }

        if (!forceNewInstance && RevitCatalog.Alive().Any(endpoint => endpoint.Year == year))
        {
            return "Revit " + year + " уже запущен, канал открыт. Вторую копию не стартую без forceNewInstance.";
        }

        if (!forceNewInstance && YearIsRunning(year))
        {
            return "Revit " + year + " уже запущен, но канал пока не поднялся. Проверь доверие плагину или используй finish_revit_startup. Вторую копию не стартую без forceNewInstance.";
        }

        var executable = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Autodesk",
            "Revit " + year,
            "Revit.exe");
        if (!File.Exists(executable))
        {
            return "Не найден " + executable + ".";
        }

        var arguments = viewer ? "/viewer /language RUS" : "/language RUS";
        if (!string.IsNullOrWhiteSpace(modelPath))
        {
            if (!File.Exists(modelPath))
            {
                return "Файл не найден: " + modelPath + ".";
            }

            arguments = "\"" + modelPath + "\" " + arguments;
        }

        var process = Process.Start(new ProcessStartInfo
        {
            FileName = executable,
            Arguments = arguments,
            UseShellExecute = true
        });
        if (process is null)
        {
            return "Не удалось запустить Revit " + year + ".";
        }

        try
        {
            StartupTracker.RegisterLaunch(
                process.Id,
                process.StartTime.ToUniversalTime(),
                year,
                modelPath,
                viewer,
                autoCloseStartupDialogs,
                startupTimeoutSeconds);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }

        if (autoCloseStartupDialogs)
        {
            StartupDialogCloser.Begin(process.Id, TimeSpan.FromSeconds(startupTimeoutSeconds), closeViewerWarning: viewer);
        }

        var mode = viewer ? "Revit Viewer" : "полный Revit";
        return "Запущен " + mode + " " + year + ", процесс " + process.Id +
               ". Режим взят из сохранённой настройки. Статус смотри через get_startup_status или wait_until_ready с этим processId.";
    }

    private static bool YearIsRunning(int year)
    {
        foreach (var process in Process.GetProcessesByName("Revit"))
        {
            using (process)
            {
                string? path;
                try
                {
                    path = process.MainModule?.FileName;
                }
                catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    continue;
                }

                if (path is not null && path.IndexOf("Revit " + year + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
