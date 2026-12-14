// [ai-assisted]
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Server;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Воспроизводимые проверки плагинов в заранее подтверждённом процессе Revit.
/// </summary>
[McpServerToolType]
public sealed class TestScenarioTools
{
    private const int MaxReportChars = 32000;
    private const int MaxDiagnosticChars = 500;
    private const int MaxSampleIds = 5;
    private readonly RevitGateway _gateway;
    private readonly RevitTools _revitTools;

    /// <summary>
    /// Создаёт инструмент поверх того же локального канала, что и остальные команды Revit.
    /// </summary>
    public TestScenarioTools(RevitGateway gateway)
    {
        _gateway = gateway;
        _revitTools = new RevitTools(gateway);
    }

    /// <summary>
    /// Выполняет заранее проверенный сценарий чтения UI/модели с необязательными явными UI-действиями.
    /// </summary>
    [McpServerTool(Name = "run_test_scenario")]
    [Description("Reproducible plugin check in one specific Revit instance. Requires a positive processId, expectedYear 2020–2027, and a full expectedDocumentPath. Before the steps and before each UI batch, the context is verified through inspect_revit_context; match is mandatory and there is no fallback to another PID. Steps are limited to the allowlist: context, uiAssert, uiActions, elementCount, categoryCount. uiActions uses the existing ui_batch and requires allowUiActions=true for the whole step; click/toggle/select/setValue are additionally controlled by read-only protection in the add-in. Arbitrary code, shell, files, screenshot, model mutations, nested calls, closing Revit, and changing read-only are forbidden. The whole plan is validated before the first call; the first failure stops the scenario without retries. Reads and the scenario ui_batch do not change the default/sticky process or document pin.")]
    public async Task<JsonElement> RunTestScenario(
        [Description("Required positive PID of the specific Revit instance. Routing is only to that process.")] int processId,
        [Description("Expected Revit year: 2020–2027.")] int expectedYear,
        [Description("Expected full path of the open .rvt file.")] string expectedDocumentPath,
        [Description("Named typed scenario steps. Maximum 50.")] ScenarioStep[]? steps,
        [Description("Optional scenario name for the report.")] string? scenarioName = null,
        [Description("true — explicitly allow uiActions steps. Default false: UI action batches are rejected before execution.")] bool allowUiActions = false,
        [Description("Total scenario budget in seconds, 5–600. Default 120.")] int? maxDurationSeconds = null,
        CancellationToken cancellationToken = default)
    {
        var scenarioWatch = Stopwatch.StartNew();
        var validation = ScenarioValidator.Validate(
            processId,
            expectedYear,
            expectedDocumentPath,
            steps,
            allowUiActions,
            maxDurationSeconds,
            scenarioName);
        if (!validation.IsValid)
        {
            return LimitedReport(new Dictionary<string, object?>
            {
                ["ok"] = false,
                ["status"] = "invalid",
                ["error"] = "Сценарий отклонён до исполнения: live-вызовов не было.",
                ["errors"] = validation.Errors,
                ["executedSteps"] = 0,
                ["steps"] = new List<Dictionary<string, object?>>(),
                ["durationMs"] = scenarioWatch.Elapsed.TotalMilliseconds,
                ["allowUiActions"] = allowUiActions
            });
        }

        var budgetSeconds = maxDurationSeconds ?? ScenarioValidator.DefaultMaxDurationSeconds;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(budgetSeconds));
        var scenarioToken = budget.Token;
        var rows = new List<Dictionary<string, object?>>();
        var contextChecks = 0;
        string? finalContextError = null;
        JsonElement initialContext = default;
        JsonElement finalContext = default;

