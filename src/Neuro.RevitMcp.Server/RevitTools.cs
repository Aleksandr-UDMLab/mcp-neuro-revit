// [ai-assisted]
using System.Diagnostics;
using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Команды проверки модели. Имена совпадают с прежним набором, координаты в миллиметрах.
/// </summary>
[McpServerToolType]
public sealed class RevitTools
{
    private readonly RevitGateway _gateway;

    /// <summary>
    /// Создаёт набор команд поверх локального канала.
    /// </summary>
    public RevitTools(RevitGateway gateway)
    {
        _gateway = gateway;
    }

    private static Process? FindRevitProcess(int? revitYear, int? processId, out string? error)
    {
        error = null;
        var processes = Process.GetProcessesByName("Revit");
        if (processId is not null)
        {
            var exact = processes.FirstOrDefault(candidate => candidate.Id == processId.Value);
            foreach (var extra in processes.Where(candidate => candidate.Id != processId.Value))
            {
                extra.Dispose();
            }

            if (exact is null)
            {
                error = "Процесс Revit " + processId + " не найден.";
            }

            return exact;
        }

        var matches = processes.Where(candidate =>
        {
            if (revitYear is null)
            {
                return true;
            }

            try
            {
                var path = candidate.MainModule?.FileName;
                return path is not null && path.Contains("Revit " + revitYear + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }).ToList();
        foreach (var extra in processes.Except(matches))
        {
            extra.Dispose();
        }

        if (matches.Count == 1)
        {
            return matches[0];
        }

        foreach (var extra in matches)
        {
            extra.Dispose();
        }

        error = matches.Count == 0
            ? "Запущенный Revit не найден."
            : "Найдено несколько Revit. Укажи processId.";
        return null;
    }

    /// <summary>
    /// Возвращает открытые копии Revit, у которых канал уже поднят.
    /// </summary>
    [McpServerTool(Name = "list_revit_instances")]
    [Description("Lists running Revit instances with an open channel: year, process id, and port. isDefault is the instance selected when no explicit processId/revitYear is given (remembered after the first successful command). It does not need to be called before every command: if there is only one instance or a default is already selected, commands route to it automatically.")]
    public string ListRevitInstances()
    {
        var endpoints = RevitCatalog.Alive();
        return JsonSerializer.Serialize(endpoints.Select(endpoint => new
        {
            endpoint.Year,
            endpoint.ProcessId,
            endpoint.Port,
            isDefault = endpoint.ProcessId == RevitGateway.StickyProcessId ||
                        endpoints.Count == 1 && RevitGateway.StickyProcessId == 0
        }));
    }

    /// <summary>
    /// Запускает Revit выбранного года, открывает modelPath и фоново дожимает стартовые диалоги.
    /// </summary>
    [McpServerTool(Name = "launch_revit")]
    [Description("Launches Revit 2020–2027 in the mode saved during installation and opens modelPath. Does not ask for the mode again. Use set_revit_launch_mode to change it. Does not close the license window by itself. forceNewInstance allows a separate instance next to an already running one. With autoCloseStartupDialogs, automatic closing runs for up to startupTimeoutSeconds seconds only in the launched PID and only within the existing allowlist, including a correctly recognized missing-links dialog. Use get_startup_status/wait_until_ready with the returned PID for status and readiness.")]
    public string LaunchRevit(
        [Description("Revit year: 2020–2027.")] int year,
        [Description("Full path to the .rvt file. Empty — no file.")] string? modelPath = null,
        [Description("true — launch a separate instance even if this Revit year is already running.")] bool forceNewInstance = false,
        [Description("true — click 'Всегда загружать' in the background in the launched PID. 'Игнорировать и продолжить открытие проекта' is clicked only when both the missing-links dialog and the button are recognized. The Viewer warning is closed only when Viewer mode is saved.")] bool autoCloseStartupDialogs = true,
        [Description("Seconds for background startup-dialog dismissal: 1–900, default 120.")] int startupTimeoutSeconds = 120)
    {
        return RevitLauncher.Launch(year, modelPath, forceNewInstance, autoCloseStartupDialogs, LaunchModeStore.ReadViewer(), startupTimeoutSeconds);
    }

    /// <summary>
    /// Возвращает режим, который launch_revit использует для следующего старта.
    /// </summary>
    [McpServerTool(Name = "get_revit_launch_mode")]
    [Description("Saved Revit launch mode. viewer true — Viewer mode, false — full Revit. The choice is made once during installation.")]
    public string GetRevitLaunchMode()
    {
        return JsonSerializer.Serialize(new
        {
            viewer = LaunchModeStore.ReadViewer()
        });
    }

    /// <summary>
    /// Меняет сохранённый режим следующих запусков Revit.
    /// </summary>
    [McpServerTool(Name = "set_revit_launch_mode")]
    [Description("Changes the saved mode for subsequent launch_revit calls. viewer true — Viewer mode, false — full Revit. Does not restart an already open Revit and does not ask again.")]
    public string SetRevitLaunchMode(
        [Description("true — Viewer, false — full Revit.")] bool viewer)
    {
        LaunchModeStore.Write(viewer);
        return viewer
            ? "Следующий launch_revit запустит Revit Viewer."
            : "Следующий launch_revit запустит полный Revit.";
    }

    /// <summary>
    /// Дожимает стартовые диалоги уже запущенного Revit.
    /// </summary>
    [McpServerTool(Name = "finish_revit_startup")]
    [Description("In the background, for up to startupTimeoutSeconds seconds, closes add-in trust dialogs, the Viewer warning, and a correctly recognized 'Необработанные ссылки' dialog in an already running Revit; the allowlist is not expanded. Pass an explicit processId when the target must be guaranteed. Does not open a model and does not close Revit.")]
    public string FinishRevitStartup(
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Revit process id. Pass it explicitly when a guaranteed PID is required; when set, the year is not needed.")] int? processId = null,
        [Description("Seconds for background startup-dialog dismissal: 1–900, default 120.")] int startupTimeoutSeconds = 120)
    {
        if (startupTimeoutSeconds is < 1 or > 900)
        {
            return "startupTimeoutSeconds должен быть в диапазоне 1–900.";
        }

        var process = FindRevitProcess(revitYear, processId, out var error);
        if (process is null)
        {
            return error ?? "Revit не найден.";
        }

        using (process)
        {
            StartupDialogCloser.Begin(process.Id, TimeSpan.FromSeconds(startupTimeoutSeconds));
            return "Автозакрытие стартовых диалогов запущено для процесса " + process.Id +
                   " на " + startupTimeoutSeconds + " с.";
        }
    }

    /// <summary>
    /// Включает или выключает запрет записи.
    /// </summary>
    [McpServerTool(Name = "set_read_only")]
    [Description("Read-only mode for the selected Revit instance. Deletion and code execution are rejected in this mode.")]
    public Task<JsonElement> SetReadOnly(
        [Description("true — forbid writes.")] bool enabled,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return _gateway.CallAsync("set_read_only", new Dictionary<string, object?>
        {
            ["enabled"] = enabled
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Возвращает версию и возможности плагина в выбранном Revit.
    /// </summary>
    [McpServerTool(Name = "get_bridge_info")]
    [Description("Add-in version, Revit year, and channel capability list. Useful for checking that the server and add-in have the same version.")]
    public Task<JsonElement> GetBridgeInfo(
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("get_bridge_info", new Dictionary<string, object?>(), revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Проверяет перед действиями, что явно выбранный процесс Revit соответствует году и документу.
    /// </summary>
    [McpServerTool(Name = "inspect_revit_context")]
    [Description("Read-only preflight context check before actions. Requires an explicit processId, expected Revit year, and full document path; compares the Revit runtimeYear, bridge build year, and path through existing read commands. status=match only when one PID is guaranteed and both runtimeYear and the full path match; otherwise mismatch or unknown with reason. An old bridge without runtimeYear returns unknown. Does not change default/sticky process, document pin, or read-only, and does not use send_code_to_revit.")]
    public async Task<JsonElement> InspectRevitContext(
        [Description("Required Revit process id. Routing is only to this PID.")] int processId,
        [Description("Expected Revit year: 2020–2027.")] int expectedYear,
        [Description("Expected full path to the Revit document.")] string expectedDocumentPath,
        CancellationToken cancellationToken = default)
    {
        if (processId <= 0)
        {
            return Error("processId обязателен и должен быть положительным номером процесса Revit.");
        }

        if (expectedYear is < 2020 or > 2027)
        {
            return Error("expectedYear обязателен и должен быть в диапазоне 2020–2027.");
        }

        if (string.IsNullOrWhiteSpace(expectedDocumentPath) || !IsFullyQualifiedPath(expectedDocumentPath))
        {
            return Error("expectedDocumentPath обязателен и должен быть полным путём к документу Revit.");
        }

        List<Neuro.RevitMcp.Wire.RevitEndpoint> endpoints;
        string? catalogError = null;
        try
        {
            endpoints = RevitCatalog.Alive()
                .Where(endpoint => endpoint.ProcessId == processId)
                .ToList();
        }
        catch (Exception exception)
        {
            endpoints = new List<Neuro.RevitMcp.Wire.RevitEndpoint>();
            catalogError = "Ошибка чтения каталога каналов Revit: " + exception.GetType().Name + ": " + exception.Message;
        }

        var endpoint = endpoints.Count == 1 ? endpoints[0] : null;
        string? endpointError = catalogError;
        if (endpointError is null)
        {
            endpointError = endpoints.Count switch
            {
                1 => null,
                0 => "Для PID " + processId + " нет живого endpoint Revit в каталоге каналов.",
                _ => "Для PID " + processId + " найдено несколько endpoint Revit; единственный процесс не гарантирован."
            };
        }

        JsonElement bridge = default;
        JsonElement view = default;
        JsonElement bridgeResult = default;
        JsonElement viewResult = default;
        string? bridgeError = endpointError;
        string? viewError = endpointError;
        if (endpoint is not null)
        {
            bridge = await _gateway.CallReadOnlyAsync(
                "get_bridge_info",
                new Dictionary<string, object?>(),
                year: null,
                processId: processId,
                cancellationToken: cancellationToken);
            view = await _gateway.CallReadOnlyAsync(
                "get_current_view_info",
                new Dictionary<string, object?>(),
                year: null,
                processId: processId,
                cancellationToken: cancellationToken);
            TryReadCommandResult(bridge, "get_bridge_info", out bridgeResult, out bridgeError);
            TryReadCommandResult(view, "get_current_view_info", out viewResult, out viewError);
        }

        var bridgeProcessId = ReadInt32(bridgeResult, "processId");
        var viewProcessId = ReadInt32(viewResult, "processId");
        var processValues = new[] { bridgeProcessId, viewProcessId }
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .Distinct()
            .ToList();
        var respondedWrongPid = processValues.Any(value => value != processId);
        string processStatus;
        string? processReason;
        if (respondedWrongPid)
        {
            processStatus = "mismatch";
            processReason = "Ответ канала пришёл не от запрошенного PID " + processId + ".";
        }
        else if (endpointError is not null)
        {
            processStatus = "unknown";
            processReason = endpointError;
        }
        else if (bridgeError is not null || viewError is not null)
        {
            processStatus = "unknown";
            processReason = "Не удалось подтвердить PID обеими командами чтения: " +
                            (bridgeError ?? viewError ?? "неизвестная ошибка канала.");
        }
        else if (bridgeProcessId != processId || viewProcessId != processId)
        {
            processStatus = "unknown";
            processReason = "В ответах чтения нет processId, равного запрошенному; единственный PID не гарантирован.";
        }
        else
        {
            processStatus = "match";
            processReason = null;
        }

        var endpointYear = endpoint?.Year;
        var bridgeYear = ReadInt32(bridgeResult, "revitYear", "year");
        var viewYear = ReadInt32(viewResult, "year", "revitYear");
        var runtimeYear = ReadInt32(viewResult, "runtimeYear");
        var buildYearValues = new[] { endpointYear, bridgeYear, viewYear }
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .Distinct()
            .ToList();
        string yearStatus;
        string? yearReason;
        int? actualYear = runtimeYear;
        int? buildYear = null;
        if (runtimeYear is null)
        {
            yearStatus = "unknown";
            yearReason = "Мост не вернул runtimeYear из application.Application.VersionNumber; старый мост не может подтвердить реальный год Revit.";
        }
        else if (buildYearValues.Count == 0)
        {
            yearStatus = "unknown";
            yearReason = "Не удалось определить compile-time год сборки моста для сверки с runtimeYear.";
        }
        else if (buildYearValues.Count > 1)
        {
            yearStatus = "unknown";
            yearReason = "Источники compile-time года противоречат друг другу: endpoint=" + EndpointYearText(endpointYear) +
                         ", bridge=" + EndpointYearText(bridgeYear) + ", view=" + EndpointYearText(viewYear) + ".";
        }
        else
        {
            buildYear = buildYearValues[0];
            if (runtimeYear != buildYear)
            {
                yearStatus = "mismatch";
                yearReason = "runtimeYear Revit " + runtimeYear + " не совпадает с годом сборки моста " + buildYear + ".";
            }
            else if (runtimeYear != expectedYear)
            {
                yearStatus = "mismatch";
                yearReason = "Ожидался Revit " + expectedYear + ", фактический runtimeYear Revit " + runtimeYear + ".";
            }
            else
            {
                yearStatus = "match";
                yearReason = null;
            }
        }

        var actualDocumentPath = ReadDocumentPath(view, viewResult);
        var actualDocumentTitle = ReadString(viewResult, "documentTitle") ?? ReadDocumentString(view, "title");
        string pathStatus;
        string? pathReason;
        if (string.IsNullOrWhiteSpace(actualDocumentPath))
        {
            pathStatus = "unknown";
            pathReason = "Существующие read-only команды не вернули полный путь документа; match по документу невозможен.";
        }
        else if (!IsFullyQualifiedPath(actualDocumentPath))
        {
            pathStatus = "unknown";
            pathReason = "Команда чтения вернула путь документа не в полной форме: " + actualDocumentPath + ".";
        }
        else if (SameDocumentPath(expectedDocumentPath, actualDocumentPath))
        {
            pathStatus = "match";
            pathReason = null;
        }
        else
        {
            pathStatus = "mismatch";
            pathReason = "Ожидался документ '" + expectedDocumentPath + "', фактически открыт '" + actualDocumentPath + "'.";
        }

        var mismatchReasons = new List<string>();
        var unknownReasons = new List<string>();
        CollectCheckReason(processStatus, processReason, mismatchReasons, unknownReasons);
        CollectCheckReason(yearStatus, yearReason, mismatchReasons, unknownReasons);
        CollectCheckReason(pathStatus, pathReason, mismatchReasons, unknownReasons);
        var status = mismatchReasons.Count > 0
            ? "mismatch"
            : processStatus == "match" && yearStatus == "match" && pathStatus == "match"
                ? "match"
                : "unknown";
        var reason = status == "match"
            ? "PID, год Revit и полный путь документа совпали."
            : string.Join(" ", mismatchReasons.Concat(unknownReasons));

        return ToJsonElement(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["status"] = status,
            ["reason"] = reason,
            ["processId"] = processId,
            ["expected"] = new Dictionary<string, object?>
            {
                ["revitYear"] = expectedYear,
                ["documentPath"] = expectedDocumentPath
            },
            ["actual"] = new Dictionary<string, object?>
            {
                ["processId"] = processValues.Count == 1 ? (int?)processValues[0] : null,
                ["revitYear"] = actualYear,
                ["runtimeYear"] = runtimeYear,
                ["buildYear"] = buildYear,
                ["documentPath"] = actualDocumentPath,
                ["documentTitle"] = actualDocumentTitle,
                ["endpointYear"] = endpointYear,
                ["bridgeYear"] = bridgeYear,
                ["viewYear"] = viewYear,
                ["bridgeProcessId"] = bridgeProcessId,
                ["viewProcessId"] = viewProcessId
            },
            ["checks"] = new Dictionary<string, object?>
            {
                ["process"] = CheckResult(processStatus, processReason),
                ["year"] = CheckResult(yearStatus, yearReason),
                ["path"] = CheckResult(pathStatus, pathReason)
            },
            ["serverVersion"] = typeof(RevitTools).Assembly.GetName().Version?.ToString() ?? "unknown",
            ["bridgeVersion"] = ReadString(bridgeResult, "addinVersion", "bridgeVersion", "version"),
            ["catalogError"] = catalogError,
            ["readOnly"] = true,
            ["usedCommands"] = new[] { "get_bridge_info", "get_current_view_info" }
        });
    }

    /// <summary>
    /// Возвращает активный вид.
    /// </summary>
    [McpServerTool(Name = "get_current_view_info")]
    [Description("Active view: name, type, scale, and document title. Coordinates are in millimeters.")]
    public Task<JsonElement> GetCurrentViewInfo(
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("get_current_view_info", new Dictionary<string, object?>(), revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Массово записывает параметры. По умолчанию выполняет только проверку без записи.
    /// </summary>
    [McpServerTool(Name = "batch_set_parameters")]
    [Description("Batch parameter writing. Two-step protocol: 1) call with dryRun=true (default) — validation without changing the model; inspect errorCount and per-row messages; 2) if there are no errors, call again with dryRun=false to write to the model. Pass either updates or CSV with columns elementId,parameter,value[,target][,useValueString]. Values are written through SetValueString by default.")]
    public Task<JsonElement> BatchSetParameters(
        [Description("Rows: elementId, parameter, value, optional target=instance/type and useValueString.")] BatchParameterUpdate[]? updates = null,
        [Description("CSV with headers elementId,parameter,value.")] string? csv = null,
        [Description("true — validate only; false — write to the model.")] bool dryRun = true,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("batch_set_parameters", new Dictionary<string, object?>
        {
            ["updates"] = updates,
            ["csv"] = csv,
            ["dryRun"] = dryRun
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Массово создаёт листы. По умолчанию выполняет только проверку без записи.
    /// </summary>
    [McpServerTool(Name = "batch_create_sheets")]
    [Description("Batch sheet creation. Two-step protocol: 1) call with dryRun=true (default) — validation without changing the model; 2) if the response has no errors, call again with dryRun=false. Pass either sheets or CSV with columns sheetNumber,sheetName,titleBlock. An empty titleBlock creates a sheet without a title block.")]
    public Task<JsonElement> BatchCreateSheets(
        [Description("Rows: sheetNumber, sheetName, titleBlock.")] BatchSheetInput[]? sheets = null,
        [Description("CSV with headers sheetNumber,sheetName,titleBlock.")] string? csv = null,
        [Description("true — validate only; false — create sheets.")] bool dryRun = true,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("batch_create_sheets", new Dictionary<string, object?>
        {
            ["sheets"] = sheets,
            ["csv"] = csv,
            ["dryRun"] = dryRun
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Возвращает окна текущего процесса Revit.
    /// </summary>
    [McpServerTool(Name = "ui_list_windows")]
    [Description("Lists windows of the current Revit process through UI Automation. The response contains handle, title, controlType, and bounds.")]
    public Task<JsonElement> UiListWindows(
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("ui_list_windows", new Dictionary<string, object?>(), revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Возвращает дерево контролов окна.
    /// </summary>
    [McpServerTool(Name = "ui_get_tree")]
    [Description("UI Automation tree for a window. WARNING: the response is huge (tens of thousands of characters) — use only as a last resort when ui_find is insufficient. The normal path is ui_find by automationId. The window is selected by windowTitle or windowHandle from ui_list_windows. Elements receive handles for subsequent UI commands; a handle expires after each new tree snapshot — use it immediately.")]
    public Task<JsonElement> UiGetTree(
        [Description("Window title substring.")] string? windowTitle = null,
        [Description("Window handle from ui_list_windows.")] string? windowHandle = null,
        [Description("Tree depth, default 5.")] int maxDepth = 5,
        [Description("Maximum nodes, default 500.")] int maxNodes = 500,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("ui_get_tree", new Dictionary<string, object?>
        {
            ["windowTitle"] = windowTitle,
            ["windowHandle"] = windowHandle,
            ["maxDepth"] = maxDepth,
            ["maxNodes"] = maxNodes
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Возвращает компактную плоскую карту интерактивных контролов окна или поддерева.
    /// </summary>
    [McpServerTool(Name = "ui_map")]
    [Description("Compact flat UI map for fast reconnaissance before ui_batch. Unlike ui_get_tree, returns a list of interactive controls rather than a nested tree: handle, automationId, name, controlType, value/toggle/selection state, depth, and path. Use windowTitle for a window or automationId/handle for a subtree. interactiveOnly=true removes containers; includeText=true adds text labels; controlTypes is a comma-separated filter, for example 'Button,CheckBox,ComboBox'. compact=true removes bounds/patterns/className and shortens path — normally keep it enabled to save tokens. This is the primary window reconnaissance tool: one call instead of reading a huge tree.")]
    public Task<JsonElement> UiMap(
        [Description("Window title substring.")] string? windowTitle = null,
        [Description("Window or control handle from ui_list_windows/ui_get_tree.")] string? handle = null,
        [Description("AutomationId of the root control when only a subtree map is needed.")] string? automationId = null,
        [Description("Name of the root control when only a subtree map is needed.")] string? name = null,
        [Description("Type of the root control when only a subtree map is needed.")] string? controlType = null,
        [Description("Traversal depth, default 7, maximum 12.")] int maxDepth = 7,
        [Description("Maximum visited nodes, default 300, maximum 3000.")] int maxNodes = 300,
        [Description("Maximum rows in the response, default 100. If truncated=true, request the next portion through skip.")] int maxItems = 100,
        [Description("Number of rows to skip from the start of the list, for paging through large windows.")] int skip = 0,
        [Description("true — return interactive/addressable controls; false — include containers too.")] bool interactiveOnly = true,
        [Description("true — include ControlType.Text without AutomationId.")] bool includeText = false,
        [Description("true — compact rows without bounds/patterns/className.")] bool compact = true,
        [Description("Optional comma-separated control type filter: Button,CheckBox,ComboBox,Edit,TreeItem.")] string? controlTypes = null,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("ui_map", new Dictionary<string, object?>
        {
            ["windowTitle"] = windowTitle,
            ["handle"] = handle,
            ["automationId"] = automationId,
            ["name"] = name,
            ["controlType"] = controlType,
            ["maxDepth"] = maxDepth,
            ["maxNodes"] = maxNodes,
            ["maxItems"] = maxItems,
            ["skip"] = skip,
            ["interactiveOnly"] = interactiveOnly,
            ["includeText"] = includeText,
            ["compact"] = compact,
            ["controlTypes"] = controlTypes
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Возвращает состояние одного контрола.
    /// </summary>
    [McpServerTool(Name = "ui_get_state")]
    [Description("Control state by handle from ui_get_tree: name, AutomationId, type, availability, value, and toggle/selection/scroll state.")]
    public Task<JsonElement> UiGetState(
        [Description("Element handle from ui_get_tree.")] string handle,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("ui_get_state", new Dictionary<string, object?>
        {
            ["handle"] = handle
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Нажимает контрол через InvokePattern или координатный fallback.
    /// </summary>
    [McpServerTool(Name = "ui_click")]
    [Description("Click a button or another control by handle. Rejected in read-only mode because a click can change the model.")]
    public Task<JsonElement> UiClick(
        [Description("Element handle from ui_get_tree.")] string handle,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiAction("ui_click", handle, null, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Переключает чекбокс или radio button.
    /// </summary>
    [McpServerTool(Name = "ui_toggle")]
    [Description("Toggle a CheckBox/RadioButton by handle through TogglePattern. Rejected in read-only mode.")]
    public Task<JsonElement> UiToggle(
        [Description("Element handle from ui_get_tree.")] string handle,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiAction("ui_toggle", handle, null, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Выбирает элемент списка или ComboBox.
    /// </summary>
    [McpServerTool(Name = "ui_select")]
    [Description("Select a list/ComboBox item by container handle. Pass the ComboBox handle and itemName — MCP expands the list, waits for items, and selects a visible ListItem with SelectionItemPattern. Do not select by the handle of the text element inside a ComboBox — it does not support selection.")]
    public Task<JsonElement> UiSelect(
        [Description("Handle of a ComboBox/ListBox or list item.")] string handle,
        [Description("Name of the item to select.")] string? itemName = null,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiAction("ui_select", handle, new Dictionary<string, object?>
        {
            ["itemName"] = itemName
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Записывает текст или значение в контрол.
    /// </summary>
    [McpServerTool(Name = "ui_set_value")]
    [Description("Set the value of a TextBox or another control through ValuePattern. For ComboBox, use ui_select.")]
    public Task<JsonElement> UiSetValue(
        [Description("Element handle from ui_get_tree.")] string handle,
        [Description("New value.")] string value,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiAction("ui_set_value", handle, new Dictionary<string, object?>
        {
            ["value"] = value
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Прокручивает контрол.
    /// </summary>
    [McpServerTool(Name = "ui_scroll")]
    [Description("Scroll a control through ScrollPattern. direction: up/down/left/right; amount: small/large/page.")]
    public Task<JsonElement> UiScroll(
        [Description("Element handle from ui_get_tree.")] string handle,
        [Description("up, down, left, or right.")] string direction = "down",
        [Description("small, large, or page.")] string amount = "small",
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiAction("ui_scroll", handle, new Dictionary<string, object?>
        {
            ["direction"] = direction,
            ["amount"] = amount
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Подводит элемент в видимую область.
    /// </summary>
    [McpServerTool(Name = "ui_bring_into_view")]
    [Description("Bring an element into the visible area through ScrollItemPattern or focus.")]
    public Task<JsonElement> UiBringIntoView(
        [Description("Element handle from ui_get_tree.")] string handle,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiAction("ui_bring_into_view", handle, null, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Ищет элемент по AutomationId, имени и типу.
    /// </summary>
    [McpServerTool(Name = "ui_find")]
    [Description("Find a control by automationId/name/controlType. The fastest and most reliable key is automationId (plugin controls have it in XAML). If windowTitle is not set, search runs across the windows of the current Revit instance. Returns a handle; the handle is valid only until the next snapshot — use it immediately in ui_click/ui_toggle/ui_select.")]
    public Task<JsonElement> UiFind(
        [Description("Control AutomationId.")] string? automationId = null,
        [Description("Control name or name substring.")] string? name = null,
        [Description("Button, CheckBox, ComboBox, DataGrid, TextBox, and similar control types.")] string? controlType = null,
        [Description("Window title substring.")] string? windowTitle = null,
        [Description("true — the name must match exactly.")] bool exact = false,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiFindCall(automationId, name, controlType, windowTitle, exact, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Выполняет пакет UI-действий за одно обращение к MCP.
    /// </summary>
    [McpServerTool(Name = "ui_batch")]
    [Description("UI Automation batch in ONE MCP call — the primary fast way to test interfaces. Steps run sequentially, but the Revit UI gets time to refresh between them; wait/delay do not block Revit, unlike scripts inside the UI thread. Each step: action + selector automationId/name/controlType/windowTitle or handle. Actions: find, state, click, toggle, select, setValue, scroll, bringIntoView, wait, delay, screenshot. Example steps: [{action:'click',automationId:'Open'},{action:'select',automationId:'Template',itemName:'Columns'},{action:'setValue',automationId:'Note',value:'text'},{action:'state',automationId:'Save'}]. find/state/storeAs saves a handle; the next step can use handle:'@name' or useLastHandle=true. automationId selectors are usually faster and more reliable than handles. stopOnError=true stops the batch on the first error; the response contains the result and durationMs of each step.")]
    public async Task<JsonElement> UiBatch(
        [Description("Array of steps. action is required; then a selector or handle and action parameters.")] UiBatchStep[] steps,
        [Description("true — stop on the first error; false — execute all steps and collect errors row by row.")] bool stopOnError = true,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        if (steps is null || steps.Length == 0)
        {
            return Error("Нужен непустой массив steps.");
        }

        var namedHandles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<Dictionary<string, object?>>();
        var batchWatch = System.Diagnostics.Stopwatch.StartNew();
        var executed = 0;
        var succeeded = 0;
        var failed = 0;

        foreach (var step in steps)
        {
            var index = executed;
            var action = step.Action ?? string.Empty;
            object? resultValue = null;
            string? error = null;
            var stepWatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                action = NormalizeUiBatchAction(action);
                var handle = ResolveUiBatchHandle(step, namedHandles);
                if (string.Equals(action, "delay", StringComparison.Ordinal))
                {
                    var milliseconds = Math.Max(1, Math.Min(step.Milliseconds ?? step.TimeoutMilliseconds ?? 100, 5000));
                    await Task.Delay(milliseconds, cancellationToken);
                    resultValue = new Dictionary<string, object?>
                    {
                        ["action"] = "delay",
                        ["milliseconds"] = milliseconds
                    };
                }
                else if (string.Equals(action, "wait", StringComparison.Ordinal))
                {
                    var wait = await WaitForUiBatchElement(step, revitYear, processId, cancellationToken);
                    if (!TryReadCallResult(wait, out resultValue, out error))
                    {
                        error ??= "wait не выполнен.";
                    }
                    else if (!UiBatchResultFound(resultValue))
                    {
                        error = "Элемент не появился за отведённое время.";
                    }
                }
                else
                {
                    var tool = UiBatchToolName(action);
                    var arguments = BuildUiBatchArguments(step, handle);
                    var response = await Call(tool, arguments, revitYear, processId, cancellationToken);
                    if (!TryReadCallResult(response, out resultValue, out error))
                    {
                        error ??= tool + " не выполнен.";
                    }
                }

                if (error is null)
                {
                    succeeded++;
                    var resultHandle = ExtractUiBatchElementHandle(resultValue);
                    if (!string.IsNullOrWhiteSpace(resultHandle))
                    {
                        namedHandles["last"] = resultHandle;
                        if (!string.IsNullOrWhiteSpace(step.StoreAs))
                        {
                            namedHandles[step.StoreAs] = resultHandle;
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                error = exception.Message;
            }
            finally
            {
                stepWatch.Stop();
            }

            if (error is not null)
            {
                failed++;
            }

            var row = new Dictionary<string, object?>
            {
                ["index"] = index,
                ["action"] = action,
                ["ok"] = error is null,
                ["durationMs"] = stepWatch.Elapsed.TotalMilliseconds
            };
            if (error is null)
            {
                row["result"] = resultValue;
            }
            else
            {
                row["error"] = error;
            }

            rows.Add(row);
            executed++;
            if (error is not null && stopOnError)
            {
                break;
            }
        }

        batchWatch.Stop();
        return ToJsonElement(new Dictionary<string, object?>
        {
            ["executedSteps"] = executed,
            ["succeededSteps"] = succeeded,
            ["failedSteps"] = failed,
            ["stoppedOnError"] = failed > 0 && stopOnError,
            ["durationMs"] = batchWatch.Elapsed.TotalMilliseconds,
            ["results"] = rows
        });
    }

    /// <summary>
    /// Ждёт появления элемента короткими отдельными вызовами Revit.
    /// </summary>
    [McpServerTool(Name = "ui_wait_for")]
    [Description("Wait for a control by automationId/name/controlType until timeoutMilliseconds. Waiting is performed as separate short calls so the Revit UI is not blocked.")]
    public async Task<JsonElement> UiWaitFor(
        [Description("Control AutomationId.")] string? automationId = null,
        [Description("Control name or name substring.")] string? name = null,
        [Description("Button, CheckBox, ComboBox, DataGrid, TextBox, and similar control types.")] string? controlType = null,
        [Description("Window title substring.")] string? windowTitle = null,
        [Description("Timeout in milliseconds, default 5000, maximum 30000.")] int timeoutMilliseconds = 5000,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        var timeout = TimeSpan.FromMilliseconds(Math.Min(Math.Max(timeoutMilliseconds, 100), 30000));
        var started = DateTime.UtcNow;
        JsonElement last = default;
        while (DateTime.UtcNow - started < timeout)
        {
            last = await UiFindCall(automationId, name, controlType, windowTitle, exact: false, revitYear, processId, cancellationToken);
            if (IsFound(last))
            {
                return last;
            }

            await Task.Delay(150, cancellationToken);
        }

        return last.ValueKind == JsonValueKind.Undefined
            ? await UiFindCall(automationId, name, controlType, windowTitle, exact: false, revitYear, processId, cancellationToken)
            : last;
    }

    /// <summary>
    /// Делает PNG-снимок области контрола или окна.
    /// </summary>
    [McpServerTool(Name = "ui_screenshot")]
    [Description("PNG screenshot of the Revit interface: a control by handle, a window by windowTitle, the main window with target=revit, the whole screen with target=screen, or a rectangle x/y/width/height. If filePath is empty, the file is created in %TEMP%\\NeuroRevitMcp\\screenshots; the path is returned in the response.")]
    public Task<JsonElement> UiScreenshot(
        [Description("Element handle from ui_get_tree or window handle from ui_list_windows. Optional for target=revit/screen.")] string? handle = null,
        [Description("Full PNG path. Empty — temporary file.")] string? filePath = null,
        [Description("Target: element, window, revit, screen. Empty — main Revit window.")] string? target = null,
        [Description("Window title when capturing a window without a handle.")] string? windowTitle = null,
        [Description("X coordinate of the screen area; required together with y,width,height.")] double? x = null,
        [Description("Y coordinate of the screen area.")] double? y = null,
        [Description("Width of the screen area.")] double? width = null,
        [Description("Height of the screen area.")] double? height = null,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiAction("ui_screenshot", handle, new Dictionary<string, object?>
        {
            ["filePath"] = filePath,
            ["target"] = target,
            ["windowTitle"] = windowTitle,
            ["x"] = x,
            ["y"] = y,
            ["width"] = width,
            ["height"] = height
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Экспортирует активный или указанный вид/лист в PNG через Revit API.
    /// </summary>
    [McpServerTool(Name = "export_view_image")]
    [Description("PNG export of the active or specified view/sheet through the Revit API, independent of what is visible on the monitor. Does not work in Revit Viewer: Viewer forbids project data export. viewId is optional: empty — active view. Empty filePath — file in a temporary folder, with the path returned in the response.")]
    public async Task<JsonElement> ExportViewImage(
        [Description("View/sheet id or exact view name. Empty — active view.")] string? viewId = null,
        [Description("Full PNG path. Empty — temporary file.")] string? filePath = null,
        [Description("Size of the long side in pixels, default 1600.")] int? pixelSize = null,
        [Description("false — do not replace an existing file.")] bool overwrite = true,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        if (await IsViewerModeActive(revitYear, processId, cancellationToken))
        {
            return Error("Revit запущен в режиме Viewer: экспорт вида запрещён. Используйте ui_screenshot или полноценный Revit с лицензией.");
        }

        return await Call("export_view_image", new Dictionary<string, object?>
        {
            ["viewId"] = viewId,
            ["filePath"] = filePath,
            ["pixelSize"] = pixelSize,
            ["overwrite"] = overwrite
        }, revitYear, processId, cancellationToken);
    }

    private async Task<bool> IsViewerModeActive(
        int? revitYear,
        int? processId,
        CancellationToken cancellationToken)
    {
        var bridge = await Call("get_bridge_info", new Dictionary<string, object?>(), revitYear, processId, cancellationToken);
        if (bridge.ValueKind == JsonValueKind.Object &&
            bridge.TryGetProperty("ok", out var bridgeOk) &&
            bridgeOk.ValueKind == JsonValueKind.True &&
            bridge.TryGetProperty("result", out var bridgeResult) &&
            bridgeResult.ValueKind == JsonValueKind.Object &&
            bridgeResult.TryGetProperty("isViewerMode", out var viewerMode))
        {
            return viewerMode.ValueKind == JsonValueKind.True;
        }

        var probe = await Call("send_code_to_revit", new Dictionary<string, object?>
        {
            ["code"] = "return uiApplication.IsViewerModeActive;"
        }, revitYear, processId, cancellationToken);
        return probe.ValueKind == JsonValueKind.Object &&
               probe.TryGetProperty("ok", out var probeOk) &&
               probeOk.ValueKind == JsonValueKind.True &&
               probe.TryGetProperty("result", out var probeResult) &&
               probeResult.ValueKind == JsonValueKind.Object &&
               probeResult.TryGetProperty("value", out var value) &&
               value.ValueKind == JsonValueKind.True;
    }

    /// <summary>
    /// Закрывает выбранный Revit. По умолчанию без сохранения: диалог «Сохранить изменения?» дожимается ответом «Нет».
    /// </summary>
    [McpServerTool(Name = "close_revit")]
    [Description("Closes the selected Revit instance. By default WITHOUT saving: the «Сохранить изменения?» dialog is dismissed with «Нет». saveChanges=true — save before closing. If the channel is still alive, the response includes a warning about unsaved changes. To check changes in advance, use send_code_to_revit with document.IsModified.")]
    public async Task<string> CloseRevit(
        [Description("true — save the file before closing. Default false — close without saving.")] bool saveChanges = false,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        var process = FindRevitProcess(revitYear, processId, out var error);
        if (process is null)
        {
            return error ?? "Revit не найден.";
        }

        using (process)
        {
            var modified = false;
            try
            {
                var probe = await _gateway.CallAsync("send_code_to_revit", new Dictionary<string, object?>
                {
                    ["code"] = "return document != null && document.IsModified;"
                }, revitYear, process.Id, cancellationToken);
                modified = probe.ValueKind == JsonValueKind.Object &&
                           probe.TryGetProperty("result", out var result) &&
                           result.ValueKind == JsonValueKind.Object &&
                           result.TryGetProperty("value", out var value) &&
                           value.ValueKind == JsonValueKind.True;
            }
            catch
            {
                // Канал может быть мёртв — закрытие всё равно выполняется.
            }

            SaveDialogCloser.Begin(process.Id, saveChanges);
            if (!process.CloseMainWindow())
            {
                return "Не удалось отправить закрытие главного окна процесса " + process.Id + ". Если окно занято модальным диалогом — kill_revit.";
            }

            var mode = saveChanges ? "с сохранением" : "без сохранения";
            var warning = modified && !saveChanges
                ? " ВНИМАНИЕ: в документе были несохранённые изменения — они потеряны."
                : string.Empty;
            return "Закрытие Revit (процесс " + process.Id + ") запущено " + mode + "." + warning;
        }
    }

    /// <summary>
    /// Принудительно завершает процесс Revit.
    /// </summary>
    [McpServerTool(Name = "kill_revit")]
    [Description("Forcefully kills the Revit process without saving. Use only when the channel is dead or close_revit did not work. All unsaved data is lost.")]
    public string KillRevit(
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null)
    {
        var process = FindRevitProcess(revitYear, processId, out var error);
        if (process is null)
        {
            return error ?? "Revit не найден.";
        }

        using (process)
        {
            var id = process.Id;
            process.Kill();
            return "Процесс Revit " + id + " завершён принудительно.";
        }
    }

    /// <summary>
    /// Выполняет C# в открытом документе.
    /// </summary>
    [McpServerTool(Name = "send_code_to_revit")]
    [Description("C# method body. document, uiApplication, and uiDocument are available. A return is required. The bridge does not open its own transaction: model writes must be inside your own Transaction, as must document.Regenerate(). The response contains value and the list of changes. Pass long code through codeFilePath — a path to a .cs file on this computer. Compilation errors are returned with line numbers — fix them and send again. General-purpose tool: reading parameters, collecting elements, deleting test objects (document.Delete in a transaction), and model statistics.")]
    public Task<JsonElement> SendCodeToRevit(
        [Description("Code inside the method. Must return a value.")] string? code = null,
        [Description("Path to a .cs file with code on this computer. If set, it takes priority over code.")] string? codeFilePath = null,
        [Description("Wait budget in seconds, 1–900. Default 180. Increase it for heavy operations.")] int? timeoutSeconds = null,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("send_code_to_revit", new Dictionary<string, object?>
        {
            ["code"] = code,
            ["codeFilePath"] = codeFilePath,
            ["timeoutSeconds"] = timeoutSeconds
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Выполняет пачку мутирующих команд модели в одной TransactionGroup: при ошибке полный откат, при успехе один undo-шаг.
    /// </summary>
    [McpServerTool(Name = "batch_execute")]
    [Description("Batch of model mutations in one call: commands execute inside a shared TransactionGroup. On success everything collapses into one undo step; on error without continueOnError the whole batch rolls back and the model stays clean. Up to 20 subcommands of the form {tool, arguments}; allowed: batch_set_parameters, batch_create_sheets, delete_element, send_code_to_revit. ui_* is forbidden (use ui_batch for the interface), and nested batch_execute is forbidden. This is NOT a replacement for ui_batch: batch_execute is for model mutations, ui_batch for the interface.")]
    public Task<JsonElement> BatchExecute(
        [Description("Subcommands: tool + arguments.")] BatchExecuteCommand[] commands,
        [Description("true — continue after a subcommand error (without rollback); false — roll back everything on the first error.")] bool continueOnError = false,
        [Description("Wait budget in seconds, 1–900. Default 180.")] int? timeoutSeconds = null,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("batch_execute", new Dictionary<string, object?>
        {
            ["commands"] = commands,
            ["continueOnError"] = continueOnError,
            ["timeoutSeconds"] = timeoutSeconds
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Сверяет финальный статус операции, для которой пришла квитанция таймаута.
    /// </summary>
    [McpServerTool(Name = "get_operation_status")]
    [Description("Final operation status by operationId from a timeout receipt (timedOut=true). Responses: running — still executing, ask again later; completed — original response with result/error and changes; unknown — the operation did not arrive or was evicted from the journal (last 200). Call this BEFORE retrying any mutation interrupted by a timeout.")]
    public Task<JsonElement> GetOperationStatus(
        [Description("operationId from the timeout receipt.")] string operationId,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("get_operation_status", new Dictionary<string, object?>
        {
            ["operationId"] = operationId
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Снимает привязку мутаций к документу.
    /// </summary>
    [McpServerTool(Name = "reset_document_pin")]
    [Description("Mutating commands are pinned to the document of the first write: if the user switches the active document, writing is rejected instead of going to the wrong place. Call this when the document switch is intentional — the next mutation will pin to the new document.")]
    public string ResetDocumentPin(
        [Description("Revit process id. Empty — reset for all instances.")] int? processId = null)
    {
        return RevitGateway.ResetDocumentPin(processId);
    }

    /// <summary>
    /// Экспортирует виды или листы в PDF.
    /// </summary>
    [McpServerTool(Name = "export_pdf")]
    [Description("Export views/sheets to PDF through the Revit API (Revit 2022+). combine=true — one combined PDF with fileName; false — one file per view. outputFolder is required. Sheets with CanBePrinted=false (view templates) cause an error — filter them in advance. batch_export_sheets is more convenient for all sheets at once.")]
    public Task<JsonElement> ExportPdf(
        [Description("Ids of views to export.")] long[]? viewIds = null,
        [Description("Ids of sheets to export.")] long[]? sheetIds = null,
        [Description("Full path of the PDF output folder.")] string? outputFolder = null,
        [Description("true — one combined PDF.")] bool combine = false,
        [Description("File name for combine=true. Empty — document name.")] string? fileName = null,
        [Description("Wait budget in seconds, 1–900. Default 180 — use a larger value for dozens of sheets.")] int? timeoutSeconds = null,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("export_pdf", new Dictionary<string, object?>
        {
            ["viewIds"] = viewIds,
            ["sheetIds"] = sheetIds,
            ["outputFolder"] = outputFolder,
            ["combine"] = combine,
            ["fileName"] = fileName,
            ["timeoutSeconds"] = timeoutSeconds
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Экспортирует виды или листы в DWG.
    /// </summary>
    [McpServerTool(Name = "export_dwg")]
    [Description("Export views/sheets to DWG through the Revit API — one file per view, with names generated by Revit. outputFolder is required; the response lists created files.")]
    public Task<JsonElement> ExportDwg(
        [Description("Ids of views to export.")] long[]? viewIds = null,
        [Description("Ids of sheets to export.")] long[]? sheetIds = null,
        [Description("Full path of the DWG output folder.")] string? outputFolder = null,
        [Description("File name prefix. Empty — standard Revit names.")] string? fileName = null,
        [Description("Wait budget in seconds, 1–900. Default 180.")] int? timeoutSeconds = null,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("export_dwg", new Dictionary<string, object?>
        {
            ["viewIds"] = viewIds,
            ["sheetIds"] = sheetIds,
            ["outputFolder"] = outputFolder,
            ["fileName"] = fileName,
            ["timeoutSeconds"] = timeoutSeconds
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Экспортирует листы документа пакетно.
    /// </summary>
    [McpServerTool(Name = "batch_export_sheets")]
    [Description("All document sheets (or sheetIds) in one command. format pdf (default, combined file) or dwg. Typical documentation plugin verification workflow: run the plugin → batch_export_sheets → compare the PDF with expectations. Increase timeoutSeconds for dozens of sheets.")]
    public Task<JsonElement> BatchExportSheets(
        [Description("Sheet ids. Empty — all sheets in the document.")] long[]? sheetIds = null,
        [Description("Full path of the output folder for files.")] string? outputFolder = null,
        [Description("pdf or dwg.")] string format = "pdf",
        [Description("Wait budget in seconds, 1–900. Default 180 — use 600 for dozens of sheets.")] int? timeoutSeconds = null,
        [Description("Revit year, if several instances are open.")] int? revitYear = null,
        [Description("Process id, if two instances of the same year are open.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("batch_export_sheets", new Dictionary<string, object?>
        {
            ["sheetIds"] = sheetIds,
            ["outputFolder"] = outputFolder,
            ["format"] = format,
            ["timeoutSeconds"] = timeoutSeconds
        }, revitYear, processId, cancellationToken);
    }

    private static string NormalizeUiBatchAction(string action)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            throw new InvalidOperationException("У каждого шага ui_batch должно быть поле action.");
        }

        var normalized = action.Replace("-", string.Empty).Replace("_", string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "invoke" => "click",
            "set" or "value" => "setvalue",
            "getstate" => "state",
            "waitfor" => "wait",
            "sleep" => "delay",
            "bringview" => "bringintoview",
            _ => normalized
        };
    }

    private static string? ResolveUiBatchHandle(UiBatchStep step, Dictionary<string, string> namedHandles)
    {
        var handle = step.Handle;
        if (!string.IsNullOrWhiteSpace(handle) && handle.StartsWith("@", StringComparison.Ordinal))
        {
            if (!namedHandles.TryGetValue(handle.Substring(1), out var named))
            {
                throw new InvalidOperationException("В ui_batch нет сохранённого handle '" + handle + "'.");
            }

            return named;
        }

        if (step.UseLastHandle == true)
        {
            if (!namedHandles.TryGetValue("last", out var last))
            {
                throw new InvalidOperationException("useLastHandle=true, но предыдущего handle в ui_batch ещё нет.");
            }

            return last;
        }

        return handle;
    }

    private async Task<JsonElement> WaitForUiBatchElement(
        UiBatchStep step,
        int? revitYear,
        int? processId,
        CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromMilliseconds(Math.Min(Math.Max(step.TimeoutMilliseconds ?? 1000, 100), 10000));
        var started = DateTime.UtcNow;
        JsonElement last = default;
        while (DateTime.UtcNow - started < timeout)
        {
            last = await UiFindCall(
                step.AutomationId,
                step.Name,
                step.ControlType,
                step.WindowTitle,
                step.Exact == true,
                revitYear,
                processId,
                cancellationToken);
            if (IsFound(last))
            {
                return last;
            }

            await Task.Delay(100, cancellationToken);
        }

        if (last.ValueKind != JsonValueKind.Undefined)
        {
            return last;
        }

        return ToJsonElement(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["result"] = new Dictionary<string, object?>
            {
                ["found"] = false,
                ["elapsedMs"] = (DateTime.UtcNow - started).TotalMilliseconds
            }
        });
    }

    private static bool TryReadCallResult(JsonElement response, out object? resultValue, out string? error)
    {
        resultValue = null;
        error = null;
        if (response.ValueKind != JsonValueKind.Object)
        {
            error = "Ответ Revit не является объектом JSON.";
            return false;
        }

        if (response.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            if (response.TryGetProperty("result", out var result))
            {
                resultValue = result.Clone();
            }

            return true;
        }

        if (response.TryGetProperty("error", out var errorValue) && errorValue.ValueKind == JsonValueKind.String)
        {
            error = errorValue.GetString();
        }

        return false;
    }

    private static bool UiBatchResultFound(object? resultValue)
    {
        return resultValue is JsonElement result &&
               result.ValueKind == JsonValueKind.Object &&
               result.TryGetProperty("found", out var found) &&
               found.ValueKind == JsonValueKind.True;
    }

    private static string UiBatchToolName(string action)
    {
        return action switch
        {
            "find" => "ui_find",
            "state" => "ui_get_state",
            "click" => "ui_click",
            "toggle" => "ui_toggle",
            "select" => "ui_select",
            "setvalue" => "ui_set_value",
            "scroll" => "ui_scroll",
            "bringintoview" => "ui_bring_into_view",
            "screenshot" => "ui_screenshot",
            _ => throw new InvalidOperationException(
                "Неизвестное действие ui_batch '" + action + "'. Доступны find, state, click, toggle, select, setValue, scroll, bringIntoView, wait, delay, screenshot.")
        };
    }

    private static Dictionary<string, object?> BuildUiBatchArguments(UiBatchStep step, string? handle)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["handle"] = handle,
            ["windowHandle"] = step.WindowHandle,
            ["automationId"] = step.AutomationId,
            ["name"] = step.Name,
            ["controlType"] = step.ControlType,
            ["windowTitle"] = step.WindowTitle,
            ["exact"] = step.Exact,
            ["itemName"] = step.ItemName,
            ["value"] = step.Value,
            ["direction"] = step.Direction,
            ["amount"] = step.Amount,
            ["filePath"] = step.FilePath,
            ["target"] = step.Target,
            ["x"] = step.X,
            ["y"] = step.Y,
            ["width"] = step.Width,
            ["height"] = step.Height
        };
        foreach (var key in arguments.Where(pair => pair.Value is null).Select(pair => pair.Key).ToList())
        {
            arguments.Remove(key);
        }

        return arguments;
    }

    private static string? ExtractUiBatchElementHandle(object? resultValue)
    {
        if (resultValue is not JsonElement result || result.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (result.TryGetProperty("element", out var element) &&
            element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty("handle", out var elementHandle) &&
            elementHandle.ValueKind == JsonValueKind.String)
        {
            return elementHandle.GetString();
        }

        return result.TryGetProperty("handle", out var handle) && handle.ValueKind == JsonValueKind.String
            ? handle.GetString()
            : null;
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

    private static string? ReadDocumentString(JsonElement response, string name)
    {
        if (response.ValueKind == JsonValueKind.Object &&
            response.TryGetProperty("document", out var document) &&
            document.ValueKind == JsonValueKind.Object &&
            document.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static string? ReadDocumentPath(JsonElement response, JsonElement result)
    {
        foreach (var name in new[] { "documentPath", "documentPathName", "documentFullPath", "pathName" })
        {
            var value = ReadString(result, name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        if (response.ValueKind == JsonValueKind.Object &&
            response.TryGetProperty("document", out var document) &&
            document.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { "path", "pathName", "fullPath", "documentPath" })
            {
                if (document.TryGetProperty(name, out var value) &&
                    value.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    return value.GetString();
                }
            }
        }

        return null;
    }

    private static bool IsFullyQualifiedPath(string path)
    {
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
        return string.Equals(
            NormalizeDocumentPath(expected),
            NormalizeDocumentPath(actual),
            StringComparison.OrdinalIgnoreCase);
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

    private static string EndpointYearText(int? year)
    {
        return year?.ToString() ?? "unknown";
    }

    private static void CollectCheckReason(
        string status,
        string? reason,
        List<string> mismatchReasons,
        List<string> unknownReasons)
    {
        if (reason is null)
        {
            return;
        }

        if (status == "mismatch")
        {
            mismatchReasons.Add(reason);
        }
        else if (status == "unknown")
        {
            unknownReasons.Add(reason);
        }
    }

    private static Dictionary<string, object?> CheckResult(string status, string? reason)
    {
        return new Dictionary<string, object?>
        {
            ["status"] = status,
            ["reason"] = reason
        };
    }

    private static JsonElement ToJsonElement(object value)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(value));
        return document.RootElement.Clone();
    }

    private Task<JsonElement> UiFindCall(
        string? automationId,
        string? name,
        string? controlType,
        string? windowTitle,
        bool exact,
        int? revitYear,
        int? processId,
        CancellationToken cancellationToken)
    {
        return Call("ui_find", new Dictionary<string, object?>
        {
            ["automationId"] = automationId,
            ["name"] = name,
            ["controlType"] = controlType,
            ["windowTitle"] = windowTitle,
            ["exact"] = exact
        }, revitYear, processId, cancellationToken);
    }

    private Task<JsonElement> UiAction(
        string tool,
        string? handle,
        Dictionary<string, object?>? extra,
        int? revitYear,
        int? processId,
        CancellationToken cancellationToken)
    {
        var arguments = extra ?? new Dictionary<string, object?>();
        arguments["handle"] = handle;
        return Call(tool, arguments, revitYear, processId, cancellationToken);
    }

    private static bool IsFound(JsonElement reply)
    {
        if (reply.ValueKind != JsonValueKind.Object ||
            !reply.TryGetProperty("ok", out var ok) ||
            ok.ValueKind != JsonValueKind.True ||
            !reply.TryGetProperty("result", out var result) ||
            result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("found", out var found))
        {
            return false;
        }

        return found.ValueKind == JsonValueKind.True;
    }

    private static JsonElement Error(string message)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["ok"] = false,
            ["error"] = message
        }));
        return document.RootElement.Clone();
    }

    private Task<JsonElement> Call(
        string tool,
        Dictionary<string, object?> arguments,
        int? year,
        int? processId,
        CancellationToken cancellationToken)
    {
        return _gateway.CallAsync(tool, arguments, year, processId, cancellationToken);
    }
}

/// <summary>
/// Один шаг пакетной UI Automation.
/// </summary>
public sealed class UiBatchStep
{
    /// <summary>find, state, click, toggle, select, setValue, scroll, bringIntoView, wait, delay или screenshot.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>Handle элемента. Внутри одного ui_batch можно ссылаться на сохранённые handle как @имя.</summary>
    public string? Handle { get; set; }

    /// <summary>AutomationId контрола — предпочтительный быстрый селектор.</summary>
    public string? AutomationId { get; set; }

    /// <summary>Имя контрола или подстрока имени.</summary>
    public string? Name { get; set; }

    /// <summary>Button, CheckBox, ComboBox, DataGrid, TextBox и т.п.</summary>
    public string? ControlType { get; set; }

    /// <summary>Подстрока заголовка окна, в котором искать контрол.</summary>
    public string? WindowTitle { get; set; }

    /// <summary>Handle окна из ui_list_windows.</summary>
    public string? WindowHandle { get; set; }

    /// <summary>true — имя должно совпасть полностью.</summary>
    public bool? Exact { get; set; }

    /// <summary>Имя пункта для action=select.</summary>
    public string? ItemName { get; set; }

    /// <summary>Новое значение для action=setValue.</summary>
    public string? Value { get; set; }

    /// <summary>up, down, left или right для action=scroll.</summary>
    public string? Direction { get; set; }

    /// <summary>small, large или page для action=scroll.</summary>
    public string? Amount { get; set; }

    /// <summary>Таймаут action=wait в миллисекундах, максимум 10000.</summary>
    public int? TimeoutMilliseconds { get; set; }

    /// <summary>Длительность action=delay в миллисекундах, максимум 5000.</summary>
    public int? Milliseconds { get; set; }

    /// <summary>Путь PNG для action=screenshot.</summary>
    public string? FilePath { get; set; }

    /// <summary>Цель action=screenshot: element, window, revit, screen.</summary>
    public string? Target { get; set; }

    /// <summary>X области screenshot.</summary>
    public double? X { get; set; }

    /// <summary>Y области screenshot.</summary>
    public double? Y { get; set; }

    /// <summary>Ширина области screenshot.</summary>
    public double? Width { get; set; }

    /// <summary>Высота области screenshot.</summary>
    public double? Height { get; set; }

    /// <summary>Сохранить найденный handle под этим именем для следующих шагов пакета.</summary>
    public string? StoreAs { get; set; }

    /// <summary>true — использовать handle предыдущего успешного шага.</summary>
    public bool? UseLastHandle { get; set; }
}

/// <summary>
/// Одна строка массовой записи параметра.
/// </summary>
public sealed class BatchParameterUpdate
{
    /// <summary>Номер элемента Revit.</summary>
    public string ElementId { get; set; } = string.Empty;

    /// <summary>Имя параметра или GUID общего параметра.</summary>
    public string Parameter { get; set; } = string.Empty;

    /// <summary>Значение в пользовательском формате Revit.</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>instance или type.</summary>
    public string? Target { get; set; }

    /// <summary>true — писать через SetValueString; false — типизированное значение во внутренних единицах Revit.</summary>
    public bool? UseValueString { get; set; }
}

/// <summary>
/// Одна строка массового создания листа.
/// </summary>
public sealed class BatchSheetInput
{
    /// <summary>Номер листа.</summary>
    public string SheetNumber { get; set; } = string.Empty;

    /// <summary>Имя листа.</summary>
    public string? SheetName { get; set; }

    /// <summary>Имя типа или семейства основной надписи. Пусто — без основной надписи.</summary>
    public string? TitleBlock { get; set; }
}


/// <summary>
/// Подкоманда batch_execute: имя инструмента и его аргументы.
/// </summary>
public sealed class BatchExecuteCommand
{
    /// <summary>
    /// Инструмент: batch_set_parameters, batch_create_sheets, delete_element или send_code_to_revit.
    /// </summary>
    public string? Tool { get; set; }

    /// <summary>
    /// Аргументы подкоманды как у прямого вызова её инструмента.
    /// </summary>
    public Dictionary<string, object?>? Arguments { get; set; }
}
