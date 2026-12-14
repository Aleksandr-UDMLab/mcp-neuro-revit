// [ai-assisted]
// Тесты реальной логики JournalLanguage без Revit и без файловой системы.
// ВАЖНО: тестовый проект не ссылается на Neuro.RevitMcp.Server, поэтому helper
// компилируется прямо в эту сборку. Для сборки нужно включение в тестовый csproj:
//   <Compile Include="..\..\src\Neuro.RevitMcp.Server\JournalLanguage.cs" />
// (это изменение вне scope исполнителя, вносит PM).
using Neuro.RevitMcp.Server;
using NUnit.Framework;

namespace Neuro.RevitMcp.Tests;

public sealed class JournalLanguageTests
{
    // --- Английская локаль: ошибки, сбои, падения ---

    [TestCase("' 0:< Error: cannot open the model")]
    [TestCase("' 0:< ERROR: file is corrupt")]
    [TestCase("Exception occurred while regenerating")]
    [TestCase("Unhandled exception in external command")]
    [TestCase("The application has crashed unexpectedly")]
    [TestCase("Fatal error, aborting")]
    [TestCase("DBG_ERROR: element validation failed")]
    [TestCase("Could not load the family")]
    [TestCase("Unable to resolve link instance")]
    [TestCase("Operation failed for document")]
    public void English_ErrorLines_ClassifyAsError(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryError));
    }

    [TestCase("Unresolved references in the linked model")]
    [TestCase("unresolved reference detected for link")]
    public void English_UnresolvedReferences_ClassifyAsError(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryError));
    }

    // --- Русская локаль: ошибки, сбои, падения ---

    [TestCase("' 0:< Ошибка: не удаётся открыть модель")]
    [TestCase("Не удалось загрузить семейство")]
    [TestCase("Исключение при регенерации")]
    [TestCase("Аварийное завершение приложения")]
    [TestCase("Сбой при сохранении документа")]
    [TestCase("Файл поврежден и не может быть открыт")]
    public void Russian_ErrorLines_ClassifyAsError(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryError));
    }

    [TestCase("Неразрешенные ссылки в связанной модели")]
    [TestCase("Обнаружены неразрешённые ссылки")]
    [TestCase("Отсутствующие ссылки в файле")]
    public void Russian_UnresolvedReferences_ClassifyAsError(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryError));
    }

    // --- Предупреждения обеих локалей ---

    [TestCase("' 1:< Warning: duplicate instances in the same place")]
    [TestCase("DBG_WARN: ignoring invalid geometry")]
    [TestCase("Warning: room is not in a properly enclosed region")]
    [TestCase("Предупреждение: совпадающие экземпляры")]
    [TestCase("' 1:< Предупреждение: элемент не виден")]
    public void WarningLines_ClassifyAsWarning(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryWarning));
    }

    // --- Диалоги и результаты диалогов обеих локалей ---

    [TestCase("Jrn.Data \"TaskDialogResult\" , \"TaskDialog_Unresolved_References\" , \"OK\"")]
    [TestCase("Jrn.Data \"DialogResult\" , \"Continue\"")]
    [TestCase("Button OK pressed in dialog")]
    [TestCase("Нажата кнопка ОК")]
    [TestCase("результат диалога: продолжить")]
    public void DialogResultLines_ClassifyAsDialogResult(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryDialogResult));
        Assert.That(JournalLanguage.IsDialogResultLine(line), Is.True);
        Assert.That(JournalLanguage.IsDialogLine(line), Is.True);
    }

    [TestCase("Task dialog shown to the user")]
    [TestCase("Jrn.Data \"TaskDialog\" , \"Save Changes\"")]
    [TestCase("Message box displayed")]
    [TestCase("диалог с запросом пользователя")]
    public void DialogLines_ClassifyAsDialog(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryDialog));
        Assert.That(JournalLanguage.IsDialogLine(line), Is.True);
        Assert.That(JournalLanguage.IsDialogResultLine(line), Is.False);
    }

    // Приоритет: журнальная запись факта диалога остаётся dialog, даже если заголовок
    // содержит маркеры ошибки вроде Missing Links, — это не самостоятельное событие ошибки.
    [TestCase("Jrn.Data \"TaskDialog\" , \"Missing Links\"")]
    [TestCase("Jrn.Data \"TaskDialog\" , \"Unresolved References\"")]
    public void JournalDialogRecord_WithErrorishTitle_ClassifyAsDialog(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryDialog));
        Assert.That(JournalLanguage.IsDialogLine(line), Is.True);
    }

    // Нарративная строка об unresolved references вне записи диалога — по-прежнему error.
    [Test]
    public void NarrativeUnresolvedReferences_OutsideDialogRecord_StillError()
    {
        Assert.That(JournalLanguage.ClassifyLine("' 0:< Error: unresolved references in link"), Is.EqualTo(JournalLanguage.CategoryError));
    }

    // Результат диалога с маркером ошибки остаётся dialogResult: сам по себе
    // выбор в диалоге ошибкой не считается, но и не теряется.
    [Test]
    public void DialogResult_WithErrorToken_KeepsDialogResultCategory()
    {
        var line = "Jrn.Data \"TaskDialogResult\" , \"TaskDialog_Error_Message\" , \"OK\"";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryDialogResult));
    }

    // --- Ложные срабатывания: доброкачественные сводки обеих локалей ---

    [TestCase("No errors")]
    [TestCase("no errors found in model")]
    [TestCase("0 errors")]
    [TestCase("Errors: 0")]
    [TestCase("Zero errors during validation")]
    [TestCase("error-free regeneration")]
    [TestCase("completed without errors")]
    [TestCase("No warnings")]
    [TestCase("no unresolved references remain")]
    [TestCase("Без ошибок")]
    [TestCase("Ошибок не обнаружено")]
    [TestCase("не найдено ошибок")]
    [TestCase("ошибок: 0")]
    [TestCase("Нет ошибок")]
    [TestCase("без предупреждений")]
    [TestCase("нет неразрешенных ссылок")]
    public void BenignSummaries_DoNotClassify(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.Null);
    }

    // Смешанная сводка: нулевые ошибки не маскируют реальное предупреждение.
    [Test]
    public void MixedSummary_ZeroErrorsWithWarning_ClassifyAsWarning()
    {
        Assert.That(JournalLanguage.ClassifyLine("0 errors, 2 warnings"), Is.EqualTo(JournalLanguage.CategoryWarning));
    }

    [Test]
    public void MixedSummary_RussianZeroErrorsWithWarning_ClassifyAsWarning()
    {
        Assert.That(JournalLanguage.ClassifyLine("ошибок: 0, предупреждений: 3"), Is.EqualTo(JournalLanguage.CategoryWarning));
    }

    // --- Нейтральные строки журнала ---

    [TestCase("")]
    [TestCase("' 0:< Jrn.Command launch")]
    [TestCase("C 12-Dec-2025 10:00:00 session started")]
    [TestCase("' 2:< ::48:: Delta VM 12345")]
    public void NeutralLines_DoNotClassify(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.Null);
    }

    // --- Регистронезависимость и устойчивость ---

    [TestCase("ERROR: all lowercase test below")]
    [TestCase("error: lowercase marker")]
    [TestCase("ОШИБКА верхним регистром")]
    public void Classification_IsCaseInsensitive(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryError));
    }

    [Test]
    public void VeryLongLine_StillClassifiesWithinLimit()
    {
        var line = "padding " + new string('x', 3000) + " error";
        // Маркер за пределами лимита не обязан находиться, но разбор не должен падать.
        Assert.DoesNotThrow(() => JournalLanguage.ClassifyLine(line));
    }

    [Test]
    public void ErrorAtLineStart_WithinLimit_Classifies()
    {
        var line = "Error: " + new string('x', 3000);
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryError));
    }

    // --- Вырезание доброкачественной части не глотает реальную ошибку ---

    [Test]
    public void BenignPrefix_DoesNotHideRealError()
    {
        var line = "0 errors before crash, then crash again";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryError));
    }

    // --- QA-регрессии: точные строки реальных журналов journal.0020.txt/journal.0690.txt ---

    // Оконные сообщения WM_* — plumbing окон, а не событие диалога:
    // в обычном режиме пропускаются (null), флаги диалогов false.
    [TestCase("' 0:< Family Dialog Bar : WM_WINDOWPOSCHANGING: cx-0, cy-0, x-0, y-0")]
    [TestCase("' 0:< Family Dialog Bar : WM_WINDOWPOSCHANGING: cx-0, cy-0, x-10000, y-10000")]
    [TestCase("' 0:< Family Dialog Bar : WM_WINDOWPOSCHANGING: cx-18, cy-75, x-0, y-0")]
    public void WindowMessageNoise_NotClassified_FlagsFalse(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.Null);
        Assert.That(JournalLanguage.IsDialogLine(line), Is.False);
        Assert.That(JournalLanguage.IsDialogResultLine(line), Is.False);
    }

    // DBG_INFO — явная информационная severity: упоминание dialog resource
    // внутри не делает строку ни диалогом, ни ошибкой, ни предупреждением.
    [Test]
    public void DebugInfoDialogResourceNoise_NotClassified_FlagsFalse()
    {
        var line = "'C 13-Dec-2026 17:25:48.976;  DBG_INFO: AOwnerDrawButton was attached to a control without the BS_OWNERDRAW style.  Please add this style to the dialog resource, and remove other BS_ styles.: line 59 of E:\\Ship\\2024_px64\\Source\\Revit\\DesktopMFC\\MFC\\AOwnerDrawButton.cpp.";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.Null);
        Assert.That(JournalLanguage.IsDialogLine(line), Is.False);
        Assert.That(JournalLanguage.IsDialogResultLine(line), Is.False);
    }

    // Контрпример: настоящий TaskDialog обеих лет записи остаётся dialog.
    [Test]
    public void RealTaskDialog_StillDialog()
    {
        var line = "' 0:< TaskDialog \"Невозможно проверить разработчика этой надстройки. Какое действие необходимо выполнить?\"";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryDialog));
        Assert.That(JournalLanguage.IsDialogLine(line), Is.True);
        Assert.That(JournalLanguage.IsDialogResultLine(line), Is.False);
    }

    // Явный маркер DBG_WARN имеет приоритет над словом fails в тексте: warning, а не error.
    [Test]
    public void DebugWarnWithFails_ClassifyAsWarning()
    {
        var line = "'C 13-Dec-2026 17:25:05.896;  DBG_WARN: idsdk_init fails #3005: line 140 of E:\\Ship\\2024_px64\\Source\\Foundation\\Utility\\AdWebServiceIdSDKImpl.cpp.";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryWarning));
        Assert.That(JournalLanguage.IsDialogLine(line), Is.False);
        Assert.That(JournalLanguage.IsDialogResultLine(line), Is.False);
    }

    [TestCase("'C 13-Dec-2026 17:25:05.896;  DBG_WARNING: regeneration fails for element")]
    public void DebugWarningLongForm_ClassifyAsWarning(string line)
    {
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryWarning));
    }

    // Контрпримеры приоритета: обычные ошибки и результаты диалогов не сломаны.
    [Test]
    public void PlainError_WithoutDebugWarn_StillError()
    {
        Assert.That(JournalLanguage.ClassifyLine("' 0:< Error: cannot open the model"), Is.EqualTo(JournalLanguage.CategoryError));
    }

    [Test]
    public void DebugError_StillError()
    {
        Assert.That(JournalLanguage.ClassifyLine("' 2:< DBG_ERROR: element validation failed"), Is.EqualTo(JournalLanguage.CategoryError));
    }

    [Test]
    public void DialogResult_AfterPriorityChanges_StillDialogResult()
    {
        var line = "Jrn.Data \"TaskDialogResult\" , \"TaskDialog_Unresolved_References\" , \"OK\"";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryDialogResult));
        Assert.That(JournalLanguage.IsDialogResultLine(line), Is.True);
    }

    // --- QA-регрессии: WM_*/DBG_INFO как полезная нагрузка НЕ подавляется ---

    // WM_CLOSE в позиции результата диалога — не технический дамп оконных сообщений.
    [Test]
    public void DialogResultWithWmClosePayload_StillDialogResult()
    {
        var line = "Jrn.Data \"TaskDialogResult\" , \"WM_CLOSE\"";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryDialogResult));
        Assert.That(JournalLanguage.IsDialogResultLine(line), Is.True);
        Assert.That(JournalLanguage.IsDialogLine(line), Is.True);
    }

    // WM_CREATE как payload ошибки: DBG_ERROR без второго двоеточия после сообщения.
    [Test]
    public void DebugErrorWithWmCreatePayload_StillError()
    {
        var line = "' 1:< DBG_ERROR: WM_CREATE failed";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryError));
    }

    // DBG_WARN сохраняет приоритет над fails даже при WM_* в тексте.
    [Test]
    public void DebugWarnWithWmInitDialogPayload_StillWarning()
    {
        var line = "' 1:< DBG_WARN: WM_INITDIALOG fails";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryWarning));
    }

    // Прямая запись показа TaskDialog с заголовком в кавычках — факт диалога,
    // даже если заголовок содержит слова вроде WM_CREATE failed.
    [Test]
    public void TaskDialogWithWmCreateFailedTitle_StillDialog()
    {
        var line = "' 0:< TaskDialog \"WM_CREATE failed\"";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryDialog));
        Assert.That(JournalLanguage.IsDialogLine(line), Is.True);
        Assert.That(JournalLanguage.IsDialogResultLine(line), Is.False);
    }

    // DBG_INFO как payload внутри записи диалога не делает её шумом.
    [Test]
    public void DialogRecordWithDbgInfoPayload_StillDialog()
    {
        var line = "Jrn.Data \"TaskDialog\" , \"DBG_INFO: diagnostic\"";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.EqualTo(JournalLanguage.CategoryDialog));
        Assert.That(JournalLanguage.IsDialogLine(line), Is.True);
    }

    // DBG_INFO именно про dialog resource по-прежнему пропускается.
    [Test]
    public void DebugInfoLoadedDialogResource_StillSkipped()
    {
        var line = "' 2:< DBG_INFO: loaded dialog resource";
        Assert.That(JournalLanguage.ClassifyLine(line), Is.Null);
        Assert.That(JournalLanguage.IsDialogLine(line), Is.False);
        Assert.That(JournalLanguage.IsDialogResultLine(line), Is.False);
    }
}