        try
        {
            var context = await InspectContext(processId, expectedYear, expectedDocumentPath, scenarioToken);
            contextChecks++;
            initialContext = context.Response;
            if (!context.Match)
            {
                return FinishReport(
                    rows,
                    scenarioName,
                    allowUiActions,
                    budgetSeconds,
                    contextChecks,
                    scenarioWatch,
                    "fail",
                    "Контекст не подтверждён до начала шагов: " + context.Reason,
                    context.Response,
                    finalContext);
            }

            var contextFresh = true;
            for (var index = 0; index < steps!.Length; index++)
            {
                var step = steps[index];
                var kind = ScenarioValidator.NormalizeKind(step.Kind);
                if (!contextFresh)
                {
                    context = await InspectContext(processId, expectedYear, expectedDocumentPath, scenarioToken);
                    contextChecks++;
                }

                var stepWatch = Stopwatch.StartNew();
                StepOutcome outcome;
                if (!context.Match)
                {
                    outcome = StepOutcome.Fail(
                        "Контекст перед шагом не match: " + context.Reason,
                        new Dictionary<string, object?> { ["context"] = SummarizeContext(context.Response) });
                }
                else if (scenarioWatch.Elapsed.TotalSeconds >= budgetSeconds)
                {
                    outcome = StepOutcome.Fail("Общий бюджет сценария исчерпан перед началом шага; шаг не выполнялся.");
                }
                else
                {
                    try
                    {
                        outcome = await ExecuteStep(step, kind, context.Response, processId, budgetSeconds, scenarioWatch.Elapsed, scenarioToken);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        outcome = StepOutcome.Fail("Превышен общий бюджет сценария " + budgetSeconds + " с; шаг остановлен без повтора.");
                    }
                    catch (OperationCanceledException)
                    {
                        outcome = StepOutcome.Fail("Сценарий отменён клиентом; шаг остановлен без повтора.");
                    }
                    catch (Exception exception)
                    {
                        outcome = StepOutcome.Fail("Неожиданный сбой шага " + exception.GetType().Name + ": " + exception.Message);
                    }
                }

                stepWatch.Stop();
                rows.Add(new Dictionary<string, object?>
                {
                    ["index"] = index,
                    ["name"] = step.Name,
                    ["kind"] = kind,
                    ["status"] = outcome.Pass ? "pass" : "fail",
                    ["ok"] = outcome.Pass,
                    ["durationMs"] = stepWatch.Elapsed.TotalMilliseconds,
                    ["diagnostic"] = Trim(outcome.Diagnostic, MaxDiagnosticChars),
                    ["details"] = outcome.Details
                });
                contextFresh = false;
                if (!outcome.Pass)
                {
                    break;
                }
            }

            finalContext = await InspectContextResponse(processId, expectedYear, expectedDocumentPath, scenarioToken);
            contextChecks++;
            var finalMatch = ContextMatch(finalContext, out var finalReason);
            if (!finalMatch)
            {
                finalContextError = "Финальная проверка контекста не match: " + finalReason;
            }

            var allStepsPassed = rows.Count == steps!.Length;
            foreach (var row in rows)
            {
                if (!(row["ok"] is bool ok) || !ok)
                {
                    allStepsPassed = false;
                    break;
                }
            }

            var passed = allStepsPassed && finalMatch;
            return FinishReport(
                rows,
                scenarioName,
                allowUiActions,
                budgetSeconds,
                contextChecks,
                scenarioWatch,
                passed ? "pass" : "fail",
                passed ? null : finalContextError ?? "Сценарий остановлен на первом failed шаге; оставшиеся шаги не выполнялись.",
                initialContext,
                finalContext);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return FinishReport(
                rows,
                scenarioName,
                allowUiActions,
                budgetSeconds,
                contextChecks,
                scenarioWatch,
                "fail",
                "Превышен общий бюджет сценария " + budgetSeconds + " с; выполнение остановлено без повторов.",
                initialContext,
                finalContext);
        }
        catch (OperationCanceledException)
        {
            return FinishReport(
                rows,
                scenarioName,
                allowUiActions,
                budgetSeconds,
                contextChecks,
                scenarioWatch,
                "fail",
                "Сценарий отменён клиентом; выполнение остановлено без повторов.",
                initialContext,
                finalContext);
        }
        catch (Exception exception)
        {
            return FinishReport(
                rows,
                scenarioName,
                allowUiActions,
                budgetSeconds,
                contextChecks,
                scenarioWatch,
                "fail",
                "Неожиданный сбой сценария " + exception.GetType().Name + ": " + exception.Message,
                initialContext,
                finalContext);
        }
    }

    private async Task<StepOutcome> ExecuteStep(
        ScenarioStep step,
        string kind,
        JsonElement context,
        int processId,
        int budgetSeconds,
        TimeSpan elapsed,
        CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case "context":
                return await ExecuteContextStep(step, context, processId, cancellationToken);
            case "uiassert":
                return await ExecuteUiAssertStep(step, processId, cancellationToken);
            case "uiactions":
                return await ExecuteUiActionsStep(step, processId, budgetSeconds, elapsed, cancellationToken);
            case "elementcount":
                return await ExecuteElementCountStep(step, processId, cancellationToken);
            case "categorycount":
                return await ExecuteCategoryCountStep(step, processId, cancellationToken);
            default:
                return StepOutcome.Fail("Вид шага не входит в allowlist.");
        }
    }

    private async Task<StepOutcome> ExecuteContextStep(
        ScenarioStep step,
        JsonElement context,
        int processId,
        CancellationToken cancellationToken)
    {
        var details = new Dictionary<string, object?>
        {
            ["context"] = SummarizeContext(context)
        };
        var failures = new List<string>();
        if (step.ViewName is not null || step.ViewType is not null || step.ViewScale is not null)
        {
            var response = await _gateway.CallReadOnlyAsync(
                "get_current_view_info",
                new Dictionary<string, object?>(),
                year: null,
                processId: processId,
                cancellationToken: cancellationToken);
            if (!TryReadResult(response, out var view, out var error))
            {
                return StepOutcome.Fail("get_current_view_info не выполнен: " + error, details);
            }

            var actualName = ReadString(view, "name");
            var actualType = ReadString(view, "viewType");
            var actualScale = ReadDouble(view, "scale");
            details["view"] = new Dictionary<string, object?>
            {
                ["name"] = Trim(actualName, 160),
                ["viewType"] = actualType,
                ["scale"] = actualScale
            };
            if (step.ViewName is not null && !ScenarioComparison.TextMatches(actualName, step.ViewName, "equals"))
            {
                failures.Add("имя активного вида не совпало");
            }

            if (step.ViewType is not null && !ScenarioComparison.TextMatches(actualType, step.ViewType, "equals"))
            {
                failures.Add("viewType активного вида не совпал");
            }

            if (step.ViewScale is not null)
            {
                var expectation = new ScenarioNumericExpectation { Operator = "equals", Value = step.ViewScale.Value };
                if (actualScale is null || !ScenarioComparison.NumberMatches(actualScale.Value, expectation, out _))
                {
                    failures.Add("масштаб активного вида не совпал");
                }
            }
        }

        return failures.Count == 0
            ? StepOutcome.Success("Контекст совпал.", details)
            : StepOutcome.Fail("Проверка context failed: " + string.Join("; ", failures) + ".", details);
    }

    private async Task<StepOutcome> ExecuteUiAssertStep(
        ScenarioStep step,
        int processId,
        CancellationToken cancellationToken)
    {
        var expectedExists = step.Expect?.Exists != false;
        var timeout = Math.Max(0, step.TimeoutMilliseconds ?? ScenarioValidator.DefaultUiAssertTimeoutMilliseconds);
        var watch = Stopwatch.StartNew();
        var attempts = 0;
        JsonElement lastElement = default;
        var haveElement = false;
        StepOutcome? lastMismatch = null;
        while (true)
        {
            attempts++;
            var response = await _gateway.CallReadOnlyAsync(
                "ui_find",
                SelectorArguments(step.Selector!),
                year: null,
                processId: processId,
                cancellationToken: cancellationToken);
            if (!TryReadResult(response, out var result, out var error))
            {
                return StepOutcome.Fail("ui_find не выполнен: " + error);
            }

            var found = false;
            var element = default(JsonElement);
            if (result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("found", out var foundValue) &&
                foundValue.ValueKind == JsonValueKind.True &&
                result.TryGetProperty("element", out var foundElement) &&
                foundElement.ValueKind == JsonValueKind.Object)
            {
                found = true;
                element = foundElement;
            }
            if (found)
            {
                lastElement = element.Clone();
                haveElement = true;
            }

            if (!expectedExists && found)
            {
                return StepOutcome.Fail(
                    "Контрол появился в интервале, где expect.exists=false требует непрерывное отсутствие.",
                    new Dictionary<string, object?>
                    {
                        ["attempts"] = attempts,
                        ["elapsedMs"] = watch.Elapsed.TotalMilliseconds,
                        ["appearedElement"] = SummarizeUiElement(element)
                    });
            }

            if (found && expectedExists)
            {
                var evaluation = EvaluateUiElement(step.Expect, lastElement);
                evaluation.Details["attempts"] = attempts;
                evaluation.Details["elapsedMs"] = watch.Elapsed.TotalMilliseconds;
                if (evaluation.Pass)
                {
                    return evaluation;
                }

                lastMismatch = evaluation;
            }

            var remaining = timeout - (int)watch.ElapsedMilliseconds;
            if (timeout == 0 || remaining <= 0)
            {
                break;
            }

            await Task.Delay(Math.Min(120, remaining), cancellationToken);
        }

        var details = new Dictionary<string, object?>
        {
            ["attempts"] = attempts,
            ["elapsedMs"] = watch.Elapsed.TotalMilliseconds
        };
        if (haveElement)
        {
            details["lastSeenElement"] = SummarizeUiElement(lastElement);
        }

        if (!expectedExists)
        {
            return StepOutcome.Success(
                "Контрол отсутствовал на всём интервале ожидания " + timeout + " мс.",
                details);
        }

        if (!haveElement)
        {
            return StepOutcome.Fail("Контрол не найден за " + timeout + " мс.", details);
        }

        var mismatchDiagnostic = lastMismatch?.Diagnostic ?? "Ожидаемое состояние не было подтверждено.";
        details["lastStateDiagnostic"] = mismatchDiagnostic;
        return StepOutcome.Fail(
            "Контрол найден, но ожидаемое состояние не наступило за " + timeout + " мс. " + mismatchDiagnostic,
            details);
    }

    private async Task<StepOutcome> ExecuteUiActionsStep(
        ScenarioStep step,
        int processId,
        int budgetSeconds,
        TimeSpan elapsed,
        CancellationToken cancellationToken)
    {
        var remainingSeconds = Math.Max(1, Math.Min(900, (int)Math.Ceiling(budgetSeconds - elapsed.TotalSeconds)));
        var arguments = new Dictionary<string, object?>
        {
            ["steps"] = step.Actions,
            ["stopOnError"] = true,
            ["timeoutSeconds"] = remainingSeconds
        };
        var mutating = false;
        foreach (var action in step.Actions!)
        {
            if (ScenarioValidator.IsMutatingUiAction(action.Action))
            {
                mutating = true;
                break;
            }
        }

        var response = await _gateway.CallIsolatedUiBatchAsync(
            arguments,
            processId,
            cancellationToken);
        if (!TryReadResult(response, out var result, out var error))
        {
            return StepOutcome.Fail("ui_batch не выполнен: " + error);
        }

        var expectedCount = step.Actions.Length;
        var executed = ReadInt(result, "executedSteps") ?? -1;
        var succeeded = ReadInt(result, "succeededSteps") ?? -1;
        var failed = ReadInt(result, "failedSteps") ?? -1;
        var rows = SummarizeUiBatchRows(result);
        var scenarioFailed = CountScenarioUiBatchFailures(result);
        var waitTimeouts = CountUnfoundLookup(result, "wait");
        var findMisses = CountUnfoundLookup(result, "find");
        var details = new Dictionary<string, object?>
        {
            ["executedSteps"] = executed,
            ["succeededSteps"] = succeeded,
            ["failedSteps"] = failed,
            ["scenarioFailedSteps"] = scenarioFailed,
            ["waitTimeouts"] = waitTimeouts,
            ["findMisses"] = findMisses,
            ["mutatingActions"] = mutating,
            ["rows"] = rows
        };
        if (executed == expectedCount && scenarioFailed == 0)
        {
            return StepOutcome.Success("UI-пакет выполнен полностью.", details);
        }

        return StepOutcome.Fail(
            "ui_batch failed: выполнено " + executed + " из " + expectedCount + ", ошибок " + scenarioFailed + ". " + FirstUiBatchError(rows),
            details);
    }

    private async Task<StepOutcome> ExecuteElementCountStep(
        ScenarioStep step,
        int processId,
        CancellationToken cancellationToken)
    {
        var maxElements = step.MaxElements ?? 100;
        var arguments = new Dictionary<string, object?>
        {
            ["filterCategory"] = step.Category,
            ["includeInstances"] = step.IncludeInstances ?? true,
            ["includeTypes"] = step.IncludeTypes ?? false,
            ["filterVisibleInCurrentView"] = step.FilterVisibleInCurrentView == true,
            ["maxElements"] = maxElements
        };
        var response = await _gateway.CallReadOnlyAsync(
            "ai_element_filter",
            arguments,
            year: null,
            processId: processId,
            cancellationToken: cancellationToken);
        if (!TryReadResult(response, out var result, out var error))
        {
            return StepOutcome.Fail("ai_element_filter не выполнен: " + error);
        }

        if (result.ValueKind != JsonValueKind.Array)
        {
            return StepOutcome.Fail("ai_element_filter вернул result не массивом; числовая проверка невозможна.");
        }

        var count = result.GetArrayLength();
        var capped = count >= maxElements;
        var matches = ScenarioComparison.NumberMatches(count, step.Count!, out var reason);
        var operation = ScenarioComparison.NormalizeNumericOperator(step.Count!.Operator);
        var lowerBoundProof = operation == "greaterthan" || operation == "greaterorequal";
        if (matches && capped && !lowerBoundProof)
        {
            matches = false;
            reason = "Прочитан максимум maxElements=" + maxElements + "; фактическое количество может быть больше, поэтому верхнее или точное сравнение недоказуемо. Увеличь maxElements или используй categoryCount.";
        }

        var details = new Dictionary<string, object?>
        {
            ["category"] = step.Category,
            ["returnedCount"] = count,
            ["maxElements"] = maxElements,
            ["capped"] = capped,
            ["sampleIds"] = SampleElementIds(result)
        };
        return matches
            ? StepOutcome.Success("Количество элементов совпало с ожиданием.", details)
            : StepOutcome.Fail("elementCount failed: " + reason, details);
    }

    private async Task<StepOutcome> ExecuteCategoryCountStep(
        ScenarioStep step,
        int processId,
        CancellationToken cancellationToken)
    {
        var response = await _gateway.CallReadOnlyAsync(
            "analyze_model_statistics",
            new Dictionary<string, object?>(),
            year: null,
            processId: processId,
            cancellationToken: cancellationToken);
        if (!TryReadResult(response, out var result, out var error))
        {
            return StepOutcome.Fail("analyze_model_statistics не выполнен: " + error);
        }

        double actualCount = 0;
        var categoryPresent = false;
        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("categories", out var categories) &&
            categories.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in categories.EnumerateArray())
            {
                var category = ReadString(item, "category");
                if (!string.Equals(category, step.Category, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                categoryPresent = true;
                actualCount = ReadDouble(item, "count") ?? 0;
                break;
            }
        }
        else
        {
            return StepOutcome.Fail("analyze_model_statistics вернул ответ без массива categories.");
        }

        var matches = ScenarioComparison.NumberMatches(actualCount, step.Count!, out var reason);
        var details = new Dictionary<string, object?>
        {
            ["category"] = step.Category,
            ["actualCount"] = actualCount,
            ["categoryPresent"] = categoryPresent,
            ["exactModelCount"] = true
        };
        return matches
            ? StepOutcome.Success("Точное количество категории совпало с ожиданием.", details)
            : StepOutcome.Fail("categoryCount failed: " + reason, details);
    }

    private StepOutcome EvaluateUiElement(ScenarioUiExpectation? expectation, JsonElement element)
    {
        var details = new Dictionary<string, object?>
        {
            ["element"] = SummarizeUiElement(element)
        };
        if (expectation is null)
        {
            return StepOutcome.Success("Контрол найден.", details);
        }

        var failures = new List<string>();
        var name = ReadString(element, "name");
        var value = ReadString(element, "value");
        var visibleText = value is null ? name : value;
        CheckText(failures, visibleText, expectation.TextEquals, "equals", "textEquals");
        CheckText(failures, visibleText, expectation.TextContains, "contains", "textContains");
        CheckText(failures, value, expectation.ValueEquals, "equals", "valueEquals");
        CheckText(failures, value, expectation.ValueContains, "contains", "valueContains");
        CheckText(failures, name, expectation.NameEquals, "equals", "nameEquals");
        CheckText(failures, name, expectation.NameContains, "contains", "nameContains");
        if (expectation.ControlTypeEquals is not null &&
            !string.Equals(NormalizeControlType(ReadString(element, "controlType")), NormalizeControlType(expectation.ControlTypeEquals), StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("controlType");
        }

        if (expectation.ToggleState is not null &&
            !string.Equals(ReadString(element, "toggleState"), expectation.ToggleState, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("toggleState");
        }

        if (expectation.ExpandCollapseState is not null &&
            !string.Equals(ReadString(element, "expandCollapseState"), expectation.ExpandCollapseState, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("expandCollapseState");
        }

        CheckBoolean(failures, element, "isEnabled", expectation.IsEnabled);
        CheckBoolean(failures, element, "isOffscreen", expectation.IsOffscreen);
        CheckBoolean(failures, element, "isSelected", expectation.IsSelected);
        return failures.Count == 0
            ? StepOutcome.Success("UI-состояние совпало.", details)
            : StepOutcome.Fail("UI-проверка failed: несовпадение " + string.Join(", ", failures) + ". Значения в отчёт не копируются.", details);
    }

    private async Task<(bool Match, string Reason, JsonElement Response)> InspectContext(
        int processId,
        int expectedYear,
        string expectedDocumentPath,
        CancellationToken cancellationToken)
    {
        var response = await InspectContextResponse(processId, expectedYear, expectedDocumentPath, cancellationToken);
        var match = ContextMatch(response, out var reason);
        return (match, reason, response);
    }

    private Task<JsonElement> InspectContextResponse(
        int processId,
        int expectedYear,
        string expectedDocumentPath,
        CancellationToken cancellationToken)
    {
        return _revitTools.InspectRevitContext(processId, expectedYear, expectedDocumentPath, cancellationToken);
    }

    private static bool ContextMatch(JsonElement response, out string reason)
    {
        var status = ReadString(response, "status");
        reason = ReadString(response, "reason") ?? ReadString(response, "error") ?? "inspect_revit_context не вернул причину.";
        return response.ValueKind == JsonValueKind.Object &&
               response.TryGetProperty("ok", out var ok) &&
               ok.ValueKind == JsonValueKind.True &&
               string.Equals(status, "match", StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, object?> SelectorArguments(ScenarioUiSelector selector)
    {
        return new Dictionary<string, object?>
        {
            ["windowTitle"] = selector.WindowTitle,
            ["automationId"] = selector.AutomationId,
            ["name"] = selector.Name,
            ["controlType"] = selector.ControlType,
            ["exact"] = selector.Exact == true
        };
    }

    private static bool TryReadResult(JsonElement response, out JsonElement result, out string? error)
    {
        result = default;
        error = null;
        if (response.ValueKind != JsonValueKind.Object)
        {
            error = "ответ не является объектом JSON";
            return false;
        }

        if (response.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True &&
            response.TryGetProperty("result", out var value))
        {
            result = value.Clone();
            return true;
        }

        error = ReadString(response, "error") ?? "команда завершилась без ok:true";
        return false;
    }

    private static void CheckText(List<string> failures, string? actual, string? expected, string mode, string label)
    {
        if (expected is not null && !ScenarioComparison.TextMatches(actual, expected, mode))
        {
            failures.Add(label);
        }
    }

    private static void CheckBoolean(List<string> failures, JsonElement element, string property, bool? expected)
    {
        if (expected is null)
        {
            return;
        }

        var actual = ReadBoolean(element, property);
        if (actual != expected.Value)
        {
            failures.Add(property);
        }
    }

    private static Dictionary<string, object?> SummarizeContext(JsonElement context)
    {
        var summary = new Dictionary<string, object?>
        {
            ["status"] = ReadString(context, "status"),
            ["reason"] = Trim(ReadString(context, "reason") ?? ReadString(context, "error"), MaxDiagnosticChars)
        };
        if (context.ValueKind == JsonValueKind.Object &&
            context.TryGetProperty("actual", out var actual) &&
            actual.ValueKind == JsonValueKind.Object)
        {
            summary["actual"] = new Dictionary<string, object?>
            {
                ["processId"] = ReadInt(actual, "processId"),
                ["runtimeYear"] = ReadInt(actual, "runtimeYear"),
                ["documentPath"] = Trim(ReadString(actual, "documentPath"), 260),
                ["documentTitle"] = Trim(ReadString(actual, "documentTitle"), 160)
            };
        }

        return summary;
    }

    private static Dictionary<string, object?> SummarizeUiElement(JsonElement element)
    {
        var value = ReadString(element, "value");
        return new Dictionary<string, object?>
        {
            ["name"] = Trim(ReadString(element, "name"), 160),
            ["automationId"] = Trim(ReadString(element, "automationId"), 160),
            ["controlType"] = ReadString(element, "controlType"),
            ["isEnabled"] = ReadBoolean(element, "isEnabled"),
            ["isOffscreen"] = ReadBoolean(element, "isOffscreen"),
            ["isSelected"] = ReadBoolean(element, "isSelected"),
            ["toggleState"] = ReadString(element, "toggleState"),
            ["expandCollapseState"] = ReadString(element, "expandCollapseState"),
            ["hasValue"] = value is not null,
            ["valueLength"] = value?.Length
        };
    }

    private static List<Dictionary<string, object?>> SummarizeUiBatchRows(JsonElement result)
    {
        var rows = new List<Dictionary<string, object?>>();
        if (result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("results", out var array) ||
            array.ValueKind != JsonValueKind.Array)
        {
            return rows;
        }

        foreach (var item in array.EnumerateArray())
        {
            var action = ReadString(item, "action");
            var row = new Dictionary<string, object?>
            {
                ["index"] = ReadInt(item, "index"),
                ["action"] = action,
                ["ok"] = ReadBoolean(item, "ok"),
                ["durationMs"] = ReadDouble(item, "durationMs"),
                ["error"] = Trim(ReadString(item, "error"), 240)
            };
            var normalizedAction = ScenarioValidator.NormalizeUiAction(action);
            if ((normalizedAction == "wait" || normalizedAction == "find") &&
                item.TryGetProperty("result", out var actionResult))
            {
                var found = ReadBoolean(actionResult, "found");
                row["found"] = found;
                if (found == false)
                {
                    row["scenarioError"] = normalizedAction == "wait"
                        ? "wait не дождался появления контрола; для сценария это fail."
                        : "find не нашёл контрол; для сценария это fail.";
                }
            }

            rows.Add(row);
        }

        return rows;
    }

    private static int CountScenarioUiBatchFailures(JsonElement result)
    {
        var failures = 0;
        if (result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("results", out var array) ||
            array.ValueKind != JsonValueKind.Array)
        {
            return 1;
        }

        foreach (var item in array.EnumerateArray())
        {
            var failed = ReadBoolean(item, "ok") != true;
            var action = ScenarioValidator.NormalizeUiAction(ReadString(item, "action"));
            if (!failed && (action == "wait" || action == "find"))
            {
                if (!item.TryGetProperty("result", out var actionResult) || ReadBoolean(actionResult, "found") != true)
                {
                    failed = true;
                }
            }

            if (failed)
            {
                failures++;
            }
        }

        return failures;
    }

    private static int CountUnfoundLookup(JsonElement result, string expectedAction)
    {
        var count = 0;
        if (result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("results", out var array) ||
            array.ValueKind != JsonValueKind.Array)
        {
            return count;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (string.Equals(ScenarioValidator.NormalizeUiAction(ReadString(item, "action")), expectedAction, StringComparison.OrdinalIgnoreCase) &&
                item.TryGetProperty("result", out var actionResult) &&
                ReadBoolean(actionResult, "found") == false)
            {
                count++;
            }
        }

        return count;
    }

    private static string FirstUiBatchError(List<Dictionary<string, object?>> rows)
    {
        foreach (var row in rows)
        {
            if (row.TryGetValue("error", out var error) && error is string text && !string.IsNullOrWhiteSpace(text))
            {
                return text;
            }

            if (row.TryGetValue("scenarioError", out var scenarioError) && scenarioError is string scenarioText && !string.IsNullOrWhiteSpace(scenarioText))
            {
                return scenarioText;
            }
        }

        return "Подробности в rows.";
    }

    private static List<string> SampleElementIds(JsonElement elements)
    {
        var ids = new List<string>();
        foreach (var element in elements.EnumerateArray())
        {
            var id = ReadString(element, "id");
            if (!string.IsNullOrWhiteSpace(id))
            {
                ids.Add(id);
            }

            if (ids.Count >= MaxSampleIds)
            {
                break;
            }
        }

        return ids;
    }

    private JsonElement FinishReport(
        List<Dictionary<string, object?>> rows,
        string? scenarioName,
        bool allowUiActions,
        int budgetSeconds,
        int contextChecks,
        Stopwatch scenarioWatch,
        string status,
        string? error,
        JsonElement initialContext,
        JsonElement finalContext)
    {
        var passed = status == "pass";
        var report = new Dictionary<string, object?>
        {
            ["ok"] = passed,
            ["status"] = status,
            ["scenarioName"] = scenarioName,
            ["error"] = Trim(error, MaxDiagnosticChars),
            ["executedSteps"] = rows.Count,
            ["passedSteps"] = CountPassed(rows),
            ["failedSteps"] = CountFailed(rows),
            ["steps"] = rows,
            ["durationMs"] = scenarioWatch.Elapsed.TotalMilliseconds,
            ["budgetSeconds"] = budgetSeconds,
            ["allowUiActions"] = allowUiActions,
            ["contextChecks"] = contextChecks,
            ["initialContext"] = initialContext.ValueKind == JsonValueKind.Undefined ? null : SummarizeContext(initialContext),
            ["finalContext"] = finalContext.ValueKind == JsonValueKind.Undefined ? null : SummarizeContext(finalContext),
            ["stoppedOnFirstFailure"] = CountFailed(rows) > 0
        };
        return LimitedReport(report);
    }

    private static int CountPassed(List<Dictionary<string, object?>> rows)
    {
        var count = 0;
        foreach (var row in rows)
        {
            if (row.TryGetValue("ok", out var ok) && ok is bool flag && flag)
            {
                count++;
            }
        }

        return count;
    }

    private static int CountFailed(List<Dictionary<string, object?>> rows)
    {
        return rows.Count - CountPassed(rows);
    }

    private static JsonElement LimitedReport(Dictionary<string, object?> report)
    {
        var element = ToJsonElement(report);
        if (element.GetRawText().Length <= MaxReportChars)
        {
            return element;
        }

        if (report.TryGetValue("steps", out var stepsValue) && stepsValue is List<Dictionary<string, object?>> rows)
        {
            foreach (var row in rows)
            {
                row.Remove("details");
                if (row.TryGetValue("diagnostic", out var diagnostic) && diagnostic is string text)
                {
                    row["diagnostic"] = Trim(text, 160);
                }
            }

            report["reportTruncated"] = true;
            element = ToJsonElement(report);
            if (element.GetRawText().Length <= MaxReportChars)
            {
                return element;
            }

            var kept = Math.Min(10, rows.Count);
            report["omittedStepReports"] = rows.Count - kept;
            report["steps"] = rows.GetRange(0, kept);
            element = ToJsonElement(report);
            if (element.GetRawText().Length <= MaxReportChars)
            {
                return element;
            }

            report["initialContext"] = null;
            report["finalContext"] = null;
            report["steps"] = new List<Dictionary<string, object?>>();
            report["omittedStepReports"] = rows.Count;
            element = ToJsonElement(report);
        }

        if (element.GetRawText().Length > MaxReportChars && report.TryGetValue("errors", out var errorsValue) &&
            errorsValue is System.Collections.IEnumerable errors)
        {
            var trimmedErrors = new List<string>();
            var count = 0;
            foreach (var errorItem in errors)
            {
                if (count >= 20)
                {
                    break;
                }

                trimmedErrors.Add(Trim(errorItem?.ToString(), 240) ?? string.Empty);
                count++;
            }

            report["errors"] = trimmedErrors;
            report["errorsTruncated"] = true;
            element = ToJsonElement(report);
        }

        return element;
    }

    private static string? ReadString(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }
        }

        return null;
    }

    private static int? ReadInt(JsonElement element, params string[] names)
    {
        var number = ReadDouble(element, names);
        return number is null ? null : (int?)Convert.ToInt32(number.Value);
    }

    private static double? ReadDouble(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetDouble(out var number))
            {
                return number;
            }
        }

        return null;
    }

    private static bool? ReadBoolean(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value))
        {
            if (value.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            if (value.ValueKind == JsonValueKind.False)
            {
                return false;
            }
        }

        return null;
    }

    private static string NormalizeControlType(string? controlType)
    {
        if (string.IsNullOrWhiteSpace(controlType))
        {
            return string.Empty;
        }

        var value = controlType.Trim();
        return value.StartsWith("ControlType.", StringComparison.OrdinalIgnoreCase)
            ? value.Substring("ControlType.".Length)
            : value;
    }

    private static string? Trim(string? text, int maxLength)
    {
        if (text is null || text.Length <= maxLength)
        {
            return text;
        }

        return text.Substring(0, maxLength) + "…";
    }

    private static JsonElement ToJsonElement(object value)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(value));
        return document.RootElement.Clone();
    }

    private sealed class StepOutcome
    {
        private StepOutcome(bool pass, string diagnostic, Dictionary<string, object?> details)
        {
            Pass = pass;
            Diagnostic = diagnostic;
            Details = details;
        }

        public bool Pass { get; }

        public string Diagnostic { get; }

        public Dictionary<string, object?> Details { get; }

        public static StepOutcome Success(string diagnostic, Dictionary<string, object?>? details = null)
        {
            return new StepOutcome(true, diagnostic, details ?? new Dictionary<string, object?>());
        }

        public static StepOutcome Fail(string diagnostic, Dictionary<string, object?>? details = null)
        {
            return new StepOutcome(false, diagnostic, details ?? new Dictionary<string, object?>());
        }
    }
}
