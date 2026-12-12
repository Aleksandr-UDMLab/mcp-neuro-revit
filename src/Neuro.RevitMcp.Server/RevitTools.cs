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
    [Description("Список запущенных Revit с открытым каналом: год, номер процесса, порт. Поле isDefault — копия, которая выбирается без явного processId/revitYear (запоминается после первой успешной команды). Не нужно вызывать перед каждой командой: если копия одна или уже выбрана по умолчанию, команды идут в неё сами.")]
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
    [Description("Запускает Revit 2020–2027 в режиме, сохранённом при установке, и открывает modelPath. Не спрашивает режим заново. Смена режима — set_revit_launch_mode. Окно лицензии само не закрывает. forceNewInstance разрешает отдельную копию рядом с уже запущенной.")]
    public string LaunchRevit(
        [Description("Год Revit: 2020–2027.")] int year,
        [Description("Полный путь к rvt. Пусто — без файла.")] string? modelPath = null,
        [Description("true — запустить отдельную копию, даже если Revit этого года уже запущен.")] bool forceNewInstance = false,
        [Description("true — фоново нажимать 'Всегда загружать'. Предупреждение Viewer закрывается только если сохранён режим Viewer.")] bool autoCloseStartupDialogs = true)
    {
        return RevitLauncher.Launch(year, modelPath, forceNewInstance, autoCloseStartupDialogs, LaunchModeStore.ReadViewer());
    }

    /// <summary>
    /// Возвращает режим, который launch_revit использует для следующего старта.
    /// </summary>
    [McpServerTool(Name = "get_revit_launch_mode")]
    [Description("Сохранённый режим запуска Revit. viewer true — режим просмотра, false — полный Revit. Выбор делается один раз при установке.")]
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
    [Description("Меняет сохранённый режим следующих launch_revit. viewer true — режим просмотра, false — полный Revit. Уже открытый Revit не перезапускает и заново не спрашивает.")]
    public string SetRevitLaunchMode(
        [Description("true — Viewer, false — полный Revit.")] bool viewer)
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
    [Description("Фоново закрывает диалоги доверия плагину и предупреждение Viewer у уже запущенного Revit. Не открывает модель и не закрывает Revit.")]
    public string FinishRevitStartup(
        [Description("Год Revit, если открыто несколько.")] int? revitYear = null,
        [Description("Номер процесса Revit. Если задан, год не нужен.")] int? processId = null)
    {
        var process = FindRevitProcess(revitYear, processId, out var error);
        if (process is null)
        {
            return error ?? "Revit не найден.";
        }

        using (process)
        {
            StartupDialogCloser.Begin(process.Id);
            return "Автозакрытие стартовых диалогов запущено для процесса " + process.Id + ".";
        }
    }

    /// <summary>
    /// Включает или выключает запрет записи.
    /// </summary>
    [McpServerTool(Name = "set_read_only")]
    [Description("Режим только чтение для выбранного Revit. Удаление и выполнение кода в этом режиме отклоняются.")]
    public Task<JsonElement> SetReadOnly(
        [Description("true — запретить запись.")] bool enabled,
        [Description("Год Revit, если открыто несколько.")] int? revitYear = null,
        [Description("Номер процесса, если открыты две копии одного года.")] int? processId = null,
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
    [Description("Версия add-in, год Revit и список возможностей канала. Полезно проверить, что сервер и add-in одной версии.")]
    public Task<JsonElement> GetBridgeInfo(
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("get_bridge_info", new Dictionary<string, object?>(), revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Возвращает активный вид.
    /// </summary>
    [McpServerTool(Name = "get_current_view_info")]
    [Description("Активный вид: имя, тип, масштаб, заголовок документа. Координаты дальше в миллиметрах.")]
    public Task<JsonElement> GetCurrentViewInfo(
        [Description("Год Revit, если открыто несколько.")] int? revitYear = null,
        [Description("Номер процесса, если открыты две копии одного года.")] int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("get_current_view_info", new Dictionary<string, object?>(), revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Массово записывает параметры. По умолчанию выполняет только проверку без записи.
    /// </summary>
    [McpServerTool(Name = "batch_set_parameters")]
    [Description("Массовая запись параметров. Протокол два шага: 1) вызов с dryRun=true (по умолчанию) — проверка без изменения модели, смотри errorCount и сообщения по строкам; 2) если ошибок нет — повторный вызов с dryRun=false, тогда пишется в модель. Или передай updates, или CSV с колонками elementId,parameter,value[,target][,useValueString]. Значения по умолчанию пишутся через SetValueString.")]
    public Task<JsonElement> BatchSetParameters(
        [Description("Строки: elementId, parameter, value, необязательно target=instance/type и useValueString.")] BatchParameterUpdate[]? updates = null,
        [Description("CSV с заголовками elementId,parameter,value.")] string? csv = null,
        [Description("true — только проверить; false — записать в модель.")] bool dryRun = true,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Массовое создание листов. Протокол два шага: 1) вызов с dryRun=true (по умолчанию) — проверка без изменения модели; 2) если в ответе нет ошибок — повторный вызов с dryRun=false. Или передай sheets, или CSV с колонками sheetNumber,sheetName,titleBlock. Пустой titleBlock создаёт лист без основной надписи.")]
    public Task<JsonElement> BatchCreateSheets(
        [Description("Строки: sheetNumber, sheetName, titleBlock.")] BatchSheetInput[]? sheets = null,
        [Description("CSV с заголовками sheetNumber,sheetName,titleBlock.")] string? csv = null,
        [Description("true — только проверить; false — создать листы.")] bool dryRun = true,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Список окон текущего процесса Revit через UI Automation. В ответе handle, title, controlType и bounds.")]
    public Task<JsonElement> UiListWindows(
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("ui_list_windows", new Dictionary<string, object?>(), revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Возвращает дерево контролов окна.
    /// </summary>
    [McpServerTool(Name = "ui_get_tree")]
    [Description("Дерево UI Automation для окна. ВНИМАНИЕ: ответ огромный (десятки тысяч символов) — это крайняя мера, когда ui_find не справился. Обычный путь — ui_find по automationId. Окно задаётся windowTitle или windowHandle из ui_list_windows. Элементы получают handle для следующих ui-команд; handle протухает после каждого нового снапшота дерева — действуй сразу.")]
    public Task<JsonElement> UiGetTree(
        [Description("Подстрока заголовка окна.")] string? windowTitle = null,
        [Description("Handle окна из ui_list_windows.")] string? windowHandle = null,
        [Description("Глубина дерева, по умолчанию 5.")] int maxDepth = 5,
        [Description("Максимум узлов, по умолчанию 500.")] int maxNodes = 500,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Компактная плоская карта UI для быстрой разведки перед ui_batch. В отличие от ui_get_tree возвращает не вложенное дерево, а список интерактивных контролов: handle, automationId, name, controlType, состояние value/toggle/selection, depth и path. Используй windowTitle для окна или automationId/handle для поддерева. interactiveOnly=true убирает контейнеры; includeText=true добавляет текстовые подписи; controlTypes — фильтр через запятую, например 'Button,CheckBox,ComboBox'. compact=true убирает bounds/patterns/className и укорачивает path — обычно оставляй включённым, чтобы не тратить токены. Это основной инструмент первичного анализа окна: один вызов вместо чтения огромного дерева.")]
    public Task<JsonElement> UiMap(
        [Description("Подстрока заголовка окна.")] string? windowTitle = null,
        [Description("Handle окна или контрола из ui_list_windows/ui_get_tree.")] string? handle = null,
        [Description("AutomationId корневого контрола, если нужна карта только поддерева.")] string? automationId = null,
        [Description("Имя корневого контрола, если нужна карта только поддерева.")] string? name = null,
        [Description("Тип корневого контрола, если нужна карта только поддерева.")] string? controlType = null,
        [Description("Глубина обхода, по умолчанию 7, максимум 12.")] int maxDepth = 7,
        [Description("Максимум посещённых узлов, по умолчанию 300, максимум 3000.")] int maxNodes = 300,
        [Description("Максимум строк в ответе, по умолчанию 100. Если truncated=true — запроси следующую порцию через skip.")] int maxItems = 100,
        [Description("Сколько строк пропустить от начала списка — для постраничного чтения больших окон.")] int skip = 0,
        [Description("true — возвращать интерактивные/адресуемые контролы; false — включать и контейнеры.")] bool interactiveOnly = true,
        [Description("true — включать ControlType.Text без AutomationId.")] bool includeText = false,
        [Description("true — компактные строки без bounds/patterns/className.")] bool compact = true,
        [Description("Необязательный фильтр типов через запятую: Button,CheckBox,ComboBox,Edit,TreeItem.")] string? controlTypes = null,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Состояние контрола по handle из ui_get_tree: имя, AutomationId, тип, доступность, value, toggle/selection/scroll состояние.")]
    public Task<JsonElement> UiGetState(
        [Description("Handle элемента из ui_get_tree.")] string handle,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Нажать кнопку или другой контрол по handle. При режиме read-only отклоняется, потому что нажатие может менять модель.")]
    public Task<JsonElement> UiClick(
        [Description("Handle элемента из ui_get_tree.")] string handle,
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiAction("ui_click", handle, null, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Переключает чекбокс или radio button.
    /// </summary>
    [McpServerTool(Name = "ui_toggle")]
    [Description("Переключить CheckBox/RadioButton по handle через TogglePattern. При режиме read-only отклоняется.")]
    public Task<JsonElement> UiToggle(
        [Description("Handle элемента из ui_get_tree.")] string handle,
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiAction("ui_toggle", handle, null, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Выбирает элемент списка или ComboBox.
    /// </summary>
    [McpServerTool(Name = "ui_select")]
    [Description("Выбрать элемент списка/ComboBox по handle контейнера. Передай handle ComboBox и itemName — MCP сам раскроет список, дождётся пунктов и выберет видимый ListItem с SelectionItemPattern. Не выбирай по handle текстового элемента внутри ComboBox — он не поддерживает выбор.")]
    public Task<JsonElement> UiSelect(
        [Description("Handle ComboBox/ListBox или пункта списка.")] string handle,
        [Description("Имя пункта для выбора.")] string? itemName = null,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Установить значение TextBox/другого контрола через ValuePattern. Для ComboBox используй ui_select.")]
    public Task<JsonElement> UiSetValue(
        [Description("Handle элемента из ui_get_tree.")] string handle,
        [Description("Новое значение.")] string value,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Прокрутить контрол через ScrollPattern. direction: up/down/left/right; amount: small/large/page.")]
    public Task<JsonElement> UiScroll(
        [Description("Handle элемента из ui_get_tree.")] string handle,
        [Description("up, down, left или right.")] string direction = "down",
        [Description("small, large или page.")] string amount = "small",
        int? revitYear = null,
        int? processId = null,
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
    [Description("Показать элемент в видимой области через ScrollItemPattern или focus.")]
    public Task<JsonElement> UiBringIntoView(
        [Description("Handle элемента из ui_get_tree.")] string handle,
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiAction("ui_bring_into_view", handle, null, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Ищет элемент по AutomationId, имени и типу.
    /// </summary>
    [McpServerTool(Name = "ui_find")]
    [Description("Найти контрол по automationId/name/controlType. Самый быстрый и надёжный ключ — automationId (у контролов плагинов он есть в XAML). Если windowTitle не задан, поиск идёт по окнам текущего Revit. Возвращает handle; handle действует только до следующего снапшота — используй сразу в ui_click/ui_toggle/ui_select.")]
    public Task<JsonElement> UiFind(
        [Description("AutomationId контрола.")] string? automationId = null,
        [Description("Имя или подстрока имени контрола.")] string? name = null,
        [Description("Button, CheckBox, ComboBox, DataGrid, TextBox и т.п.")] string? controlType = null,
        [Description("Подстрока заголовка окна.")] string? windowTitle = null,
        [Description("true — имя должно совпасть полностью.")] bool exact = false,
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return UiFindCall(automationId, name, controlType, windowTitle, exact, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Выполняет пакет UI-действий за одно обращение к MCP.
    /// </summary>
    [McpServerTool(Name = "ui_batch")]
    [Description("Пакет UI Automation за ОДИН вызов MCP — основной быстрый способ тестировать интерфейсы. Шаги выполняются последовательно, но между ними UI Revit получает время обновиться; wait/delay не блокируют Revit, в отличие от скриптов внутри UI-thread. Каждый шаг: action + селектор automationId/name/controlType/windowTitle или handle. Действия: find, state, click, toggle, select, setValue, scroll, bringIntoView, wait, delay, screenshot. Пример steps: [{action:'click',automationId:'Open'},{action:'select',automationId:'Template',itemName:'Опоры'},{action:'setValue',automationId:'Note',value:'текст'},{action:'state',automationId:'Save'}]. find/state/storeAs сохраняет handle; следующий шаг может использовать handle:'@имя' или useLastHandle=true. Обычно селекторы automationId быстрее и надёжнее handle. stopOnError=true останавливает пакет на первой ошибке; ответ содержит результат и durationMs каждого шага.")]
    public async Task<JsonElement> UiBatch(
        [Description("Массив шагов. Обязательное поле action; дальше селектор или handle и параметры действия.")] UiBatchStep[] steps,
        [Description("true — остановиться на первой ошибке; false — выполнить все шаги и собрать ошибки построчно.")] bool stopOnError = true,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Ждать контрол по automationId/name/controlType до timeoutMilliseconds. Ожидание выполняется отдельными короткими вызовами, чтобы не блокировать UI Revit.")]
    public async Task<JsonElement> UiWaitFor(
        [Description("AutomationId контрола.")] string? automationId = null,
        [Description("Имя или подстрока имени контрола.")] string? name = null,
        [Description("Button, CheckBox, ComboBox, DataGrid, TextBox и т.п.")] string? controlType = null,
        [Description("Подстрока заголовка окна.")] string? windowTitle = null,
        [Description("Таймаут в миллисекундах, по умолчанию 5000, максимум 30000.")] int timeoutMilliseconds = 5000,
        int? revitYear = null,
        int? processId = null,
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
    [Description("PNG-снимок интерфейса Revit: контрол по handle, окно по windowTitle, главное окно target=revit, весь экран target=screen или прямоугольник x/y/width/height. Если filePath пустой, файл создаётся в %TEMP%\\NeuroRevitMcp\\screenshots; путь возвращается в ответе.")]
    public Task<JsonElement> UiScreenshot(
        [Description("Handle элемента из ui_get_tree или окна из ui_list_windows. Необязателен для target=revit/screen.")] string? handle = null,
        [Description("Полный путь PNG. Пусто — временный файл.")] string? filePath = null,
        [Description("Цель: element, window, revit, screen. Пусто — главное окно Revit.")] string? target = null,
        [Description("Заголовок окна, если снимается окно без handle.")] string? windowTitle = null,
        [Description("X области экрана; требуется вместе с y,width,height.")] double? x = null,
        [Description("Y области экрана.")] double? y = null,
        [Description("Ширина области экрана.")] double? width = null,
        [Description("Высота области экрана.")] double? height = null,
        int? revitYear = null,
        int? processId = null,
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
    [Description("PNG активного или указанного вида/листа через Revit API, без зависимости от того, что видно на мониторе. В Revit Viewer не работает: Viewer запрещает экспорт данных проекта. viewId необязателен: пусто — активный вид. filePath пустой — файл во временной папке, путь возвращается в ответе.")]
    public async Task<JsonElement> ExportViewImage(
        [Description("Id вида/листа или точное имя вида. Пусто — активный вид.")] string? viewId = null,
        [Description("Полный путь PNG. Пусто — временный файл.")] string? filePath = null,
        [Description("Размер большой стороны в пикселях, по умолчанию 1600.")] int? pixelSize = null,
        [Description("false — не заменять существующий файл.")] bool overwrite = true,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Закрывает выбранный Revit. По умолчанию БЕЗ сохранения: диалог «Сохранить изменения?» дожимается ответом «Нет». saveChanges=true — с сохранением. Если канал ещё жив, в ответе будет предупреждение о несохранённых правках. Узнать про правки заранее: send_code_to_revit с document.IsModified.")]
    public async Task<string> CloseRevit(
        [Description("true — сохранить файл перед закрытием. По умолчанию false — закрыть без сохранения.")] bool saveChanges = false,
        [Description("Год Revit, если открыто несколько.")] int? revitYear = null,
        [Description("Номер процесса, если открыты две копии одного года.")] int? processId = null,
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
    [Description("Принудительно убивает процесс Revit без сохранения. Только когда канал мёртв или close_revit не сработал. Все несохранённые данные теряются.")]
    public string KillRevit(
        [Description("Год Revit, если открыто несколько.")] int? revitYear = null,
        [Description("Номер процесса, если открыты две копии одного года.")] int? processId = null)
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
    [Description("Тело метода C#. Доступны document, uiApplication, uiDocument. Нужен return. Мост свою транзакцию не открывает: запись в модель — только внутри своей Transaction, и document.Regenerate() тоже. В ответе value и список изменений. Длинный код передавай через codeFilePath — путь к .cs-файлу на этом компьютере. Ошибка компиляции возвращается с номером строки — исправляй и шли заново. Универсальный инструмент: чтение параметров, сбор элементов, удаление тестовых объектов (document.Delete в транзакции), статистика модели.")]
    public Task<JsonElement> SendCodeToRevit(
        [Description("Код внутри метода. Должен вернуть значение.")] string? code = null,
        [Description("Путь к .cs-файлу с кодом на этом компьютере. Если задан, имеет приоритет над code.")] string? codeFilePath = null,
        [Description("Бюджет ожидания в секундах, 1-900. По умолчанию 180. Увеличивай для тяжёлых операций.")] int? timeoutSeconds = null,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Пакет мутаций модели за один вызов: команды выполняются внутри общей TransactionGroup. Успех — всё схлопывается в один undo-шаг; ошибка без continueOnError — полный откат, модель остаётся чистой. До 20 подкоманд вида {tool, arguments}; допустимы batch_set_parameters, batch_create_sheets, delete_element, send_code_to_revit. ui_* запрещены (для интерфейса есть ui_batch), вложенный batch_execute запрещён. Это НЕ замена ui_batch: batch_execute для мутаций модели, ui_batch для интерфейса.")]
    public Task<JsonElement> BatchExecute(
        [Description("Подкоманды: tool + arguments.")] BatchExecuteCommand[] commands,
        [Description("true — продолжать после ошибки подкоманды (без отката); false — откатить всё при первой ошибке.")] bool continueOnError = false,
        [Description("Бюджет ожидания в секундах, 1–900. По умолчанию 180.")] int? timeoutSeconds = null,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Финальный статус операции по operationId из квитанции таймаута (timedOut=true). Ответы: running — ещё выполняется, спроси позже; completed — исходный ответ с result/error и changes; unknown — операция не дошла или вытеснена из журнала (200 последних). Вызывай ПЕРЕД любым повтором мутации, прерванной таймаутом.")]
    public Task<JsonElement> GetOperationStatus(
        [Description("operationId из квитанции таймаута.")] string operationId,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Мутирующие команды привязываются к документу первой записи: если пользователь переключит активный документ, запись отклоняется вместо того, чтобы уйти не туда. Вызови это, когда переключение документа намеренное — следующая мутация привяжется к новому документу.")]
    public string ResetDocumentPin(
        [Description("Номер процесса Revit. Пусто — сброс для всех копий.")] int? processId = null)
    {
        return RevitGateway.ResetDocumentPin(processId);
    }

    /// <summary>
    /// Экспортирует виды или листы в PDF.
    /// </summary>
    [McpServerTool(Name = "export_pdf")]
    [Description("Экспорт видов/листов в PDF через Revit API (Revit 2022+). combine=true — один общий PDF с fileName; false — по файлу на вид. outputFolder обязателен. Листы с CanBePrinted=false (шаблоны видов) вызывают ошибку — фильтруй заранее. Для всех листов разом удобнее batch_export_sheets.")]
    public Task<JsonElement> ExportPdf(
        [Description("Id видов для экспорта.")] long[]? viewIds = null,
        [Description("Id листов для экспорта.")] long[]? sheetIds = null,
        [Description("Полный путь папки для PDF.")] string? outputFolder = null,
        [Description("true — один объединённый PDF.")] bool combine = false,
        [Description("Имя файла для combine=true. Пусто — имя документа.")] string? fileName = null,
        [Description("Бюджет ожидания в секундах, 1–900. По умолчанию 180 — для десятков листов ставь больше.")] int? timeoutSeconds = null,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Экспорт видов/листов в DWG через Revit API — по файлу на вид, имена Revit формирует сам. outputFolder обязателен, в ответе список созданных файлов.")]
    public Task<JsonElement> ExportDwg(
        [Description("Id видов для экспорта.")] long[]? viewIds = null,
        [Description("Id листов для экспорта.")] long[]? sheetIds = null,
        [Description("Полный путь папки для DWG.")] string? outputFolder = null,
        [Description("Префикс имени файлов. Пусто — стандартные имена Revit.")] string? fileName = null,
        [Description("Бюджет ожидания в секундах, 1–900. По умолчанию 180.")] int? timeoutSeconds = null,
        int? revitYear = null,
        int? processId = null,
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
    [Description("Все листы документа (или sheetIds) одной командой. format pdf (по умолчанию, объединённый файл) или dwg. Типовой сценарий проверки плагина документации: прогнал плагин → batch_export_sheets → сверил PDF с ожиданиями. Для десятков листов увеличь timeoutSeconds.")]
    public Task<JsonElement> BatchExportSheets(
        [Description("Id листов. Пусто — все листы документа.")] long[]? sheetIds = null,
        [Description("Полный путь папки для файлов.")] string? outputFolder = null,
        [Description("pdf или dwg.")] string format = "pdf",
        [Description("Бюджет ожидания в секундах, 1–900. По умолчанию 180 — для десятков листов ставь 600.")] int? timeoutSeconds = null,
        int? revitYear = null,
        int? processId = null,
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
