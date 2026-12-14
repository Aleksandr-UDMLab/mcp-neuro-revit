// [ai-assisted]
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Фоново закрывает известные стартовые диалоги Revit через Win32-сообщения, без мыши и фокуса.
/// </summary>
internal static class StartupDialogCloser
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(120);

    public static void Begin(int processId, TimeSpan? timeout = null, bool closeViewerWarning = true)
    {
        var processStartUtc = TryGetProcessStartUtc(processId);
        _ = Task.Run(async () =>
        {
            try
            {
                await CloseKnownDialogsAsync(processId, timeout ?? DefaultTimeout, closeViewerWarning, processStartUtc).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                if (processStartUtc is not null)
                {
                    StartupTracker.NoteError(processId, processStartUtc.Value,
                        "Автозакрытие стартовых диалогов завершилось сбоем " + exception.GetType().Name + ": " + exception.Message);
                }
                // Фоновое автозакрытие не должно ронять MCP-server.
            }
        });
    }

    public static async Task<StartupDialogCloseResult> CloseKnownDialogsAsync(
        int processId,
        TimeSpan timeout,
        bool closeViewerWarning = true,
        DateTime? knownProcessStartUtc = null)
    {
        var result = new StartupDialogCloseResult();
        var deadline = DateTime.UtcNow + timeout;
        var clicked = new HashSet<long>();
        var processStartUtc = knownProcessStartUtc ?? TryGetProcessStartUtc(processId);
        if (processStartUtc is not null)
        {
            StartupTracker.RegisterCloser(processId, processStartUtc.Value, Math.Max(1, (int)Math.Round(timeout.TotalSeconds)));
        }

        void DialogSeen(string kind, string? title)
        {
            if (processStartUtc is not null)
            {
                StartupTracker.DialogSeen(processId, processStartUtc.Value, kind, title);
            }
        }

        void ClickSent(string kind, string buttonText)
        {
            if (processStartUtc is not null)
            {
                StartupTracker.ClickSent(processId, processStartUtc.Value, kind, buttonText);
            }
        }

        var instanceFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Neuro",
            "RevitMcp",
            "instances",
            processId + ".json");

        while (DateTime.UtcNow < deadline)
        {
            if (!ProcessIsAlive(processId))
            {
                result.ProcessExited = true;
                if (processStartUtc is not null)
                {
                    StartupTracker.CloserFinished(processId, processStartUtc.Value, result);
                }

                return result;
            }

            foreach (var window in GetProcessWindows(processId))
            {
                var snapshot = WindowSnapshot.Read(window);
                var alwaysLoad = snapshot.Controls.FirstOrDefault(control => IsAlwaysLoadButton(control.Text));
                if (alwaysLoad.Handle != IntPtr.Zero)
                {
                    DialogSeen("addinTrust", snapshot.Title);
                    if (clicked.Add(alwaysLoad.Handle.ToInt64()))
                    {
                        ClickButton(alwaysLoad.Handle);
                        ClickSent("addinTrust", alwaysLoad.Text);
                        result.AlwaysLoadClicks++;
                    }

                    continue;
                }

                if (LooksLikeTrustDialog(snapshot) && TryFindLeftmostPushButton(snapshot, out var trustButton))
                {
                    DialogSeen("addinTrust", snapshot.Title);
                    if (clicked.Add(trustButton.Handle.ToInt64()))
                    {
                        ClickButton(trustButton.Handle);
                        ClickSent("addinTrust", trustButton.Text);
                        result.AlwaysLoadClicks++;
                    }

                    continue;
                }

                if (LooksLikeMissingLicenseDialog(snapshot))
                {
                    DialogSeen("missingLicense", snapshot.Title);
                    continue;
                }

                // [ai-assisted] Диалог ненайденных связей: «Игнорировать и продолжить открытие проекта»
                var ignoreButton = snapshot.Controls.FirstOrDefault(control => IsIgnoreAndContinueButton(control.Text));
                if (ignoreButton.Handle != IntPtr.Zero && LooksLikeUnresolvedLinksDialog(snapshot))
                {
                    DialogSeen("unresolvedLinks", snapshot.Title);
                    if (clicked.Add(ignoreButton.Handle.ToInt64()))
                    {
                        ClickButton(ignoreButton.Handle);
                        ClickSent("unresolvedLinks", ignoreButton.Text);
                        result.UnresolvedLinksClicks++;
                    }

                    continue;
                }

                var closeButton = snapshot.Controls.FirstOrDefault(control => IsCloseButton(control.Text));
                if (closeViewerWarning && closeButton.Handle != IntPtr.Zero && LooksLikeViewerDialog(snapshot))
                {
                    DialogSeen("viewerWarning", snapshot.Title);
                    if (clicked.Add(closeButton.Handle.ToInt64()))
                    {
                        ClickButton(closeButton.Handle);
                        ClickSent("viewerWarning", closeButton.Text);
                        result.ViewerCloseClicks++;
                    }
                }
            }

            if (File.Exists(instanceFile))
            {
                result.ChannelReady = true;
            }

            await Task.Delay(500).ConfigureAwait(false);
        }

        result.TimedOut = true;
        result.ChannelReady = File.Exists(instanceFile);
        if (processStartUtc is not null)
        {
            StartupTracker.CloserFinished(processId, processStartUtc.Value, result);
        }

        return result;
    }

    private static DateTime? TryGetProcessStartUtc(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.HasExited ? null : process.StartTime.ToUniversalTime();
        }
        catch
        {
            return null;
        }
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

    private static bool IsAlwaysLoadButton(string text)
    {
        var normalized = Normalize(text);
        return normalized.Contains("всегда загружать", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("загружать всегда", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("всегда загрузить", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("always load", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCloseButton(string text)
    {
        var normalized = Normalize(text).Trim();
        return normalized.Equals("закрыть", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("close", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeTrustDialog(WindowSnapshot snapshot)
    {
        var text = snapshot.AllText;
        return text.Contains(".dll", StringComparison.OrdinalIgnoreCase) &&
               (text.Contains("довер", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("источник", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("издател", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("publisher", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("security", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("add-in", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("надстрой", StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeMissingLicenseDialog(WindowSnapshot snapshot)
    {
        var text = snapshot.AllText;
        return text.Contains("лицензия не", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("не удалось получить лицензию", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("запустить в режиме просмотра", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("license not", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("unable to obtain a license", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("checkout failed", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("start in viewer", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("launch in viewer", StringComparison.OrdinalIgnoreCase);
    }

    // [ai-assisted]
    private static bool IsIgnoreAndContinueButton(string text)
    {
        var normalized = Normalize(text);
        return normalized.Contains("игнорировать и продолжить открытие проекта", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("ignore and continue opening the project", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("игнорировать и продолжить", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("ignore and continue", StringComparison.OrdinalIgnoreCase);
    }

    // [ai-assisted]
    private static bool LooksLikeUnresolvedLinksDialog(WindowSnapshot snapshot)
    {
        var title = Normalize(snapshot.Title).Trim();
        if (title.Equals("необработанные ссылки", StringComparison.OrdinalIgnoreCase) ||
            title.Equals("unresolved links", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var text = snapshot.AllText;
        return text.Contains("необработанные связи", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("unresolved link", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("не удается найти связанный файл", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("unresolved references", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeViewerDialog(WindowSnapshot snapshot)
    {
        var text = snapshot.AllText;
        return text.Contains("viewer", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("режим просмотра", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("только для просмотра", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("просмотрщик", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("статус используемой лицензии revit", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("license status", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryFindLeftmostPushButton(WindowSnapshot snapshot, out WindowControl button)
    {
        var buttons = snapshot.Controls
            .Where(control => control.ClassName.Contains("button", StringComparison.OrdinalIgnoreCase))
            .OrderBy(control => control.Left)
            .Take(3)
            .ToList();
        if (buttons.Count >= 3)
        {
            button = buttons[0];
            return true;
        }

        button = default;
        return false;
    }

    private static string Normalize(string text)
    {
        return (text ?? string.Empty).Replace("&", string.Empty).Replace('_', ' ');
    }

    private static void ClickButton(IntPtr handle)
    {
        SendMessage(handle, BmClick, IntPtr.Zero, IntPtr.Zero);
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
    private static extern bool GetWindowRect(IntPtr handle, out Rect rectangle);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private readonly struct WindowControl
    {
        public IntPtr Handle { get; init; }
        public string Text { get; init; }
        public string ClassName { get; init; }
        public int Left { get; init; }
    }

    private sealed class WindowSnapshot
    {
        public string Title { get; private init; } = string.Empty;
        public IReadOnlyList<WindowControl> Controls { get; private init; } = Array.Empty<WindowControl>();
        public string AllText { get; private init; } = string.Empty;

        public static WindowSnapshot Read(IntPtr window)
        {
            var controls = new List<WindowControl>();
            EnumChildWindows(window, (handle, _) =>
            {
                controls.Add(new WindowControl
                {
                    Handle = handle,
                    Text = ReadWindowText(handle),
                    ClassName = ReadClassName(handle),
                    Left = GetLeft(handle)
                });
                return true;
            }, IntPtr.Zero);

            var title = ReadWindowText(window);
            var allText = title + "\n" + string.Join("\n", controls.Select(control => control.Text + " " + control.ClassName));
            return new WindowSnapshot
            {
                Title = title,
                Controls = controls,
                AllText = allText
            };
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

        private static int GetLeft(IntPtr handle)
        {
            return GetWindowRect(handle, out var rectangle) ? rectangle.Left : 0;
        }
    }

    internal sealed class StartupDialogCloseResult
    {
        public int AlwaysLoadClicks { get; set; }
        public int ViewerCloseClicks { get; set; }
        public int UnresolvedLinksClicks { get; set; }
        public bool ChannelReady { get; set; }
        public bool ProcessExited { get; set; }
        public bool TimedOut { get; set; }
    }
}
