// [ai-assisted]
namespace Neuro.RevitMcp.Server;

/// <summary>
/// Сводит процесс, канал, документ и журнал запуска в fail-closed статус готовности.
/// </summary>
internal static class StartupStatusEvaluator
{
    public static StartupEvaluation Evaluate(int processId, StartupProbe probe, StartupTrackerSnapshot? track)
    {
        var evaluation = new StartupEvaluation
        {
            ProcessPathYear = YearFromProcessPath(probe.ProcessPath),
            RuntimeYear = probe.RuntimeYear
        };
        EvaluateProcess(processId, probe, evaluation);
        EvaluateYear(track, probe, evaluation);
        EvaluateChannel(processId, probe, evaluation);
        EvaluateDocument(processId, track, probe, evaluation);
        FinishEvaluation(processId, probe, evaluation);

        if (!evaluation.Ready &&
            track is not null &&
            track.LaunchedUtc is DateTime launchedUtc &&
            track.StartupTimeoutSeconds is int startupTimeoutSeconds &&
            evaluation.Process.Status != "exited" &&
            DateTime.UtcNow > launchedUtc.AddSeconds(startupTimeoutSeconds) &&
            probe.ProcessStartUtc is not null)
        {
            StartupTracker.TimeoutObserved(processId, probe.ProcessStartUtc.Value, startupTimeoutSeconds);
        }

        if (track is not null && probe.ProcessStartUtc is not null)
        {
            if (evaluation.Channel.Status == "ready")
            {
                StartupTracker.StageConfirmed(processId, probe.ProcessStartUtc.Value, "channel");
            }

            if (evaluation.Document.Status == "ready" ||
                evaluation.Document.Status == "not_required" && evaluation.Channel.Status == "ready")
            {
                StartupTracker.StageConfirmed(processId, probe.ProcessStartUtc.Value, "document");
            }

            if (evaluation.Ready)
            {
                StartupTracker.StageConfirmed(processId, probe.ProcessStartUtc.Value, "ready");
            }
        }

        return evaluation;
    }

