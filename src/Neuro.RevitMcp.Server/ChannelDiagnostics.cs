// [ai-assisted]
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Собирает причину мёртвого канала: жив ли процесс, есть ли модальные диалоги,
/// что пишет журнал add-in. Текст идёт в ответ об ошибке, чтобы не расследовать вручную.
/// </summary>
internal static class ChannelDiagnostics
{
    public static string Describe(RevitEndpoint endpoint)
    {
        var parts = new List<string>();
        var alive = false;
        var responding = false;
        string? mainTitle = null;
        try
        {
            using var process = Process.GetProcessById(endpoint.ProcessId);
            alive = !process.HasExited;
            if (alive)
            {
                process.Refresh();
                responding = process.Responding;
                mainTitle = process.MainWindowTitle;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            alive = false;
        }

        if (!alive)
        {
            parts.Add("Процесс Revit " + endpoint.ProcessId + " уже завершён. Запусти заново через launch_revit.");
            return string.Join(' ', parts);
        }

        parts.Add(responding
            ? "Процесс жив и отвечает."
            : "Процесс жив, но не отвечает (UI-поток занят).");

        var dialogs = FindDialogs(endpoint.ProcessId);
        if (dialogs.Count > 0)
        {
            parts.Add("Открытые диалоги: " + string.Join("; ", dialogs) +
                      ". Модальный диалог блокирует выполнение команд — закрой его (finish_revit_startup закрывает известные стартовые).");
        }

        if (!string.IsNullOrWhiteSpace(mainTitle))
        {
            parts.Add("Заголовок окна: \"" + mainTitle + "\".");
        }

        var logTail = ReadLogTail();
        if (!string.IsNullOrWhiteSpace(logTail))
        {
            parts.Add("Журнал add-in: " + logTail);
        }

        parts.Add("Не повторяй тот же вызов вслепую — сначала устрани причину.");
        return string.Join(' ', parts);
    }

    private static List<string> FindDialogs(int processId)
    {
        var dialogs = new List<string>();
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var windowProcessId);
            if (windowProcessId != processId || !IsWindowVisible(handle))
            {
                return true;
            }

            var className = ReadClassName(handle);
            if (!string.Equals(className, "#32770", StringComparison.Ordinal))
            {
                return true;
            }

            var title = ReadWindowText(handle);
            dialogs.Add(string.IsNullOrWhiteSpace(title) ? "(диалог без заголовка)" : "\"" + title + "\"");
            return true;
        }, IntPtr.Zero);
        return dialogs;
    }

    private static string ReadLogTail()
    {
        try
        {
            var logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Neuro",
                "RevitMcp",
                "logs",
                "addin.log");
            if (!File.Exists(logPath))
            {
                return string.Empty;
            }

            using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = Math.Min(stream.Length, 2048);
            stream.Seek(-length, SeekOrigin.End);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd();
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return string.Join(" | ", lines.TakeLast(2));
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }

    private static string ReadWindowText(IntPtr handle)
    {
        var length = GetWindowTextLength(handle);
        var buffer = new StringBuilder(Math.Max(256, length + 1));
        GetWindowText(handle, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static string ReadClassName(IntPtr handle)
    {
        var buffer = new StringBuilder(256);
        GetClassName(handle, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern int GetWindowThreadProcessId(IntPtr handle, out int processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr handle, StringBuilder text, int maxCount);
}
