// [ai-assisted]
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Фоново дожимает диалог «Сохранить изменения?» при закрытии Revit:
/// нажимает «Нет» (без сохранения) или «Да», если закрытие заказали с сохранением.
/// </summary>
internal static class SaveDialogCloser
{
    public static void Begin(int processId, bool saveChanges, TimeSpan? timeout = null)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await WatchAsync(processId, saveChanges, timeout ?? TimeSpan.FromSeconds(120)).ConfigureAwait(false);
            }
            catch
            {
                // Фоновой дожим не должен ронять MCP-server.
            }
        });
    }

    private static async Task WatchAsync(int processId, bool saveChanges, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (!ProcessIsAlive(processId))
            {
                return;
            }

            foreach (var window in GetProcessWindows(processId))
            {
                if (!IsSaveDialog(window))
                {
                    continue;
                }

                var button = FindButton(window, saveChanges ? YesLabels : NoLabels);
                if (button != IntPtr.Zero)
                {
                    SendMessage(button, BmClick, IntPtr.Zero, IntPtr.Zero);
                }
            }

            await Task.Delay(400).ConfigureAwait(false);
        }
    }

    private static readonly string[] YesLabels = { "да", "yes", "save", "сохранить" };
    private static readonly string[] NoLabels = { "нет", "no", "don't save", "do not save", "не сохранять" };

    private static bool IsSaveDialog(IntPtr window)
    {
        var text = ReadAllText(window);
        return text.Contains("сохранить изменени", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("save changes", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("сохранить файл", StringComparison.OrdinalIgnoreCase);
    }

    private static IntPtr FindButton(IntPtr window, string[] labels)
    {
        var found = IntPtr.Zero;
        EnumChildWindows(window, (handle, _) =>
        {
            if (found != IntPtr.Zero)
            {
                return false;
            }

            var className = ReadClassName(handle);
            if (!className.Contains("button", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var text = (ReadWindowText(handle) ?? string.Empty).Replace("&", string.Empty).Replace('_', ' ').Trim();
            foreach (var label in labels)
            {
                if (text.Equals(label, StringComparison.OrdinalIgnoreCase))
                {
                    found = handle;
                    return false;
                }
            }

            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static string ReadAllText(IntPtr window)
    {
        var builder = new StringBuilder(ReadWindowText(window) ?? string.Empty);
        EnumChildWindows(window, (handle, _) =>
        {
            builder.Append('\n').Append(ReadWindowText(handle));
            return true;
        }, IntPtr.Zero);
        return builder.ToString();
    }

    private static bool ProcessIsAlive(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static List<IntPtr> GetProcessWindows(int processId)
    {
        var windows = new List<IntPtr>();
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var windowProcessId);
            if (windowProcessId == processId && IsWindowVisible(handle))
            {
                windows.Add(handle);
            }

            return true;
        }, IntPtr.Zero);
        return windows;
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

    private const int BmClick = 0x00F5;

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr parameter);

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

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);
}