    public static Dictionary<string, object?> BuildResponse(
        int processId,
        StartupProbe probe,
        StartupTrackerSnapshot? track,
        StartupEvaluation evaluation)
    {
        var now = DateTime.UtcNow;
        var stageTimes = track?.StageTimes.ToDictionary(pair => pair.Key, pair => pair.Value) ?? new Dictionary<string, DateTime>();
        var clicks = track?.Clicks.ToArray() ?? Array.Empty<StartupClickObservation>();
        var detectedDialogs = track?.Dialogs.ToArray() ?? Array.Empty<StartupDialogObservation>();
        var trackerEvents = track?.Events.ToArray() ?? Array.Empty<StartupTrackerEvent>();
        object? documentRequired = null;
        if (!string.IsNullOrWhiteSpace(track?.ExpectedDocumentPath))
        {
            documentRequired = true;
        }
        else if (track?.Source == "launch_revit" && track.LaunchWithoutModel)
        {
            documentRequired = false;
        }

        DateTime? startupDeadlineUtc = null;
        if (track is not null &&
            track.LaunchedUtc is DateTime launchedUtc &&
            track.StartupTimeoutSeconds is int startupTimeoutSeconds)
        {
            startupDeadlineUtc = launchedUtc.AddSeconds(startupTimeoutSeconds);
        }

        var errorList = evaluation.Errors.ToList();
        if (track?.LastError is { Length: > 0 } lastError)
        {
            errorList.Add(lastError);
        }

        var errors = errorList
            .Where(error => !string.IsNullOrWhiteSpace(error))
            .Distinct()
            .Take(20)
            .ToArray();

        return new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["processId"] = processId,
            ["ready"] = evaluation.Ready,
            ["state"] = evaluation.State,
            ["reason"] = evaluation.Reason,
            ["readOnly"] = true,
            ["tracked"] = track is not null,
            ["tracking"] = new Dictionary<string, object?>
            {
                ["identity"] = track is null ? null : "processId+processStartUtc",
                ["source"] = track?.Source,
                ["staleTrackerIgnored"] = probe.StaleTrackerIgnored
            },
            ["stages"] = new Dictionary<string, object?>
            {
                ["process"] = StageJson(evaluation.Process),
                ["channel"] = StageJson(evaluation.Channel),
                ["document"] = StageJson(evaluation.Document),
                ["ready"] = StageJson(new StartupStage(
                    evaluation.Ready ? "ready" : "pending",
                    evaluation.Ready ? "Все проверки пройдены." : evaluation.Reason))
            },
            ["checks"] = new Dictionary<string, object?>
            {
                ["year"] = StageJson(evaluation.Year)
            },
            ["expected"] = new Dictionary<string, object?>
            {
                ["revitYear"] = track?.Year,
                ["documentPath"] = track?.ExpectedDocumentPath,
                ["documentRequired"] = documentRequired,
                ["launchWithoutModel"] = track?.LaunchWithoutModel == true
            },
            ["actual"] = new Dictionary<string, object?>
            {
                ["processId"] = evaluation.ActualProcessId,
                ["processName"] = probe.ProcessName,
                ["processPath"] = probe.ProcessPath,
                ["processPathError"] = probe.ProcessPathError,
                ["runtimeYear"] = evaluation.RuntimeYear,
                ["buildYear"] = evaluation.BuildYear,
                ["processPathYear"] = evaluation.ProcessPathYear,
                ["endpointYear"] = probe.EndpointYear,
                ["bridgeYear"] = probe.BridgeYear,
                ["viewYear"] = probe.ViewYear,
                ["documentPath"] = probe.DocumentPath,
                ["documentTitle"] = probe.DocumentTitle,
                ["mainWindowTitle"] = probe.MainWindowTitle,
                ["responding"] = probe.Responding,
                ["viewerMode"] = probe.IsViewerMode,
                ["bridgeVersion"] = probe.BridgeVersion
            },
            ["times"] = new Dictionary<string, object?>
            {
                ["checkedAtUtc"] = probe.CheckedAtUtc,
                ["processStartUtc"] = probe.ProcessStartUtc ?? track?.ProcessStartUtc,
                ["launchedUtc"] = track?.LaunchedUtc,
                ["startupDeadlineUtc"] = startupDeadlineUtc,
                ["startupTimeoutExceeded"] = !evaluation.Ready && startupDeadlineUtc is not null && now > startupDeadlineUtc,
                ["startupTimeoutObservedUtc"] = track?.StartupTimeoutObservedUtc,
                ["elapsedSinceProcessStartSeconds"] = probe.ProcessStartUtc is null
                    ? null
                    : Math.Max(0, (int)(now - probe.ProcessStartUtc.Value).TotalSeconds),
                ["firstConfirmedUtc"] = stageTimes.Count == 0
                    ? null
                    : stageTimes.ToDictionary(pair => pair.Key, pair => pair.Value)
            },
            ["dialogs"] = new Dictionary<string, object?>
            {
                ["blocking"] = probe.BlockingDialogs,
                ["blockingProbeError"] = probe.BlockingDialogsError,
                ["detected"] = detectedDialogs
                    .OrderBy(dialog => dialog.FirstSeenUtc)
                    .Select(dialog => new
                    {
                        kind = dialog.Kind,
                        title = dialog.Title,
                        firstSeenUtc = dialog.FirstSeenUtc,
                        lastSeenUtc = dialog.LastSeenUtc,
                        sightings = dialog.Sightings
                    })
                    .ToArray(),
                ["clicks"] = clicks
                    .OrderBy(click => click.SentUtc)
                    .Select(click => new
                    {
                        kind = click.Kind,
                        buttonText = click.ButtonText,
                        sentUtc = click.SentUtc
                    })
                    .ToArray(),
                ["clickSemantics"] = "click означает только отправку BM_CLICK кнопке; закрытие диалога этим не подтверждено"
            },
            ["startupCloser"] = new Dictionary<string, object?>
            {
                ["requested"] = track?.AutoCloseRequested == true,
                ["startedUtc"] = track?.CloserStartedUtc,
                ["finishedUtc"] = track?.CloserFinishedUtc,
                ["timeoutSeconds"] = track?.CloserTimeoutSeconds,
                ["timedOut"] = track?.CloserTimedOut,
                ["processExited"] = track?.CloserProcessExited,
                ["channelFileSeen"] = track?.CloserChannelFileSeen,
                ["addinTrustClicks"] = clicks.Count(click => click.Kind == "addinTrust"),
                ["unresolvedLinksClicks"] = clicks.Count(click => click.Kind == "unresolvedLinks"),
                ["viewerCloseClicks"] = clicks.Count(click => click.Kind == "viewerWarning")
            },
            ["channel"] = new Dictionary<string, object?>
            {
                ["endpointCount"] = probe.EndpointCount,
                ["endpointYear"] = probe.EndpointYear,
                ["commandsAttempted"] = probe.CommandsAttempted,
                ["commandsSkippedReason"] = probe.CommandsSkippedReason,
                ["bridgeError"] = probe.BridgeError,
                ["viewError"] = probe.ViewError,
                ["usedCommands"] = !probe.CommandsAttempted
                    ? Array.Empty<string>()
                    : probe.ViewAttempted
                        ? new[] { "get_bridge_info", "get_current_view_info" }
                        : new[] { "get_bridge_info" }
            },
            ["errors"] = errors,
            ["events"] = trackerEvents
                .TakeLast(20)
                .Select(item => new
                {
                    utc = item.Utc,
                    stage = item.Stage,
                    message = item.Message
                })
                .ToArray()
        };
    }

    private static void EvaluateProcess(int processId, StartupProbe probe, StartupEvaluation evaluation)
    {
        if (!probe.ProcessFound || probe.ProcessExited)
        {
            evaluation.Process = new StartupStage("exited", "Процесс Revit " + processId + " не найден или уже завершён.");
            evaluation.ActualProcessId = null;
            return;
        }

        evaluation.ActualProcessId = processId;
        if (!probe.IsRevitProcess)
        {
            evaluation.Process = new StartupStage("error", "PID " + processId + " принадлежит процессу '" + probe.ProcessName + "', а не Revit; fallback запрещён.");
            return;
        }

        if (probe.ProcessStartUtc is null)
        {
            evaluation.Process = new StartupStage("unknown", "Не удалось подтвердить время старта PID; трекер PID+время старта неприменим.");
            return;
        }

        if (probe.StaleTrackerIgnored)
        {
            evaluation.Process = new StartupStage("error", "PID был использован повторно: время старта не совпадает с сохранённым launch-трекером, чужие ожидания отброшены fail-closed.");
            return;
        }

        evaluation.Process = new StartupStage("ready", "Нужный процесс Revit жив.");
    }

    private static void EvaluateYear(StartupTrackerSnapshot? track, StartupProbe probe, StartupEvaluation evaluation)
    {
        var buildValues = new[] { probe.EndpointYear, probe.BridgeYear, probe.ViewYear }
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .Distinct()
            .ToList();
        evaluation.BuildYear = buildValues.Count == 1 ? buildValues[0] : null;
        var expectedYear = track?.Year;
        var noModelLaunch = track?.Source == "launch_revit" && track.LaunchWithoutModel;
        if (buildValues.Count == 0)
        {
            evaluation.Year = track?.Source == "launch_revit"
                ? new StartupStage("pending", "Год сборки моста пока недоступен: канал ещё не поднялся.")
                : new StartupStage("unknown", "Год сборки моста недоступен.");
            return;
        }

        if (buildValues.Count > 1)
        {
            evaluation.Year = new StartupStage("unknown", "Источники года сборки моста противоречат друг другу.");
            return;
        }

        var buildYear = buildValues[0];
        if (expectedYear is not null && buildYear != expectedYear)
        {
            evaluation.Year = new StartupStage("mismatch", "Ожидался Revit " + expectedYear + ", год сборки моста " + buildYear + ".");
            return;
        }

        if (probe.RuntimeYear is not null)
        {
            evaluation.Year = probe.RuntimeYear == buildYear
                ? new StartupStage("match", "runtimeYear и год сборки моста совпали.")
                : new StartupStage("mismatch", "runtimeYear Revit " + probe.RuntimeYear + " не совпадает с годом сборки моста " + buildYear + ".");
            return;
        }

        if (noModelLaunch)
        {
            if (evaluation.ProcessPathYear is null)
            {
                evaluation.Year = new StartupStage("unknown", "Запуск без модели: active document отсутствует, а год исполняемого файла не прочитан.");
                return;
            }

            evaluation.Year = evaluation.ProcessPathYear == buildYear
                ? new StartupStage("match", "Запуск без модели: год исполняемого файла и года сборки моста совпали; runtimeYear недоступен без активного документа.")
                : new StartupStage("mismatch", "Год Revit.exe " + evaluation.ProcessPathYear + " не совпадает с годом сборки моста " + buildYear + ".");
            return;
        }

        if (!string.IsNullOrWhiteSpace(track?.ExpectedDocumentPath) && !probe.ViewOk)
        {
            evaluation.Year = new StartupStage("pending", "runtimeYear пока недоступен: ожидаемый документ ещё не читается.");
            return;
        }

        evaluation.Year = new StartupStage("unknown", "runtimeYear недоступен; compile-time год не является доказательством реального года Revit.");
    }

    private static void EvaluateChannel(int processId, StartupProbe probe, StartupEvaluation evaluation)
    {
        if (evaluation.Process.Status == "exited")
        {
            evaluation.Channel = new StartupStage("closed", "Процесс завершён, канал недоступен.");
            return;
        }

        if (evaluation.Process.Status != "ready")
        {
            evaluation.Channel = new StartupStage("unknown", "Канал не проверялся: процесс не подтверждён.");
            return;
        }

        if (probe.CatalogError is not null)
        {
            evaluation.Channel = new StartupStage("unknown", "Ошибка чтения каталога каналов: " + probe.CatalogError);
            return;
        }

        if (probe.EndpointCount == 0)
        {
            evaluation.Channel = new StartupStage("pending", "Endpoint канала для PID ещё не объявлен.");
            return;
        }

        if (probe.EndpointCount > 1)
        {
            evaluation.Channel = new StartupStage("error", "Для PID найдено несколько endpoint; единственная копия не гарантирована.");
            return;
        }

        if (probe.BlockingDialogsError is not null)
        {
            evaluation.Channel = new StartupStage("unknown", "Не удалось проверить блокирующие диалоги: " + probe.BlockingDialogsError);
            return;
        }

        if (probe.BlockingDialogs.Length > 0)
        {
            evaluation.Channel = new StartupStage("blocked", "Блокирующий диалог мешает выполнить read-only проверку канала.");
            return;
        }

        if (!probe.CommandsAttempted)
        {
            evaluation.Channel = new StartupStage("pending", "Read-only проверка не отправлялась: " + (probe.CommandsSkippedReason ?? "условия не выполнены") + ".");
            return;
        }

        if (!probe.BridgeOk)
        {
            evaluation.Channel = new StartupStage("pending", "get_bridge_info ещё не подтвердил канал: " + (probe.BridgeError ?? "нет ответа"));
            return;
        }

        if (probe.BridgeProcessId is null)
        {
            evaluation.Channel = new StartupStage("unknown", "get_bridge_info не вернул processId; целевой PID не подтверждён.");
            return;
        }

        if (probe.BridgeProcessId != processId)
        {
            evaluation.Channel = new StartupStage("error", "Канал ответил от PID " + probe.BridgeProcessId + " вместо " + processId + ".");
            return;
        }

        evaluation.Channel = new StartupStage("ready", "Endpoint и read-only ответ get_bridge_info подтверждают нужный PID.");
    }

    private static void EvaluateDocument(
        int processId,
        StartupTrackerSnapshot? track,
        StartupProbe probe,
        StartupEvaluation evaluation)
    {
        if (probe.ViewOk)
        {
            if (probe.ViewProcessId is null)
            {
                evaluation.Document = new StartupStage("unknown", "get_current_view_info не вернул processId; активный документ не отнесён к целевому PID.");
                return;
            }

            if (probe.ViewProcessId != processId)
            {
                evaluation.Document = new StartupStage("mismatch", "Ответ активного документа пришёл от PID " + probe.ViewProcessId + " вместо " + processId + ".");
                return;
            }
        }

        var expectedPath = track?.ExpectedDocumentPath;
        if (!string.IsNullOrWhiteSpace(expectedPath))
        {
            EvaluateExpectedDocument(expectedPath, probe, evaluation);
            return;
        }

        if (track?.Source == "launch_revit" && track.LaunchWithoutModel)
        {
            evaluation.Document = new StartupStage("not_required", "launch_revit был вызван без modelPath; открытие документа не требуется.");
            return;
        }

        if (probe.BlockingDialogs.Length > 0)
        {
            evaluation.Document = new StartupStage("blocked", "Блокирующий диалог мешает подтвердить активный документ.");
            return;
        }

        if (!probe.ViewOk)
        {
            evaluation.Document = new StartupStage("unknown", probe.NoOpenProject
                ? "PID без launch-трекера и без открытого проекта: невозможно отличить штатный запуск без модели, ready не выставляется."
                : "Активный документ не подтверждён: " + (probe.ViewError ?? "get_current_view_info не выполнялся"));
            return;
        }

        if (evaluation.Year.Status != "match")
        {
            evaluation.Document = new StartupStage(evaluation.Year.Status == "mismatch" ? "mismatch" : "unknown", evaluation.Year.Reason);
            return;
        }

        if (!IsFullyQualifiedPath(probe.DocumentPath))
        {
            evaluation.Document = new StartupStage("unknown", "У PID без трекера активный документ не имеет подтверждённого полного пути.");
            return;
        }

        evaluation.Document = new StartupStage("ready", "Активный документ, PID, runtimeYear/buildYear и полный путь подтверждены.");
    }

    private static void EvaluateExpectedDocument(string expectedPath, StartupProbe probe, StartupEvaluation evaluation)
    {
        if (probe.BlockingDialogs.Length > 0)
        {
            evaluation.Document = new StartupStage("blocked", "Блокирующий диалог мешает подтвердить ожидаемый документ.");
            return;
        }

        if (!probe.ViewOk)
        {
            evaluation.Document = new StartupStage("pending", probe.NoOpenProject
                ? "Ожидаемый документ ещё не открыт."
                : "Активный документ пока не прочитан: " + (probe.ViewError ?? "get_current_view_info не выполнялся"));
            return;
        }

        if (evaluation.Year.Status == "mismatch")
        {
            evaluation.Document = new StartupStage("mismatch", evaluation.Year.Reason);
            return;
        }

        if (evaluation.Year.Status != "match")
        {
            evaluation.Document = new StartupStage("unknown", evaluation.Year.Reason);
            return;
        }

        if (string.IsNullOrWhiteSpace(probe.DocumentPath))
        {
            evaluation.Document = new StartupStage("pending", "Активный документ есть, но полный путь ещё пуст; ожидаемый документ не подтверждён.");
            return;
        }

        if (!IsFullyQualifiedPath(probe.DocumentPath))
        {
            evaluation.Document = new StartupStage("unknown", "Активный документ вернул не полный путь '" + probe.DocumentPath + "'.");
            return;
        }

        if (!SameDocumentPath(expectedPath, probe.DocumentPath))
        {
            evaluation.Document = new StartupStage("mismatch", "Ожидался документ '" + expectedPath + "', фактически открыт '" + probe.DocumentPath + "'.");
            return;
        }

        evaluation.Document = new StartupStage("ready", "Полный путь активного документа совпал с ожидаемым.");
    }

    private static void FinishEvaluation(int processId, StartupProbe probe, StartupEvaluation evaluation)
    {
        foreach (var dialog in probe.BlockingDialogs)
        {
            evaluation.Blockers.Add("Блокирующий диалог: " + dialog);
        }

        if (!string.IsNullOrWhiteSpace(probe.ProcessError))
        {
            evaluation.Errors.Add(probe.ProcessError);
        }

        if (!string.IsNullOrWhiteSpace(probe.ProcessPathError))
        {
            evaluation.Errors.Add("Путь процесса: " + probe.ProcessPathError);
        }

        if (!string.IsNullOrWhiteSpace(probe.CatalogError))
        {
            evaluation.Errors.Add("Каталог каналов: " + probe.CatalogError);
        }

        if (!string.IsNullOrWhiteSpace(probe.BlockingDialogsError))
        {
            evaluation.Errors.Add("Проверка диалогов: " + probe.BlockingDialogsError);
        }

        if (!string.IsNullOrWhiteSpace(probe.BridgeError))
        {
            evaluation.Errors.Add("get_bridge_info: " + probe.BridgeError);
        }

        if (!string.IsNullOrWhiteSpace(probe.ViewError) && !probe.NoOpenProject)
        {
            evaluation.Errors.Add("get_current_view_info: " + probe.ViewError);
        }

        var ready = evaluation.Process.Status == "ready" &&
                    evaluation.Channel.Status == "ready" &&
                    evaluation.Year.Status == "match" &&
                    (evaluation.Document.Status == "ready" || evaluation.Document.Status == "not_required") &&
                    probe.BlockingDialogs.Length == 0;
        evaluation.Ready = ready;
        evaluation.State = ready ? "ready" : ChooseState(evaluation);
        evaluation.Reason = ready
            ? "Процесс, канал, год Revit и требования к документу подтверждены для PID " + processId + "."
            : ChooseReason(evaluation);
    }

    private static string ChooseState(StartupEvaluation evaluation)
    {
        var stages = new[]
        {
            evaluation.Process,
            evaluation.Channel,
            evaluation.Document,
            evaluation.Year
        };
        if (evaluation.Process.Status == "exited")
        {
            return "exited";
        }

        if (stages.Any(stage => stage.Status == "mismatch"))
        {
            return "mismatch";
        }

        if (stages.Any(stage => stage.Status == "error"))
        {
            return "error";
        }

        if (stages.Any(stage => stage.Status == "blocked") || evaluation.Blockers.Count > 0)
        {
            return "blocked";
        }

        return stages.Any(stage => stage.Status == "unknown") ? "unknown" : "starting";
    }

    private static string ChooseReason(StartupEvaluation evaluation)
    {
        var stages = new[]
        {
            evaluation.Process,
            evaluation.Channel,
            evaluation.Document,
            evaluation.Year
        };
        var mismatch = stages.FirstOrDefault(stage => stage.Status is "mismatch" or "error");
        if (mismatch is not null)
        {
            return mismatch.Reason;
        }

        if (evaluation.Blockers.Count > 0)
        {
            return string.Join(" ", evaluation.Blockers.Take(3)) + " Закройте диалог или используйте finish_revit_startup для известных стартовых.";
        }

        var unknown = stages.FirstOrDefault(stage => stage.Status == "unknown");
        if (unknown is not null)
        {
            return unknown.Reason;
        }

        var waiting = new[] { evaluation.Channel, evaluation.Document, evaluation.Year }
            .FirstOrDefault(stage => stage.Status is "pending" or "blocked" or "closed");
        if (waiting is not null)
        {
            return waiting.Reason;
        }

        return string.Join(" ", stages
            .Where(stage => !string.IsNullOrWhiteSpace(stage.Reason))
            .Select(stage => stage.Reason)
            .Take(3));
    }

    private static Dictionary<string, object?> StageJson(StartupStage stage)
    {
        return new Dictionary<string, object?>
        {
            ["status"] = stage.Status,
            ["reason"] = stage.Reason
        };
    }

    private static int? YearFromProcessPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        for (var year = 2020; year <= 2027; year++)
        {
            if (path.Contains("Revit " + year + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                path.Contains("Revit " + year + "/", StringComparison.OrdinalIgnoreCase))
            {
                return year;
            }
        }

        return null;
    }

    private static bool IsFullyQualifiedPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            return Path.IsPathFullyQualified(path.Trim());
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SameDocumentPath(string expected, string actual)
    {
        return string.Equals(NormalizeDocumentPath(expected), NormalizeDocumentPath(actual), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDocumentPath(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception)
        {
            return path.Trim();
        }
    }
}

internal sealed class StartupEvaluation
{
    public bool Ready { get; set; }
    public string State { get; set; } = "unknown";
    public string Reason { get; set; } = string.Empty;
    public StartupStage Process { get; set; } = new("unknown", "Процесс не проверен.");
    public StartupStage Channel { get; set; } = new("unknown", "Канал не проверен.");
    public StartupStage Document { get; set; } = new("unknown", "Документ не проверен.");
    public StartupStage Year { get; set; } = new("unknown", "Год не проверен.");
    public int? ActualProcessId { get; set; }
    public int? RuntimeYear { get; set; }
    public int? BuildYear { get; set; }
    public int? ProcessPathYear { get; set; }
    public List<string> Blockers { get; } = new();
    public List<string> Errors { get; } = new();
}

internal sealed record StartupStage(string Status, string Reason);
