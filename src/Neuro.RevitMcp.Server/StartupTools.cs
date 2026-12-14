// [ai-assisted]
using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Наблюдаемые статусы запуска Revit. Инструменты только читают процесс, диалоги и read-only канал.
/// </summary>
[McpServerToolType]
public sealed class StartupTools
{
    private readonly RevitGateway _gateway;

    public StartupTools(RevitGateway gateway)
    {
        _gateway = gateway;
    }

    /// <summary>
    /// Возвращает текущий статус запуска конкретного Revit.
    /// </summary>
    [McpServerTool(ReadOnly = true, Name = "get_startup_status")]
    [Description("Read-only startup status for a specific Revit instance. Requires a positive processId; there is no fallback. Shows process/channel/document/ready, runtime/build years, paths, dialogs, automatic clicks (click submission only, not confirmation), and errors. Changes nothing.")]
    public async Task<JsonElement> GetStartupStatus(
        [Description("Required positive process id of the specific Revit process. There is no fallback to another PID.")] int processId,
        CancellationToken cancellationToken = default)
    {
        if (processId <= 0)
        {
            return Error("processId обязателен и должен быть положительным номером конкретного процесса Revit.");
        }

        try
        {
            var capture = await CaptureAsync(processId, cancellationToken).ConfigureAwait(false);
            return ToJsonElement(capture.Body);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Error("get_startup_status завершился сбоем " + exception.GetType().Name + ": " + exception.Message);
        }
    }

    /// <summary>
    /// Ждёт готовности конкретного Revit с ограниченным таймаутом.
    /// </summary>
    [McpServerTool(ReadOnly = true, Name = "wait_until_ready")]
    [Description("Read-only wait for readiness of a specific Revit instance by required processId. timeoutSeconds is 1–900, default 120. Ready only after a live process, a channel confirmed for the required PID, consistent runtimeYear/buildYear, and the required document; modelPath is compared as a full path, and startup without a model is handled separately. When a blocking dialog is present, no ExternalEvent is sent and the result is blocked with the reason. Changes nothing.")]
    public async Task<JsonElement> WaitUntilReady(
        [Description("Required positive process id of the specific Revit process. There is no fallback to another PID.")] int processId,
        [Description("Maximum wait time in seconds: 1–900, default 120.")] int timeoutSeconds = 120,
        CancellationToken cancellationToken = default)
    {
        if (processId <= 0)
        {
            return Error("processId обязателен и должен быть положительным номером конкретного процесса Revit.");
        }

        if (timeoutSeconds is < 1 or > 900)
        {
            return Error("timeoutSeconds должен быть в диапазоне 1–900.");
        }

        var startedUtc = DateTime.UtcNow;
        var deadline = startedUtc.AddSeconds(timeoutSeconds);
        using var timeoutTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutTokenSource.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var waitToken = timeoutTokenSource.Token;
        var attempts = 0;
        var delaySeconds = 2;
        StartupCapture? last = null;
        try
        {
            while (true)
            {
                waitToken.ThrowIfCancellationRequested();
                attempts++;
                last = await CaptureAsync(processId, waitToken).ConfigureAwait(false);
                if (last.Ready)
                {
                    return WaitResult(last, "ready", false, false, startedUtc, timeoutSeconds, attempts,
                        "Revit готов: процесс, канал, год и документ подтверждены.");
                }

                if (last.State == "exited")
                {
                    return WaitResult(last, "processExited", false, false, startedUtc, timeoutSeconds, attempts,
                        "Процесс завершился до готовности.");
                }

                if (last.State is "mismatch" or "error")
                {
                    return WaitResult(last, last.State, false, false, startedUtc, timeoutSeconds, attempts,
                        "Ожидание остановлено fail-closed: " + last.Reason);
                }

                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    var outcome = last.State == "blocked" ? "blocked" : "timeout";
                    return WaitResult(last, outcome, true, false, startedUtc, timeoutSeconds, attempts,
                        "Готовность не подтверждена за " + timeoutSeconds + " с. Последняя причина: " + last.Reason);
                }

                await Task.Delay(TimeSpan.FromSeconds(Math.Min(delaySeconds, remaining.TotalSeconds)), waitToken)
                    .ConfigureAwait(false);
                delaySeconds = Math.Min(10, delaySeconds + 2);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return WaitResult(last, "cancelled", false, true, startedUtc, timeoutSeconds, attempts,
                "Ожидание отменено вызывающей стороной.");
        }
        catch (OperationCanceledException) when (timeoutTokenSource.IsCancellationRequested)
        {
            var outcome = last?.State == "blocked" ? "blocked" : "timeout";
            return WaitResult(last, outcome, true, false, startedUtc, timeoutSeconds, attempts,
                "Готовность не подтверждена за " + timeoutSeconds + " с." +
                (last is null ? string.Empty : " Последняя причина: " + last.Reason));
        }
        catch (Exception exception)
        {
            return WaitResult(last, "error", false, false, startedUtc, timeoutSeconds, attempts,
                "wait_until_ready завершился сбоем " + exception.GetType().Name + ": " + exception.Message);
        }
    }

    private async Task<StartupCapture> CaptureAsync(int processId, CancellationToken cancellationToken)
    {
        var probe = await StartupReadiness.ProbeAsync(_gateway, processId, cancellationToken).ConfigureAwait(false);
        var track = StartupTracker.Get(processId, probe.ProcessStartUtc, probe.ProcessAlive);
        probe.StaleTrackerIgnored = StartupTracker.HasMismatchedTrack(processId, probe.ProcessStartUtc, probe.ProcessAlive);
        var evaluation = StartupStatusEvaluator.Evaluate(processId, probe, track);
        if (track is not null)
        {
            track = StartupTracker.Get(processId, probe.ProcessStartUtc, probe.ProcessAlive) ?? track;
        }

        return new StartupCapture(
            StartupStatusEvaluator.BuildResponse(processId, probe, track, evaluation),
            evaluation.Ready,
            evaluation.State,
            evaluation.Reason);
    }

    private static JsonElement WaitResult(
        StartupCapture? capture,
        string outcome,
        bool timedOut,
        bool cancelled,
        DateTime startedUtc,
        int timeoutSeconds,
        int attempts,
        string waitReason)
    {
        var body = capture?.Body ?? new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["ready"] = false,
            ["state"] = outcome,
            ["reason"] = waitReason,
            ["readOnly"] = true
        };
        body["wait"] = new Dictionary<string, object?>
        {
            ["outcome"] = outcome,
            ["reason"] = waitReason,
            ["timeoutSeconds"] = timeoutSeconds,
            ["timedOut"] = timedOut,
            ["cancelled"] = cancelled,
            ["attempts"] = attempts,
            ["elapsedSeconds"] = Math.Max(0, (int)(DateTime.UtcNow - startedUtc).TotalSeconds)
        };
        return ToJsonElement(body);
    }

    private static JsonElement Error(string message)
    {
        return ToJsonElement(new Dictionary<string, object?>
        {
            ["ok"] = false,
            ["error"] = message
        });
    }

    private static JsonElement ToJsonElement(object value)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(value));
        return document.RootElement.Clone();
    }

    private sealed class StartupCapture
    {
        public StartupCapture(Dictionary<string, object?> body, bool ready, string state, string reason)
        {
            Body = body;
            Ready = ready;
            State = state;
            Reason = reason;
        }

        public Dictionary<string, object?> Body { get; }
        public bool Ready { get; }
        public string State { get; }
        public string Reason { get; }
    }
}
