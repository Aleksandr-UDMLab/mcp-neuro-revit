// [ai-assisted]
using System;
using System.Collections.Generic;
using System.IO;

namespace Neuro.RevitMcp.Wire
{
    /// <summary>
    /// Результат полной предварительной проверки сценария.
    /// </summary>
    public sealed class ScenarioValidationResult
    {
        private readonly List<string> _errors = new List<string>();

        /// <summary>Все ошибки плана в порядке обнаружения.</summary>
        public IReadOnlyList<string> Errors
        {
            get { return _errors; }
        }

        /// <summary>true, если план можно безопасно исполнять.</summary>
        public bool IsValid
        {
            get { return _errors.Count == 0; }
        }

        internal void Add(string error)
        {
            if (!string.IsNullOrWhiteSpace(error))
            {
                _errors.Add(error);
            }
        }
    }

    /// <summary>
    /// Предварительная fail-closed проверка всего сценария. Не обращается к Revit, файлам, shell или процессам.
    /// </summary>
    public static class ScenarioValidator
    {
        public const int MaxSteps = 50;
        public const int MaxUiActionsPerStep = 20;
        public const int MaxTotalUiActions = 100;
        public const int DefaultMaxDurationSeconds = 120;
        public const int MinMaxDurationSeconds = 5;
        public const int MaxMaxDurationSeconds = 600;
        public const int DefaultUiAssertTimeoutMilliseconds = 1000;
        public const int MaxUiWaitMilliseconds = 10000;
        public const int MaxUiDelayMilliseconds = 5000;
        public const int MaxNameLength = 100;
        public const int MaxScenarioNameLength = 120;
        public const int MaxSelectorLength = 200;
        public const int MaxTextLength = 500;
        public const int MaxUiValueLength = 1000;
        public const int MaxElementsUpperBound = 500;

