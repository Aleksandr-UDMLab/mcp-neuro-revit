// [ai-assisted]
using System.Text.RegularExpressions;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Независимый двуязычный (EN/RU) классификатор строк journal.NNNN.txt Revit.
/// Не зависит от других типов сервера и не требует Revit: файл можно компилировать
/// отдельно, например напрямую в тестовую сборку. Только чистый разбор текста;
/// чтение файлов, лимиты хвоста и маскирование секретов остаются на стороне вызывающего.
/// Категории: error, warning, dialog, dialogResult; null — строка не относится к событиям.
/// </summary>
internal static class JournalLanguage
{
    internal const string CategoryError = "error";
    internal const string CategoryWarning = "warning";
    internal const string CategoryDialog = "dialog";
    internal const string CategoryDialogResult = "dialogResult";

    private const int MaxLineLength = 2000;

    /// <summary>
    /// Классифицирует одну строку журнала. Приоритет: dialogResult, затем error,
    /// затем warning, затем dialog — результат диалога сам по себе ошибкой не считается,
    /// но если в нём есть явные маркеры ошибки, он всё равно остаётся dialogResult.
    /// Доброкачественные сводки вида "No errors" / "0 errors" / "без ошибок"
    /// вырезаются до анализа и не дают ложных срабатываний.
    /// </summary>
    internal static string? ClassifyLine(string line)
    {
        var text = Normalize(line);
        if (text.Length == 0)
        {
            return null;
        }

        // Служебный шум не является ни диалогом, ни ошибкой, ни предупреждением,
        // даже если в нём встречаются слова dialog/resource: механизм по типам
        // маркеров (оконные сообщения, информационная severity), а не по точному тексту.
        if (NoiseRegex.IsMatch(text))
        {
            return null;
        }

        if (DialogResultRegex.IsMatch(text))
        {
            return CategoryDialogResult;
        }

        // Журнальная запись факта диалога (Jrn.Data "TaskDialog" ...) остаётся dialog,
        // даже если заголовок диалога содержит маркеры вроде Missing Links: содержимое
        // заголовка здесь не является самостоятельным событием ошибки в журнале.
        if (JournalDialogRecordRegex.IsMatch(text))
        {
            return CategoryDialog;
        }

        // Явная severity-маркировка DBG_WARN/DBG_WARNING сильнее эвристик:
        // даже при словах вроде fails/error в тексте строки это предупреждение.
        if (DebugWarningRegex.IsMatch(text))
        {
            return CategoryWarning;
        }

        if (ErrorRegex.IsMatch(text))
        {
            return CategoryError;
        }

        if (WarningRegex.IsMatch(text))
        {
            return CategoryWarning;
        }

        if (DialogRegex.IsMatch(text))
        {
            return CategoryDialog;
        }

        return null;
    }

    /// <summary>True, если строка относится к диалогу или к результату диалога.</summary>
    internal static bool IsDialogLine(string line)
    {
        var text = Normalize(line);
        return text.Length > 0
            && !NoiseRegex.IsMatch(text)
            && (DialogRegex.IsMatch(text) || DialogResultRegex.IsMatch(text));
    }

    /// <summary>True, если строка фиксирует выбор/результат диалога (нажатие кнопки и т.п.).</summary>
    internal static bool IsDialogResultLine(string line)
    {
        var text = Normalize(line);
        return text.Length > 0 && !NoiseRegex.IsMatch(text) && DialogResultRegex.IsMatch(text);
    }

    private static string Normalize(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return string.Empty;
        }

