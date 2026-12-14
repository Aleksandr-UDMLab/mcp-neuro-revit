// [ai-assisted]
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Узкая read-only проверка конкретного PID. Не меняет sticky process, document pin и режимы Revit.
/// </summary>
internal static class StartupReadiness
{
    private const int ProbeTimeoutSeconds = 5;
    private const int TimedOutProbeQuietSeconds = 35;
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> ProbeLocks = new();
    private static readonly ConcurrentDictionary<int, DateTime> TimedOutProbeQuietUntilUtc = new();

    public static async Task<StartupProbe> ProbeAsync(
        RevitGateway gateway,
        int processId,
        CancellationToken cancellationToken)
    {
        var gate = ProbeLocks.GetOrAdd(processId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var probe = new StartupProbe
            {
                ProcessId = processId,
                CheckedAtUtc = DateTime.UtcNow
            };
            FillProcess(probe);
            FillDialogs(probe);
            FillCatalog(probe);

            if (!CanProbeChannel(probe))
            {
                return probe;
            }

            probe.CommandsAttempted = true;
            var arguments = new Dictionary<string, object?>
            {
                ["timeoutSeconds"] = ProbeTimeoutSeconds
            };
            JsonElement bridge = default;
            try
            {
                bridge = await gateway.CallReadOnlyAsync(
                    "get_bridge_info",
                    new Dictionary<string, object?>(arguments),
                    year: null,
                    processId: processId,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                probe.BridgeError = "get_bridge_info завершился сбоем " + exception.GetType().Name + ": " + exception.Message;
                probe.ViewError = "get_current_view_info не отправлялся: get_bridge_info не подтвердил канал";
                return probe;
            }

            ParseBridge(probe, bridge);
            if (!probe.BridgeOk)
            {
                if (IsTimeoutResponse(bridge))
                {
                    NoteProbeTimeout(processId);
                }

                probe.ViewError = "get_current_view_info не отправлялся: get_bridge_info не подтвердил канал";
                return probe;
            }

            probe.ViewAttempted = true;
            JsonElement view = default;
            try
            {
                view = await gateway.CallReadOnlyAsync(
                    "get_current_view_info",
                    new Dictionary<string, object?>(arguments),
                    year: null,
                    processId: processId,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                probe.ViewError = "get_current_view_info завершился сбоем " + exception.GetType().Name + ": " + exception.Message;
                return probe;
            }

            ParseView(probe, view);
            if (!probe.ViewOk && IsTimeoutResponse(view))
            {
                NoteProbeTimeout(processId);
            }

            return probe;
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool IsTimeoutResponse(JsonElement response)
    {
        return response.ValueKind == JsonValueKind.Object &&
               response.TryGetProperty("timedOut", out var timedOut) &&
               timedOut.ValueKind == JsonValueKind.True;
    }

    private static void NoteProbeTimeout(int processId)
    {
        TimedOutProbeQuietUntilUtc[processId] = DateTime.UtcNow.AddSeconds(TimedOutProbeQuietSeconds);
    }

    private static bool CanProbeChannel(StartupProbe probe)
    {
        if (!probe.ProcessAlive)
        {
            probe.CommandsSkippedReason = "процесс не жив";
            return false;
        }

        if (!probe.IsRevitProcess)
        {
            probe.CommandsSkippedReason = "PID принадлежит не Revit";
            return false;
        }

        if (probe.EndpointCount != 1)
        {
            probe.CommandsSkippedReason = probe.EndpointCount == 0
                ? "endpoint канала ещё не объявлен"
                : "для PID найдено несколько endpoint";
            return false;
        }

        if (probe.Responding != true)
        {
            probe.CommandsSkippedReason = probe.Responding == false
                ? "UI-поток Revit не отвечает; новые ExternalEvent не отправляются"
                : "отзывчивость UI-потока Revit не подтверждена; новые ExternalEvent не отправляются";
            return false;
        }

        if (TimedOutProbeQuietUntilUtc.TryGetValue(probe.ProcessId, out var quietUntilUtc))
        {
            if (quietUntilUtc > DateTime.UtcNow)
            {
                probe.CommandsSkippedReason = "предыдущий probe не ответил вовремя; пауза перед новым ExternalEvent до " + quietUntilUtc.ToString("O");
                return false;
            }

            TimedOutProbeQuietUntilUtc.TryRemove(probe.ProcessId, out _);
        }

        if (probe.BlockingDialogsError is not null)
        {
            probe.CommandsSkippedReason = "не удалось проверить модальные диалоги";
            return false;
        }

        if (probe.BlockingDialogs.Length > 0)
        {
            probe.CommandsSkippedReason = "есть блокирующий диалог; новые ExternalEvent не отправляются";
            return false;
        }

        return true;
    }

    private static void FillProcess(StartupProbe probe)
    {
        try
        {
            using var process = Process.GetProcessById(probe.ProcessId);
            probe.ProcessFound = true;
            probe.ProcessName = process.ProcessName;
            probe.IsRevitProcess = process.ProcessName.Equals("Revit", StringComparison.OrdinalIgnoreCase);
            probe.ProcessExited = process.HasExited;
            probe.ProcessAlive = !process.HasExited;
            if (probe.ProcessAlive)
            {
                try
                {
                    process.Refresh();
                    probe.Responding = process.Responding;
                    probe.MainWindowTitle = process.MainWindowTitle;
                }
                catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    probe.ProcessError = "Не удалось обновить состояние процесса: " + exception.Message;
                }
            }

            try
            {
                probe.ProcessStartUtc = process.StartTime.ToUniversalTime();
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                probe.ProcessError = Append(probe.ProcessError, "Не удалось прочитать время старта процесса: " + exception.Message);
            }

            try
            {
                probe.ProcessPath = process.MainModule?.FileName;
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                probe.ProcessPathError = exception.Message;
            }
        }
        catch (ArgumentException)
        {
            probe.ProcessFound = false;
            probe.ProcessAlive = false;
            probe.ProcessExited = true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            probe.ProcessError = Append(probe.ProcessError, "Ошибка чтения процесса: " + exception.Message);
        }
    }

    private static void FillDialogs(StartupProbe probe)
    {
        if (!probe.ProcessAlive)
        {
            return;
        }

        try
        {
            probe.BlockingDialogs = (RevitWindowProbe.BlockingDialogs(probe.ProcessId) ?? Array.Empty<string>())
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Select(text => text.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .ToArray();
        }
        catch (Exception exception)
        {
            probe.BlockingDialogsError = exception.GetType().Name + ": " + exception.Message;
        }
    }

    private static void FillCatalog(StartupProbe probe)
    {
        try
        {
            var endpoints = RevitCatalog.Alive()
                .Where(endpoint => endpoint.ProcessId == probe.ProcessId)
                .ToList();
            probe.EndpointCount = endpoints.Count;
            probe.EndpointYear = endpoints.Count == 1 ? endpoints[0].Year : null;
        }
        catch (Exception exception)
        {
            probe.CatalogError = exception.GetType().Name + ": " + exception.Message;
        }
    }

    private static void ParseBridge(StartupProbe probe, JsonElement response)
    {
        if (!TryReadCommandResult(response, "get_bridge_info", out var result, out var error))
        {
            probe.BridgeError = error;
            return;
        }

        probe.BridgeOk = true;
        probe.BridgeProcessId = ReadInt32(result, "processId");
        probe.BridgeYear = ReadInt32(result, "revitYear", "year");
        probe.BridgeVersion = ReadString(result, "addinVersion", "bridgeVersion", "version");
        probe.IsViewerMode = ReadBoolean(result, "isViewerMode");
    }

    private static void ParseView(StartupProbe probe, JsonElement response)
    {
        if (!TryReadCommandResult(response, "get_current_view_info", out var result, out var error))
        {
            probe.ViewError = error;
            probe.NoOpenProject = error?.Contains("нет открытого проекта", StringComparison.OrdinalIgnoreCase) == true;
            return;
        }

        probe.ViewOk = true;
        probe.ViewProcessId = ReadInt32(result, "processId");
        probe.ViewYear = ReadInt32(result, "year", "revitYear");
        probe.RuntimeYear = ReadInt32(result, "runtimeYear");
        probe.DocumentPath = ReadString(result, "documentPath", "documentPathName", "documentFullPath", "pathName");
        probe.DocumentTitle = ReadString(result, "documentTitle");
    }

    private static bool TryReadCommandResult(
        JsonElement response,
        string command,
        out JsonElement result,
        out string? error)
    {
        result = default;
        error = null;
        if (response.ValueKind != JsonValueKind.Object)
        {
            error = command + " вернул ответ не в форме объекта JSON.";
            return false;
        }

        if (response.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            if (response.TryGetProperty("result", out var value) && value.ValueKind == JsonValueKind.Object)
            {
                result = value.Clone();
                return true;
            }

            error = command + " вернул успешный ответ без объекта result.";
            return false;
        }

        error = response.TryGetProperty("error", out var errorValue) && errorValue.ValueKind == JsonValueKind.String
            ? errorValue.GetString()
            : command + " завершился без ok:true.";
        return false;
    }

    private static int? ReadInt32(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out var number))
            {
                return number;
            }
        }

        return null;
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

    private static bool? ReadBoolean(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value) &&
                (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False))
            {
                return value.GetBoolean();
            }
        }

