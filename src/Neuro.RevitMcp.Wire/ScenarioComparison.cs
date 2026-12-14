// [ai-assisted]
using System;
using System.Globalization;

namespace Neuro.RevitMcp.Wire
{
    /// <summary>
    /// Чистые сравнения ожиданий сценария без обращения к Revit, файлам или процессам.
    /// Текст сравнивается без учёта регистра, как селекторы UI Automation в канале.
    /// </summary>
    public static class ScenarioComparison
    {
        /// <summary>
        /// Сравнивает текст в режиме equals или contains.
        /// </summary>
        public static bool TextMatches(string? actual, string expected, string mode)
        {
            if (actual is null)
            {
                return false;
            }

            var normalized = NormalizeTextMode(mode);
            if (normalized == "equals")
            {
                return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            }

            if (normalized == "contains")
            {
                return actual.IndexOf(expected, StringComparison.OrdinalIgnoreCase) >= 0;
            }

            return false;
        }

        /// <summary>
        /// Сравнивает число с типизированным ожиданием. Возвращает false и причину при невыполнении.
        /// </summary>
        public static bool NumberMatches(double actual, ScenarioNumericExpectation expectation, out string reason)
        {
            if (expectation is null)
            {
                reason = "Числовое ожидание не задано.";
                return false;
            }

            if (!IsFinite(actual))
            {
                reason = "Фактическое значение не является конечным числом.";
                return false;
            }

            if (!IsFinite(expectation.Value) || !IsFinite(expectation.SecondValue) || !IsFinite(expectation.Tolerance))
            {
                reason = "Ожидание содержит NaN или бесконечность.";
                return false;
            }

            if (expectation.Value is null)
            {
                reason = "В числовом ожидании не задан value.";
                return false;
            }

            var operation = NormalizeNumericOperator(expectation.Operator);
            var value = expectation.Value ?? 0;
            var tolerance = expectation.Tolerance ?? 0;
            var matched = false;
            var description = string.Empty;
            switch (operation)
            {
                case "equals":
                    matched = Math.Abs(actual - value) <= tolerance;
                    description = tolerance > 0
                        ? "равно " + Format(value) + " ± " + Format(tolerance)
                        : "равно " + Format(value);
                    break;
                case "notequals":
                    matched = Math.Abs(actual - value) > tolerance;
                    description = "не равно " + Format(value);
                    break;
                case "greaterthan":
                    matched = actual > value;
                    description = "> " + Format(value);
                    break;
                case "greaterorequal":
                    matched = actual >= value;
                    description = ">= " + Format(value);
                    break;
                case "lessthan":
                    matched = actual < value;
                    description = "< " + Format(value);
                    break;
                case "lessorequal":
                    matched = actual <= value;
                    description = "<= " + Format(value);
                    break;
                case "between":
                    var upper = expectation.SecondValue ?? value;
                    matched = actual >= value && actual <= upper;
                    description = "между " + Format(value) + " и " + Format(upper) + " включительно";
                    break;
                default:
                    reason = "Неизвестный числовой оператор '" + expectation.Operator + "'.";
                    return false;
            }

            reason = matched
                ? string.Empty
                : "Фактическое значение " + Format(actual) + "; ожидалось " + description + ".";
            return matched;
        }

        /// <summary>
        /// Нормализует оператор числового сравнения.
        /// </summary>
        public static string NormalizeNumericOperator(string? operation)
        {
            if (operation is null || string.IsNullOrWhiteSpace(operation))
            {
                return "equals";
            }

            var normalized = operation.Replace("-", string.Empty).Replace("_", string.Empty).Trim().ToLowerInvariant();
            switch (normalized)
            {
                case "eq":
                case "equal":
                case "equals":
                    return "equals";
                case "ne":
                case "notequal":
                case "notequals":
                    return "notequals";
                case "gt":
                case "greaterthan":
                    return "greaterthan";
                case "gte":
                case "ge":
                case "greaterorequal":
                case "greaterthanorequal":
                    return "greaterorequal";
                case "lt":
                case "lessthan":
                    return "lessthan";
                case "lte":
                case "le":
                case "lessorequal":
                case "lessthanorequal":
                    return "lessorequal";
                case "between":
                case "range":
                    return "between";
                default:
                    return normalized;
            }
        }

        private static string NormalizeTextMode(string mode)
        {
            return string.IsNullOrWhiteSpace(mode)
                ? string.Empty
                : mode.Replace("-", string.Empty).Replace("_", string.Empty).Trim().ToLowerInvariant();
        }

        private static bool IsFinite(double? value)
        {
            return value is null || !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);
        }

        private static string Format(double value)
        {
            return value.ToString("G17", CultureInfo.InvariantCulture);
        }
    }
}