        var text = line.Length <= MaxLineLength ? line : line[..MaxLineLength];
        return BenignSummaryRegex.Replace(text, " ");
    }

    // Доброкачественные сводки и нулевые счётчики: вырезаются до классификации,
    // чтобы "No errors", "errors: 0", "без ошибок" не классифицировались как ошибки.
    // Смешанные строки ("0 errors, 2 warnings") сохраняют оставшиеся маркеры.
    private static readonly Regex BenignSummaryRegex = new(
        @"\bno\s+(errors?|warnings?|problems?|issues?|failures?)\b" +
        @"|\b(?:zero|0)\s+errors?\b" +
        @"|\berrors?\s*[:=]\s*0\b" +
        @"|\berror[-\s]free\b" +
        @"|\bwithout\s+(?:any\s+)?errors?\b" +
        @"|\bno\s+unresolved\s+references?\b" +
        @"|без\s+ошибок" +
        @"|нет\s+ошибок" +
        @"|ошибок\s+нет" +
        @"|\b0\s+ошибок" +
        @"|ошибок\s*[:=]?\s*0\b" +
        @"|ошибок\s+не\s+(?:обнаружено|найдено)" +
        @"|не\s+(?:обнаружено|найдено)\s+ошибок" +
        @"|без\s+предупреждений" +
        @"|предупреждений\s+нет" +
        @"|нет\s+неразреш[её]нных\s+ссылок",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Служебный шум журнала, не являющийся событием. Только технические форматы,
    // а не любое вхождение токена:
    // 1) дамп оконных сообщений "<окно> : WM_СООБЩЕНИЕ: <параметры>" (plumbing вроде
    //    Family Dialog Bar) — WM_* в позиции протоколируемого сообщения с двоеточиями;
    //    вхождение WM_* как полезной нагрузки ("WM_CLOSE", DBG_ERROR: WM_CREATE failed)
    //    без второго двоеточия не подавляется;
    // 2) строки с информационной severity DBG_INFO именно про dialog resource —
    //    произвольное упоминание DBG_INFO (даже как payload в записи диалога) не шум.
    private static readonly Regex NoiseRegex = new(
        @":\s*wm_[a-z0-9_]+\s*:|dbg_info\b.{0,300}dialog\s+resource",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Явная severity-маркировка предупреждения: сильнее любых эвристик ошибок.
    private static readonly Regex DebugWarningRegex = new(
        @"dbg_warn(?:ing)?\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Стабильная запись факта диалога в журнале: Jrn.Data с TaskDialog/MessageBox
    // либо прямая запись показа TaskDialog с заголовком в кавычках (' 0:< TaskDialog "...").
    // Директивы Jrn пишутся латиницей независимо от локали Revit. Такая запись — факт
    // диалога, даже если заголовок содержит слова вроде WM_CREATE failed или Missing Links.
    private static readonly Regex JournalDialogRecordRegex = new(
        @"jrn\.data\b.{0,80}(?:task\s*dialog|message\s*box|\bmsgbox\b)|task\s*dialog\s+""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Стабильные маркеры результата диалога: TaskDialogResult в Jrn.Data — штатный
    // способ, которым Revit записывает выбор пользователя в журнал обеих локалей.
    private static readonly Regex DialogResultRegex = new(
        @"dialog\s*(?:result|response)|dialogresult|taskdialogresult" +
        @"|button.{0,40}(?:pressed|clicked)|(?:pressed|clicked).{0,40}button" +
        @"|нажат\w*\s+кноп|кнопк\w*\s+нажат|результат\s+диалог" +
        @"|диалог.{0,80}(?:закрыт|результат)|выбран\w*\s+(?:ответ|кнопк)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DialogRegex = new(
        @"\bdialog\b|\bdialogue\b|task\s*dialog|taskdialog|message\s*box|\bmsgbox\b" +
        @"|error\s*dialog|диалог|окно\s+(?:ошибки|предупреждения)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Ошибки, сбои и падения EN+RU, включая unresolved references обеих локалей
    // и стабильные маркеры журнала DBG_ERROR / Jrn.Data "Error Message".
    private static readonly Regex ErrorRegex = new(
        @"\b(?:error|errors|exception|fatal|assert)\b" +
        @"|\bfail(?:ed|ure|s)?\b" +
        @"|\bcrash(?:ed|es)?\b" +
        @"|dbg_error" +
        @"|unhandled" +
        @"|cannot" +
        @"|could\s+not" +
        @"|unable\s+to" +
        @"|unresolved\s+references?" +
        @"|error\s+message" +
        @"|\bcorrupt(?:ed)?\b" +
        @"|missing\s+(?:required\s+)?(?:file|link|reference)" +
        @"|ошиб" +
        @"|исключен" +
        @"|не\s+удалось" +
        @"|сбой" +
        @"|аварий" +
        @"|прекращ" +
        @"|фатальн" +
        @"|поврежден" +
        @"|неразреш[её]нн\w*\s+ссылк" +
        @"|отсутствующ\w*\s+ссылк",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WarningRegex = new(
        @"\bwarn(?:ing|ings)?\b|dbg_warn|\bcaution\b|предупрежд",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
}
