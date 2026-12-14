// [ai-assisted]
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Пассивно осматривает окна одного процесса Revit через Win32.
/// Только чтение заголовков, классов, стилей и текстов кнопок: сообщений нажатия здесь нет.
/// </summary>
internal static class RevitWindowProbe
{
    private const uint WmGetText = 0x000D;
    private const uint SmtoAbortIfHung = 0x0002;
    private const int GwOwner = 4;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsPopup = unchecked((long)0x80000000);
    private const long WsExDlgModalFrame = 0x00000001;
    private const int MaxButtons = 8;
    private const int MaxTextLength = 160;

    /// <summary>
    /// Обязательный общий контракт диагностики: компактные описания уверенно блокирующих диалогов.
    /// Возвращаются только кандидаты confidence=likely: possible-окна при активном главном окне
    /// (плавающие панели, немодальные Afx-окна) не должны блокировать ready-логику, их полный
    /// список доступен через InspectBlockingDialogs. PID меньше единицы или процесс без окон
    /// дают пустой массив, а не чужой PID. Системный отказ осмотра окон выбрасывается исключением:
    /// пустой массив всегда означает именно отсутствие уверенных диалогов, поэтому вызывающий
    /// обязан обработать исключение отдельно.
    /// </summary>
    internal static string[] BlockingDialogs(int processId)
    {
        return InspectBlockingDialogs(processId)
            .Where(dialog => dialog.Confidence == "likely")
            .Select(dialog =>
                dialog.Confidence + " dialog \"" + (string.IsNullOrWhiteSpace(dialog.Title) ? "(без заголовка)" : dialog.Title) +
                "\" class=" + dialog.ClassName +
                " handles=" + string.Join(",", dialog.Handles.Select(HandleText)) +
                " buttons=" + (dialog.Buttons.Count == 0 ? "(не прочитаны)" : string.Join(" | ", dialog.Buttons)))
            .ToArray();
    }