        /// <summary>
        /// Проверяет адресат, лимиты, типы шагов и все вложенные UI-действия до первого live-вызова.
        /// </summary>
        public static ScenarioValidationResult Validate(
            int processId,
            int expectedYear,
            string? expectedDocumentPath,
            IReadOnlyList<ScenarioStep>? steps,
            bool allowUiActions,
            int? maxDurationSeconds,
            string? scenarioName)
        {
            var result = new ScenarioValidationResult();
            if (processId <= 0)
            {
                result.Add("processId обязателен и должен быть положительным номером конкретного процесса Revit.");
            }

            if (expectedYear < 2020 || expectedYear > 2027)
            {
                result.Add("expectedYear обязателен и должен быть в диапазоне 2020–2027.");
            }

            if (expectedDocumentPath is null || string.IsNullOrWhiteSpace(expectedDocumentPath) || !IsFullPath(expectedDocumentPath))
            {
                result.Add("expectedDocumentPath обязателен и должен быть полным локальным или UNC-путём к документу Revit.");
            }

            if (!string.IsNullOrEmpty(scenarioName) && scenarioName!.Length > MaxScenarioNameLength)
            {
                result.Add("scenarioName длиннее " + MaxScenarioNameLength + " символов.");
            }

            var durationSeconds = maxDurationSeconds ?? DefaultMaxDurationSeconds;
            if (durationSeconds < MinMaxDurationSeconds || durationSeconds > MaxMaxDurationSeconds)
            {
                result.Add("maxDurationSeconds должен быть в диапазоне " + MinMaxDurationSeconds + "–" + MaxMaxDurationSeconds + ".");
            }

            if (steps is null || steps.Count == 0)
            {
                result.Add("Нужен непустой массив steps.");
                return result;
            }

            if (steps.Count > MaxSteps)
            {
                result.Add("В сценарии не больше " + MaxSteps + " шагов, прислано " + steps.Count + ".");
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var totalUiActions = 0;
            var estimatedWaitMilliseconds = 0;
            for (var index = 0; index < steps.Count; index++)
            {
                var step = steps[index];
                var prefix = "Шаг " + index + ": ";
                if (step is null)
                {
                    result.Add(prefix + "пустой шаг запрещён.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(step.Name))
                {
                    result.Add(prefix + "каждый шаг должен иметь непустое уникальное name.");
                }
                else
                {
                    if (step.Name!.Length > MaxNameLength)
                    {
                        result.Add(prefix + "name длиннее " + MaxNameLength + " символов.");
                    }

                    if (!names.Add(step.Name.Trim()))
                    {
                        result.Add(prefix + "name '" + step.Name + "' повторяется; имена шагов должны быть уникальными.");
                    }
                }

                var kind = NormalizeKind(step.Kind);
                if (!IsAllowedKind(kind))
                {
                    result.Add(prefix + "неизвестный kind '" + step.Kind + "'. Разрешены context, uiAssert, uiActions, elementCount, categoryCount.");
                    continue;
                }

                switch (kind)
                {
                    case "context":
                        ValidateContextStep(step, prefix, result);
                        break;
                    case "uiassert":
                        estimatedWaitMilliseconds += ValidateUiAssertStep(step, prefix, result);
                        break;
                    case "uiactions":
                        var actionCount = 0;
                        estimatedWaitMilliseconds += ValidateUiActionsStep(step, prefix, allowUiActions, result, out actionCount);
                        totalUiActions += actionCount;
                        break;
                    case "elementcount":
                        ValidateElementCountStep(step, prefix, result);
                        break;
                    case "categorycount":
                        ValidateCategoryCountStep(step, prefix, result);
                        break;
                }
            }

            if (totalUiActions > MaxTotalUiActions)
            {
                result.Add("Во всём сценарии не больше " + MaxTotalUiActions + " вложенных UI-действий, прислано " + totalUiActions + ".");
            }

            if (estimatedWaitMilliseconds > durationSeconds * 1000)
            {
                result.Add("Сумма максимальных wait/delay (" + estimatedWaitMilliseconds + " мс) уже превышает maxDurationSeconds=" + durationSeconds + "; сценарий заведомо не укладывается в бюджет.");
            }

            return result;
        }

        /// <summary>
        /// Нормализует вид шага без изменения исходного объекта.
        /// </summary>
        public static string NormalizeKind(string? kind)
        {
            if (kind is null || string.IsNullOrWhiteSpace(kind))
            {
                return string.Empty;
            }

            var normalized = NormalizeToken(kind);
            switch (normalized)
            {
                case "uicheck":
                case "uiassertion":
                    return "uiassert";
                case "uibatch":
                case "uiaction":
                    return "uiactions";
                case "statisticcount":
                case "statisticscount":
                    return "categorycount";
                default:
                    return normalized;
            }
        }

        /// <summary>
        /// Нормализует действие ui_batch по правилам существующего контракта.
        /// </summary>
        public static string NormalizeUiAction(string? action)
        {
            if (action is null || string.IsNullOrWhiteSpace(action))
            {
                return string.Empty;
            }

            var normalized = NormalizeToken(action);
            switch (normalized)
            {
                case "invoke":
                    return "click";
                case "set":
                case "value":
                    return "setvalue";
                case "getstate":
                    return "state";
                case "waitfor":
                    return "wait";
                case "sleep":
                    return "delay";
                case "bringview":
                    return "bringintoview";
                default:
                    return normalized;
            }
        }

        /// <summary>
        /// true для действий, которые могут изменить состояние UI или модель и потому требуют allowUiActions=true.
        /// </summary>
        public static bool IsMutatingUiAction(string? action)
        {
            var normalized = NormalizeUiAction(action);
            return normalized == "click" || normalized == "toggle" || normalized == "select" || normalized == "setvalue";
        }

        /// <summary>
        /// true, если действие входит в allowlist сценария. screenshot осознанно запрещён, потому что пишет файл.
        /// </summary>
        public static bool IsAllowedUiAction(string? action)
        {
            var normalized = NormalizeUiAction(action);
            return normalized == "find" || normalized == "state" || normalized == "click" ||
                   normalized == "toggle" || normalized == "select" || normalized == "setvalue" ||
                   normalized == "scroll" || normalized == "bringintoview" || normalized == "wait" ||
                   normalized == "delay";
        }

        private static void ValidateContextStep(ScenarioStep step, string prefix, ScenarioValidationResult result)
        {
            RejectUiFields(step, prefix, result);
            RejectModelFields(step, prefix, result);
            if (step.TimeoutMilliseconds is not null)
            {
                result.Add(prefix + "timeoutMilliseconds не применяется к context.");
            }

            if (step.ViewScale is not null && step.ViewScale.Value <= 0)
            {
                result.Add(prefix + "viewScale должен быть положительным.");
            }

            ValidateOptionalText(step.ViewName, MaxSelectorLength, prefix + "viewName", result);
            ValidateOptionalText(step.ViewType, MaxSelectorLength, prefix + "viewType", result);
        }

        private static int ValidateUiAssertStep(ScenarioStep step, string prefix, ScenarioValidationResult result)
        {
            if (step.Selector is null)
            {
                result.Add(prefix + "uiAssert требует selector с windowTitle и/или automationId/name/controlType.");
            }
            else
            {
                ValidateSelector(step.Selector, prefix + "selector", result);
            }

            ValidateExpectation(step.Expect, prefix + "expect", result);
            if (step.Actions is not null)
            {
                result.Add(prefix + "actions допустимы только в uiActions.");
            }

            RejectModelFields(step, prefix, result);
            RejectViewFields(step, prefix, result);
            var timeout = step.TimeoutMilliseconds ?? DefaultUiAssertTimeoutMilliseconds;
            if (timeout < 0 || timeout > MaxUiWaitMilliseconds)
            {
                result.Add(prefix + "timeoutMilliseconds uiAssert должен быть 0–" + MaxUiWaitMilliseconds + ".");
            }

            return Math.Max(0, timeout);
        }

        private static int ValidateUiActionsStep(
            ScenarioStep step,
            string prefix,
            bool allowUiActions,
            ScenarioValidationResult result,
            out int actionCount)
        {
            actionCount = step.Actions?.Length ?? 0;
            if (!allowUiActions)
            {
                result.Add(prefix + "uiActions — явное UI-действие и требует allowUiActions=true, даже для read-only подшагов.");
            }

            if (step.Actions is null || step.Actions.Length == 0)
            {
                result.Add(prefix + "uiActions требует непустой массив actions.");
                return 0;
            }

            if (step.Actions.Length > MaxUiActionsPerStep)
            {
                result.Add(prefix + "в одном uiActions не больше " + MaxUiActionsPerStep + " действий, прислано " + step.Actions.Length + ".");
            }

            if (step.Selector is not null || step.Expect is not null)
            {
                result.Add(prefix + "selector/expect допустимы только в uiAssert.");
            }

            RejectModelFields(step, prefix, result);
            RejectViewFields(step, prefix, result);
            if (step.TimeoutMilliseconds is not null)
            {
                result.Add(prefix + "timeoutMilliseconds задаётся у каждого wait, а не у всего uiActions.");
            }

            var estimatedMilliseconds = 0;
            var storedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hasPreviousHandle = false;
            for (var index = 0; index < step.Actions.Length; index++)
            {
                var action = step.Actions[index];
                var actionPrefix = prefix + "actions[" + index + "]: ";
                if (action is null)
                {
                    result.Add(actionPrefix + "пустое действие запрещено.");
                    continue;
                }

                var normalized = NormalizeUiAction(action.Action);
                if (string.IsNullOrWhiteSpace(action.Action))
                {
                    result.Add(actionPrefix + "обязательно поле action.");
                    continue;
                }

                if (normalized == "screenshot")
                {
                    result.Add(actionPrefix + "screenshot запрещён: сценарий не должен создавать файлы.");
                    continue;
                }

                if (!IsAllowedUiAction(normalized))
                {
                    result.Add(actionPrefix + "действие '" + action.Action + "' не входит в allowlist ui_batch.");
                    continue;
                }

                ValidateUiActionFields(action, normalized, actionPrefix, result);
                ValidateHandleReference(action, normalized, storedNames, hasPreviousHandle, actionPrefix, result);
                if (normalized == "wait")
                {
                    estimatedMilliseconds += action.TimeoutMilliseconds ?? DefaultUiAssertTimeoutMilliseconds;
                }
                else if (normalized == "delay")
                {
                    estimatedMilliseconds += action.Milliseconds ?? action.TimeoutMilliseconds ?? 100;
                }

                if (action.StoreAs is not null)
                {
                    if (normalized == "delay")
                    {
                        result.Add(actionPrefix + "delay не возвращает handle, storeAs бессмысленен.");
                    }
                    else if (!IsValidStoreName(action.StoreAs))
                    {
                        result.Add(actionPrefix + "storeAs может содержать только буквы, цифры, '_' и '-'.");
                    }
                    else if (!storedNames.Add(action.StoreAs!))
                    {
                        result.Add(actionPrefix + "storeAs '" + action.StoreAs + "' повторяется внутри пакета.");
                    }
                }

                if (normalized != "delay")
                {
                    hasPreviousHandle = true;
                }
            }

            return estimatedMilliseconds;
        }

        private static void ValidateElementCountStep(ScenarioStep step, string prefix, ScenarioValidationResult result)
        {
            ValidateCategoryAndCount(step, prefix, result);
            RejectUiFields(step, prefix, result);
            RejectViewFields(step, prefix, result);
            if (step.TimeoutMilliseconds is not null)
            {
                result.Add(prefix + "timeoutMilliseconds не применяется к elementCount.");
            }

            var maxElements = step.MaxElements ?? 100;
            if (maxElements < 1 || maxElements > MaxElementsUpperBound)
            {
                result.Add(prefix + "maxElements должен быть 1–" + MaxElementsUpperBound + ".");
            }

            if (step.IncludeInstances == false && step.IncludeTypes == false)
            {
                result.Add(prefix + "includeInstances и includeTypes не могут быть false одновременно.");
            }
        }

        private static void ValidateCategoryCountStep(ScenarioStep step, string prefix, ScenarioValidationResult result)
        {
            ValidateCategoryAndCount(step, prefix, result);
            RejectUiFields(step, prefix, result);
            RejectViewFields(step, prefix, result);
            if (step.TimeoutMilliseconds is not null || step.MaxElements is not null ||
                step.IncludeInstances is not null || step.IncludeTypes is not null || step.FilterVisibleInCurrentView is not null)
            {
                result.Add(prefix + "categoryCount использует только category и count; фильтры elementCount здесь неприменимы.");
            }
        }

        private static void ValidateCategoryAndCount(ScenarioStep step, string prefix, ScenarioValidationResult result)
        {
            if (string.IsNullOrWhiteSpace(step.Category))
            {
                result.Add(prefix + "category обязателен и должен быть именем BuiltInCategory, например OST_Walls.");
            }
            else
            {
                ValidateCategoryName(step.Category!, prefix, result);
            }

            if (step.Count is null)
            {
                result.Add(prefix + "count обязателен: без числового ожидания шаг не является проверкой.");
            }
            else
            {
                ValidateNumericExpectation(step.Count, prefix + "count", result);
            }
        }

        private static void ValidateNumericExpectation(ScenarioNumericExpectation expectation, string prefix, ScenarioValidationResult result)
        {
            var operation = ScenarioComparison.NormalizeNumericOperator(expectation.Operator);
            if (operation != "equals" && operation != "notequals" && operation != "greaterthan" &&
                operation != "greaterorequal" && operation != "lessthan" && operation != "lessorequal" &&
                operation != "between")
            {
                result.Add(prefix + ": неизвестный operator '" + expectation.Operator + "'.");
                return;
            }

            if (!IsFinite(expectation.Value) || !IsFinite(expectation.SecondValue) || !IsFinite(expectation.Tolerance))
            {
                result.Add(prefix + ": NaN и бесконечность запрещены.");
            }

            if (expectation.Value is null)
            {
                result.Add(prefix + ": value обязателен.");
            }

            if (operation == "between")
            {
                if (expectation.SecondValue is null)
                {
                    result.Add(prefix + ": для between нужен secondValue.");
                }
                else if (expectation.Value is not null && expectation.SecondValue < expectation.Value)
                {
                    result.Add(prefix + ": для between secondValue должен быть не меньше value.");
                }
            }
            else if (expectation.SecondValue is not null)
            {
                result.Add(prefix + ": secondValue допустим только для between.");
            }

            if (expectation.Tolerance is not null)
            {
                if (expectation.Tolerance.Value < 0)
                {
                    result.Add(prefix + ": tolerance не может быть отрицательным.");
                }

                if (operation != "equals")
                {
                    result.Add(prefix + ": tolerance допустим только для equals.");
                }
            }
        }

        private static void ValidateSelector(ScenarioUiSelector selector, string prefix, ScenarioValidationResult result)
        {
            if (string.IsNullOrWhiteSpace(selector.AutomationId) &&
                string.IsNullOrWhiteSpace(selector.Name) &&
                string.IsNullOrWhiteSpace(selector.ControlType))
            {
                result.Add(prefix + ": нужен хотя бы один критерий automationId, name или controlType; одного windowTitle недостаточно.");
            }

            ValidateOptionalText(selector.WindowTitle, MaxSelectorLength, prefix + ".windowTitle", result);
            ValidateOptionalText(selector.AutomationId, MaxSelectorLength, prefix + ".automationId", result);
            ValidateOptionalText(selector.Name, MaxSelectorLength, prefix + ".name", result);
            ValidateOptionalText(selector.ControlType, MaxSelectorLength, prefix + ".controlType", result);
        }

        private static void ValidateExpectation(ScenarioUiExpectation? expectation, string prefix, ScenarioValidationResult result)
        {
            if (expectation is null)
            {
                return;
            }

            if (expectation.Exists == false &&
                (expectation.TextEquals is not null || expectation.TextContains is not null ||
                 expectation.ValueEquals is not null || expectation.ValueContains is not null ||
                 expectation.NameEquals is not null || expectation.NameContains is not null ||
                 expectation.ControlTypeEquals is not null || expectation.ToggleState is not null ||
                 expectation.ExpandCollapseState is not null || expectation.IsEnabled is not null ||
                 expectation.IsOffscreen is not null || expectation.IsSelected is not null))
            {
                result.Add(prefix + ": при exists=false нельзя задавать проверки состояния несуществующего контрола.");
            }

            ValidateOptionalText(expectation.TextEquals, MaxTextLength, prefix + ".textEquals", result);
            ValidateOptionalText(expectation.TextContains, MaxTextLength, prefix + ".textContains", result);
            ValidateOptionalText(expectation.ValueEquals, MaxTextLength, prefix + ".valueEquals", result);
            ValidateOptionalText(expectation.ValueContains, MaxTextLength, prefix + ".valueContains", result);
            ValidateOptionalText(expectation.NameEquals, MaxTextLength, prefix + ".nameEquals", result);
            ValidateOptionalText(expectation.NameContains, MaxTextLength, prefix + ".nameContains", result);
            ValidateOptionalText(expectation.ControlTypeEquals, MaxSelectorLength, prefix + ".controlTypeEquals", result);
            ValidateOptionalText(expectation.ToggleState, MaxSelectorLength, prefix + ".toggleState", result);
            ValidateOptionalText(expectation.ExpandCollapseState, MaxSelectorLength, prefix + ".expandCollapseState", result);
        }

        private static void ValidateUiActionFields(ScenarioUiAction action, string normalized, string prefix, ScenarioValidationResult result)
        {
            ValidateOptionalText(action.Handle, MaxSelectorLength, prefix + "handle", result);
            ValidateOptionalText(action.AutomationId, MaxSelectorLength, prefix + "automationId", result);
            ValidateOptionalText(action.Name, MaxSelectorLength, prefix + "name", result);
            ValidateOptionalText(action.ControlType, MaxSelectorLength, prefix + "controlType", result);
            ValidateOptionalText(action.WindowTitle, MaxSelectorLength, prefix + "windowTitle", result);
            ValidateOptionalText(action.WindowHandle, MaxSelectorLength, prefix + "windowHandle", result);
            ValidateOptionalText(action.ItemName, MaxTextLength, prefix + "itemName", result);
            ValidateOptionalText(action.Value, MaxUiValueLength, prefix + "value", result);
            ValidateOptionalText(action.StoreAs, 50, prefix + "storeAs", result);

            var hasSelector = !string.IsNullOrWhiteSpace(action.AutomationId) ||
                              !string.IsNullOrWhiteSpace(action.Name) ||
                              !string.IsNullOrWhiteSpace(action.ControlType);
            var hasHandle = !string.IsNullOrWhiteSpace(action.Handle) || action.UseLastHandle == true;
            if ((normalized == "find" || normalized == "wait") && !hasSelector)
            {
                result.Add(prefix + normalized + " требует селектор automationId/name/controlType; handle здесь не поддерживается.");
            }
            else if (normalized != "find" && normalized != "wait" && normalized != "delay" && !hasSelector && !hasHandle)
            {
                result.Add(prefix + normalized + " требует handle/useLastHandle или селектор automationId/name/controlType.");
            }

            if (normalized == "setvalue" && action.Value is null)
            {
                result.Add(prefix + "setValue требует value; пустая строка допустима, null — нет.");
            }

            if (normalized == "wait")
            {
                var wait = action.TimeoutMilliseconds ?? DefaultUiAssertTimeoutMilliseconds;
                if (wait < 100 || wait > MaxUiWaitMilliseconds)
                {
                    result.Add(prefix + "timeoutMilliseconds wait должен быть 100–" + MaxUiWaitMilliseconds + ".");
                }
            }

            if (normalized == "delay")
            {
                var delay = action.Milliseconds ?? action.TimeoutMilliseconds ?? 100;
                if (delay < 1 || delay > MaxUiDelayMilliseconds)
                {
                    result.Add(prefix + "milliseconds delay должен быть 1–" + MaxUiDelayMilliseconds + ".");
                }
            }

            if (normalized == "scroll")
            {
                if (!string.IsNullOrWhiteSpace(action.Direction) &&
                    !IsOneOf(action.Direction!, "up", "down", "left", "right"))
                {
                    result.Add(prefix + "direction scroll должен быть up/down/left/right.");
                }

                if (!string.IsNullOrWhiteSpace(action.Amount) &&
                    !IsOneOf(action.Amount!, "small", "large", "page"))
                {
                    result.Add(prefix + "amount scroll должен быть small/large/page.");
                }
            }
        }

        private static void ValidateHandleReference(
            ScenarioUiAction action,
            string normalized,
            HashSet<string> storedNames,
            bool hasPreviousHandle,
            string prefix,
            ScenarioValidationResult result)
        {
            if (!string.IsNullOrWhiteSpace(action.Handle) && action.Handle!.StartsWith("@", StringComparison.Ordinal))
            {
                var name = action.Handle.Substring(1);
                if (!storedNames.Contains(name))
                {
                    result.Add(prefix + "handle '" + action.Handle + "' ссылается на storeAs, который не был создан раньше в этом же пакете.");
                }
            }

            if (action.UseLastHandle == true && !hasPreviousHandle)
            {
                result.Add(prefix + "useLastHandle=true недопустим до первого действия, которое возвращает handle.");
            }
        }

        private static void RejectUiFields(ScenarioStep step, string prefix, ScenarioValidationResult result)
        {
            if (step.Selector is not null || step.Expect is not null || step.Actions is not null)
            {
                result.Add(prefix + "UI-поля selector/expect/actions недопустимы в этом виде шага.");
            }
        }

        private static void RejectModelFields(ScenarioStep step, string prefix, ScenarioValidationResult result)
        {
            if (step.Category is not null || step.Count is not null || step.MaxElements is not null ||
                step.IncludeInstances is not null || step.IncludeTypes is not null || step.FilterVisibleInCurrentView is not null)
            {
                result.Add(prefix + "поля модели category/count/filter/maxElements недопустимы в этом виде шага.");
            }
        }

        private static void RejectViewFields(ScenarioStep step, string prefix, ScenarioValidationResult result)
        {
            if (step.ViewName is not null || step.ViewType is not null || step.ViewScale is not null)
            {
                result.Add(prefix + "viewName/viewType/viewScale допустимы только в context.");
            }
        }

        private static bool IsAllowedKind(string kind)
        {
            return kind == "context" || kind == "uiassert" || kind == "uiactions" ||
                   kind == "elementcount" || kind == "categorycount";
        }

        private static string NormalizeToken(string value)
        {
            return value.Replace("-", string.Empty).Replace("_", string.Empty).Trim().ToLowerInvariant();
        }

        private static bool IsFullPath(string path)
        {
            try
            {
                var trimmed = path.Trim();
                return trimmed.Length > 2 && Path.IsPathRooted(trimmed) && Path.GetFullPath(trimmed).Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsFinite(double? value)
        {
            return value is null || !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);
        }

        private static bool IsOneOf(string value, params string[] allowed)
        {
            for (var index = 0; index < allowed.Length; index++)
            {
                if (string.Equals(value, allowed[index], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsValidStoreName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 50)
            {
                return false;
            }

            for (var index = 0; index < name.Length; index++)
            {
                var character = name[index];
                if (!char.IsLetterOrDigit(character) && character != '_' && character != '-')
                {
                    return false;
                }
            }

            return true;
        }

        private static void ValidateCategoryName(string category, string prefix, ScenarioValidationResult result)
        {
            if (category.Length > MaxNameLength)
            {
                result.Add(prefix + "category длиннее " + MaxNameLength + " символов.");
                return;
            }

            for (var index = 0; index < category.Length; index++)
            {
                var character = category[index];
                if (!char.IsLetterOrDigit(character) && character != '_')
                {
                    result.Add(prefix + "category должен быть именем BuiltInCategory из букв, цифр и '_', без произвольного текста.");
                    return;
                }
            }
        }

        private static void ValidateOptionalText(string? value, int maxLength, string field, ScenarioValidationResult result)
        {
            if (value is not null && value.Length > maxLength)
            {
                result.Add(field + " длиннее " + maxLength + " символов.");
            }
        }
    }
}