        return null;
    }

    private static string Append(string? first, string second)
    {
        return string.IsNullOrWhiteSpace(first) ? second : first + " " + second;
    }
}

internal sealed class StartupProbe
{
    public int ProcessId { get; init; }
    public DateTime CheckedAtUtc { get; init; }
    public bool ProcessFound { get; set; }
    public bool ProcessAlive { get; set; }
    public bool ProcessExited { get; set; }
    public bool IsRevitProcess { get; set; }
    public string? ProcessName { get; set; }
    public DateTime? ProcessStartUtc { get; set; }
    public string? ProcessPath { get; set; }
    public string? ProcessPathError { get; set; }
    public bool? Responding { get; set; }
    public string? MainWindowTitle { get; set; }
    public string? ProcessError { get; set; }
    public string[] BlockingDialogs { get; set; } = Array.Empty<string>();
    public string? BlockingDialogsError { get; set; }
    public int EndpointCount { get; set; }
    public int? EndpointYear { get; set; }
    public string? CatalogError { get; set; }
    public bool CommandsAttempted { get; set; }
    public string? CommandsSkippedReason { get; set; }
    public bool BridgeOk { get; set; }
    public string? BridgeError { get; set; }
    public int? BridgeProcessId { get; set; }
    public int? BridgeYear { get; set; }
    public string? BridgeVersion { get; set; }
    public bool? IsViewerMode { get; set; }
    public bool ViewAttempted { get; set; }
    public bool ViewOk { get; set; }
    public string? ViewError { get; set; }
    public bool NoOpenProject { get; set; }
    public int? ViewProcessId { get; set; }
    public int? ViewYear { get; set; }
    public int? RuntimeYear { get; set; }
    public string? DocumentPath { get; set; }
    public string? DocumentTitle { get; set; }
    public bool StaleTrackerIgnored { get; set; }
}