    /// <summary>
    /// Возвращает сгруппированные дубли окон-кандидатов. Порядок — порядок перечисления Win32.
    /// Пустой результат означает именно отсутствие кандидатов: системный отказ перечисления
    /// окон выбрасывается исключением, чтобы вызывающий не путал его с отсутствием диалогов.
    /// Сбой отдельного HWND лишь пропускает это окно и не отменяет осмотр остальных.
    /// </summary>
    internal static IReadOnlyList<DialogInfo> InspectBlockingDialogs(int processId)
    {
        if (processId <= 0)
        {
            return Array.Empty<DialogInfo>();
        }

        var snapshots = ReadVisibleProcessWindows(processId);
        if (snapshots.Count == 0)
        {
            return Array.Empty<DialogInfo>();
        }

        var mainHandles = FindMainWindowHandles(processId, snapshots);
        var mainWindowDisabled = snapshots
            .Where(snapshot => mainHandles.Contains(snapshot.Handle))
            .Any(snapshot => !snapshot.Enabled);
        var candidates = new List<WindowSnapshot>();
        foreach (var snapshot in snapshots)
        {
            if (mainHandles.Contains(snapshot.Handle))
            {
                continue;
            }

            var preliminary = snapshot.IsDialogFrame ||
                              snapshot.Owner != IntPtr.Zero ||
                              snapshot.ClassName.Contains("dialog", StringComparison.OrdinalIgnoreCase);
            if (preliminary)
            {
                snapshot.Buttons.AddRange(ReadButtons(snapshot.Handle));
            }

            if (!Classify(snapshot, mainWindowDisabled))
            {
                continue;
            }

            candidates.Add(snapshot);
        }

        return candidates
            .GroupBy(DuplicateKey, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var items = group.ToList();
                var primary = items[0];
                return new DialogInfo
                {
                    Handles = items.Select(item => item.Handle.ToInt64()).ToArray(),
                    OwnerHandles = items.Select(item => item.Owner.ToInt64()).Where(handle => handle != 0).Distinct().ToArray(),
                    Title = items.Select(item => item.Title).FirstOrDefault(title => !string.IsNullOrWhiteSpace(title)) ?? string.Empty,
                    ClassName = primary.ClassName,
                    Buttons = items.SelectMany(item => item.Buttons).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxButtons).ToArray(),
                    Reasons = items.SelectMany(item => item.Reasons).Distinct().ToArray(),
                    Confidence = items.Any(item => item.Confidence == "likely") ? "likely" : "possible",
                    MainWindowDisabled = mainWindowDisabled
                };
            })
            .ToArray();
    }

    private static bool Classify(WindowSnapshot snapshot, bool mainWindowDisabled)
    {
        var reasons = snapshot.Reasons;
        var hasTitle = !string.IsNullOrWhiteSpace(snapshot.Title);
        var hasButtons = snapshot.Buttons.Count > 0;
        var owned = snapshot.Owner != IntPtr.Zero;
        var popup = (snapshot.Style & WsPopup) != 0;
        var dialogClass = snapshot.ClassName.Contains("dialog", StringComparison.OrdinalIgnoreCase);

        if (snapshot.IsDialogFrame)
        {
            reasons.Add(snapshot.ClassName == "#32770" ? "стандартный класс диалога #32770" : "флаг окна DLGMODALFRAME");
        }

        if (owned)
        {
            reasons.Add("есть окно-владелец");
        }

        if (popup)
        {
            reasons.Add("popup-стиль");
        }

        if (hasButtons)
        {
            reasons.Add("прочитаны кнопки");
        }

        if (mainWindowDisabled)
        {
            reasons.Add("главное окно Revit отключено");
        }

        var candidate =
            snapshot.IsDialogFrame ||
            dialogClass && hasButtons ||
            owned && hasButtons && hasTitle ||
            owned && mainWindowDisabled && (hasTitle || popup);
        if (!candidate)
        {
            return false;
        }

        var strong = owned && mainWindowDisabled ||
                     snapshot.IsDialogFrame && (mainWindowDisabled || owned && (hasButtons || hasTitle));
        snapshot.Confidence = strong ? "likely" : "possible";
        return true;
    }

    private static List<WindowSnapshot> ReadVisibleProcessWindows(int processId)
    {
        var handles = new List<IntPtr>();
        var enumerated = EnumWindows((handle, _) =>
        {
            try
            {
                GetWindowThreadProcessId(handle, out var windowProcessId);
                if (windowProcessId == processId && IsWindowVisible(handle))
                {
                    handles.Add(handle);
                }
            }
            catch
            {
                // Продолжаем осмотр остальных окон.
            }

            return true;
        }, IntPtr.Zero);

        if (!enumerated)
        {
            // Callback всегда возвращает true, поэтому false здесь — системный отказ,
            // а не пустой список окон. Вызывающий обязан отличать его от отсутствия диалогов.
            throw new Win32Exception(Marshal.GetLastWin32Error(), "EnumWindows не смог перечислить окна процесса " + processId + ".");
        }

        var snapshots = new List<WindowSnapshot>(handles.Count);
        foreach (var handle in handles)
        {
            try
            {
                snapshots.Add(ReadSnapshot(handle));
            }
            catch
            {
                // Один пропавший или нечитаемый HWND не отменяет осмотр остальных окон.
            }
        }

        return snapshots;
    }

    private static HashSet<IntPtr> FindMainWindowHandles(int processId, List<WindowSnapshot> snapshots)
    {
        var result = new HashSet<IntPtr>();
        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.MainWindowHandle != IntPtr.Zero)
            {
                var mainSnapshot = snapshots.FirstOrDefault(snapshot => snapshot.Handle == process.MainWindowHandle);
                if (mainSnapshot is null || !mainSnapshot.IsDialogFrame)
                {
                    result.Add(process.MainWindowHandle);
                }
            }
        }
        catch
        {
            // Ниже работает эвристика по заголовку и владельцу.
        }

        foreach (var snapshot in snapshots)
        {
            if (snapshot.Owner == IntPtr.Zero &&
                snapshot.ClassName != "#32770" &&
                snapshot.Title.Contains("revit", StringComparison.OrdinalIgnoreCase) &&
                (snapshot.Title.Contains("autodesk", StringComparison.OrdinalIgnoreCase) ||
                 snapshot.ClassName.Contains("revit", StringComparison.OrdinalIgnoreCase) ||
                 snapshot.ClassName.Contains("afx", StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(snapshot.Handle);
            }
        }

        return result;
    }

    private static WindowSnapshot ReadSnapshot(IntPtr handle)
    {
        GetWindowThreadProcessId(handle, out _);
        return new WindowSnapshot
        {
            Handle = handle,
            Owner = GetWindow(handle, GwOwner),
            Title = LimitText(ReadWindowText(handle, 80), MaxTextLength),
            ClassName = ReadClassName(handle),
            Enabled = IsWindowEnabled(handle),
            Style = GetWindowLongPtr(handle, GwlStyle).ToInt64(),
            ExStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64()
        };
    }

    private static List<string> ReadButtons(IntPtr window)
    {
        var buttons = new List<string>();
        EnumChildWindows(window, (handle, _) =>
        {
            if (buttons.Count >= MaxButtons)
            {
                return false;
            }

            try
            {
                var className = ReadClassName(handle);
                if (className.Contains("button", StringComparison.OrdinalIgnoreCase))
                {
                    var text = LimitText(ReadWindowText(handle, 30), 80);
                    buttons.Add(string.IsNullOrWhiteSpace(text) ? "(кнопка без текста)" : text);
                }
            }
            catch
            {
                // Один нечитаемый контрол не отменяет осмотр диалога.
            }

            return true;
        }, IntPtr.Zero);
        return buttons;
    }

    private static string DuplicateKey(WindowSnapshot snapshot)
    {
        return NormalizeKey(snapshot.Title) + "|" + snapshot.ClassName + "|" + string.Join("|", snapshot.Buttons.Select(NormalizeKey));
    }

    private static string NormalizeKey(string text)
    {
        return string.Join(" ", (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string ReadWindowText(IntPtr handle, uint timeoutMilliseconds)
    {
        var buffer = new StringBuilder(512);
        try
        {
            SendMessageTimeout(handle, WmGetText, (IntPtr)buffer.Capacity, buffer, SmtoAbortIfHung, timeoutMilliseconds, out _);
        }
        catch
        {
            return string.Empty;
        }

        return buffer.ToString();
    }

    private static string ReadClassName(IntPtr handle)
    {
        var buffer = new StringBuilder(256);
        try
        {
            GetClassName(handle, buffer, buffer.Capacity);
        }
        catch
        {
            return string.Empty;
        }

        return buffer.ToString();
    }

    private static string LimitText(string text, int maxLength)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        var normalized = string.Join(" ", builder.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength] + "…";
    }

    private static string HandleText(long handle)
    {
        return "0x" + handle.ToString("X");
    }

    internal sealed class DialogInfo
    {
        public IReadOnlyList<long> Handles { get; init; } = Array.Empty<long>();
        public IReadOnlyList<long> OwnerHandles { get; init; } = Array.Empty<long>();
        public string Title { get; init; } = string.Empty;
        public string ClassName { get; init; } = string.Empty;
        public IReadOnlyList<string> Buttons { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Reasons { get; init; } = Array.Empty<string>();
        public string Confidence { get; init; } = "possible";
        public bool MainWindowDisabled { get; init; }
    }

    private sealed class WindowSnapshot
    {
        public IntPtr Handle { get; init; }
        public IntPtr Owner { get; init; }
        public string Title { get; init; } = string.Empty;
        public string ClassName { get; init; } = string.Empty;
        public bool Enabled { get; init; }
        public long Style { get; init; }
        public long ExStyle { get; init; }
        public List<string> Buttons { get; } = new();
        public List<string> Reasons { get; } = new();
        public string Confidence { get; set; } = "possible";
        public bool IsDialogFrame => ClassName == "#32770" || (ExStyle & WsExDlgModalFrame) != 0;
    }

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern int GetWindowThreadProcessId(IntPtr handle, out int processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr handle, int command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr handle, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr handle,
        uint message,
        IntPtr wParam,
        StringBuilder lParam,
        uint flags,
        uint timeoutMilliseconds,
        out IntPtr result);
}
