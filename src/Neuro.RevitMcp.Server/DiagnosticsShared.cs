// [ai-assisted]
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Небольшие общие проверки и безопасная сборка JSON для live-диагностики.
/// </summary>
internal static class DiagnosticsShared
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly Regex RevitYearRegex = new(
        @"\bRevit\s*(202[0-7])\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SensitivePairRegex = new(
        @"(password|passwd|pwd|token|secret|api[_-]?key|authorization|cookie|session(?:[_-]?id)?)(\s*[""']?\s*[:=]\s*)(""[^""\r\n]*""|'[^'\r\n]*'|[^\s,;&]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BearerRegex = new(
        @"\bBearer\s+[A-Za-z0-9._~+/=-]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WideSensitiveValueRegex = new(
        @"(authorization|cookie)(\s*[""']?\s*[:=]\s*)[^\r\n]*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UrlCredentialRegex = new(
        @"\b([a-z][a-z0-9+.-]*):\/\/[^\s\/:@]+:[^\s@]+@",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static string ToJson(object value)
    {
        return JsonSerializer.Serialize(value, JsonOptions);
    }

    internal static string ErrorJson(string message, object? details = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = false,
            ["error"] = CleanText(message, 600)
        };
        if (details is not null)
        {
            payload["details"] = details;
        }

        return ToJson(payload);
    }

    /// <summary>
    /// Fail closed: положительный PID обязан принадлежать живому процессу с именем Revit.
    /// Метод никогда не ищет замену по году или по единственному запущенному процессу.
    /// </summary>
    internal static bool TryOpenLiveRevit(int processId, out Process? process, out string? error)
    {
        process = null;
        error = null;
        if (processId <= 0)
        {
            error = "processId обязателен и должен быть положительным PID конкретного процесса Revit.";
            return false;
        }

        Process? candidate = null;
        try
        {
            candidate = Process.GetProcessById(processId);
            if (candidate.HasExited)
            {
                error = "Процесс " + processId + " уже завершён.";
                return false;
            }

            if (!string.Equals(candidate.ProcessName, "Revit", StringComparison.OrdinalIgnoreCase))
            {
                error = "PID " + processId + " принадлежит процессу '" + candidate.ProcessName + "', а не Revit. Другой процесс не выбирался.";
                return false;
            }

            process = candidate;
            return true;
        }
        catch (Exception exception)
        {
            error = "PID " + processId + " не подтверждён как живой Revit: " + exception.GetType().Name + ".";
            return false;
        }
        finally
        {
            if (process is null)
            {
                candidate?.Dispose();
            }
        }
    }

    internal static string? TryReadProcessPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    internal static int? InferYearFromPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var match = RevitYearRegex.Match(path);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var year))
        {
            return null;
        }

        return year is >= 2020 and <= 2027 ? year : (int?)null;
    }

    internal static int? TryReadProcessYear(Process process)
    {
        return InferYearFromPath(TryReadProcessPath(process));
    }

    internal static DateTimeOffset? TryReadProcessStartUtc(Process process)
    {
        try
        {
            return new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
        }
        catch
        {
            return null;
        }
    }

    internal static int Clamp(int value, int minimum, int maximum)
    {
        return Math.Min(maximum, Math.Max(minimum, value));
    }

    internal static string CleanText(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        var normalized = string.Join(" ", builder.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength] + "…";
    }

    internal static string RedactSecrets(string text)
    {
        var redacted = BearerRegex.Replace(text, "Bearer <redacted>");
        redacted = WideSensitiveValueRegex.Replace(
            redacted,
            match => match.Groups[1].Value + match.Groups[2].Value + "<redacted>");
        redacted = SensitivePairRegex.Replace(
            redacted,
            match => match.Groups[1].Value + match.Groups[2].Value + "<redacted>");
        return UrlCredentialRegex.Replace(redacted, "$1://<redacted>@");
    }

    internal static string UtcText(DateTimeOffset value)
    {
        return value.ToUniversalTime().ToString("O");
    }
}
