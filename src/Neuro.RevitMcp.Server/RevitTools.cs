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
    [Description("Список запущенных Revit с открытым каналом: год, номер процесса, порт.")]
    public string ListRevitInstances()
    {
        var endpoints = RevitCatalog.Alive();
        return JsonSerializer.Serialize(endpoints.Select(endpoint => new
        {
            endpoint.Year,
            endpoint.ProcessId,
            endpoint.Port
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
    /// Возвращает выделенные элементы.
    /// </summary>
    [McpServerTool(Name = "get_selected_elements")]
    [Description("Выделенные элементы: id, категория, коробка в миллиметрах.")]
    public Task<JsonElement> GetSelectedElements(
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("get_selected_elements", new Dictionary<string, object?>(), revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Возвращает элементы активного вида.
    /// </summary>
    [McpServerTool(Name = "get_current_view_elements")]
    [Description("Элементы активного вида. Координаты в миллиметрах. limit не больше 500.")]
    public Task<JsonElement> GetCurrentViewElements(
        [Description("Сколько элементов вернуть, по умолчанию 100.")] int? limit = null,
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        var arguments = new Dictionary<string, object?>();
        if (limit is not null)
        {
            arguments["limit"] = limit.Value;
        }

        return Call("get_current_view_elements", arguments, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Фильтрует элементы, в том числе по коробке в миллиметрах.
    /// </summary>
    [McpServerTool(Name = "ai_element_filter")]
    [Description("Фильтр элементов. Категория вида OST_Walls. Коробка boundingBoxMin/Max в миллиметрах ищет пересечение. Ответ содержит boundingBox в миллиметрах.")]
    public Task<JsonElement> AiElementFilter(
        ElementFilterData? data = null,
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("ai_element_filter", new Dictionary<string, object?>
        {
            ["data"] = data
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Считает элементы по категориям.
    /// </summary>
    [McpServerTool(Name = "analyze_model_statistics")]
    [Description("Счётчики категорий и уровни. Отметки уровней в миллиметрах.")]
    public Task<JsonElement> AnalyzeModelStatistics(
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("analyze_model_statistics", new Dictionary<string, object?>(), revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Читает данные плагинов, записанные в модель.
    /// </summary>
    [McpServerTool(Name = "query_stored_data")]
    [Description("Данные расширенного хранилища документа или элемента.")]
    public Task<JsonElement> QueryStoredData(
        [Description("Номер элемента. Пусто — данные документа.")] string? elementId = null,
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        var arguments = new Dictionary<string, object?>();
        if (!string.IsNullOrWhiteSpace(elementId))
        {
            arguments["elementId"] = elementId;
        }

        return Call("query_stored_data", arguments, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Возвращает постоянные предупреждения активного документа.
    /// </summary>
    [McpServerTool(Name = "get_model_warnings")]
    [Description("Постоянные warnings активного документа: severity, текст и id элементов. limit не больше 500.")]
    public Task<JsonElement> GetModelWarnings(
        [Description("Сколько warnings вернуть, по умолчанию 100.")] int? limit = null,
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        var arguments = new Dictionary<string, object?>();
        if (limit is not null)
        {
            arguments["limit"] = limit.Value;
        }

        return Call("get_model_warnings", arguments, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Массово записывает параметры. По умолчанию выполняет только проверку без записи.
    /// </summary>
    [McpServerTool(Name = "batch_set_parameters")]
    [Description("Массовая запись параметров. По умолчанию dryRun=true: только проверка без изменения модели. Или передай updates, или CSV с колонками elementId,parameter,value[,target][,useValueString]. Значения по умолчанию пишутся через SetValueString.")]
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
    [Description("Массовое создание листов. По умолчанию dryRun=true: только проверка без изменения модели. Или передай sheets, или CSV с колонками sheetNumber,sheetName,titleBlock. Пустой titleBlock создаёт лист без основной надписи.")]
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
    [Description("Дерево UI Automation для окна. Окно задаётся windowTitle или windowHandle из ui_list_windows. Элементы получают handle для следующих ui-команд.")]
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
    [Description("Выбрать элемент списка/ComboBox. Если itemName задан, MCP раскрывает список и ищет пункт по имени.")]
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
    [Description("Найти контрол по automationId/name/controlType. Если windowTitle не задан, поиск идёт по окнам текущего Revit. Возвращает handle.")]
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
    /// Удаляет элементы по номерам.
    /// </summary>
    [McpServerTool(Name = "delete_element")]
    [Description("Удаляет элементы по id. Одна отмена в Revit. В ответе список удалённых.")]
    public Task<JsonElement> DeleteElement(
        [Description("Номера элементов.")] string[] elementIds,
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("delete_element", new Dictionary<string, object?>
        {
            ["elementIds"] = elementIds
        }, revitYear, processId, cancellationToken);
    }

    /// <summary>
    /// Выполняет C# в открытом документе.
    /// </summary>
    [McpServerTool(Name = "send_code_to_revit")]
    [Description("Тело метода C#. Доступны document, uiApplication, uiDocument. Нужен return. Мост свою транзакцию не открывает. В ответе value и список изменений.")]
    public Task<JsonElement> SendCodeToRevit(
        [Description("Код внутри метода. Должен вернуть значение.")] string code,
        int? revitYear = null,
        int? processId = null,
        CancellationToken cancellationToken = default)
    {
        return Call("send_code_to_revit", new Dictionary<string, object?>
        {
            ["code"] = code
        }, revitYear, processId, cancellationToken);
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
/// Условия фильтра элементов.
/// </summary>
public sealed class ElementFilterData
{
    /// <summary>Категория, например OST_Walls.</summary>
    public string? FilterCategory { get; set; }

    /// <summary>Только элементы, видимые на активном виде.</summary>
    public bool? FilterVisibleInCurrentView { get; set; }

    /// <summary>Включать экземпляры. По умолчанию да.</summary>
    public bool? IncludeInstances { get; set; }

    /// <summary>Включать типы. По умолчанию нет.</summary>
    public bool? IncludeTypes { get; set; }

    /// <summary>Сколько элементов вернуть, не больше 500.</summary>
    public int? MaxElements { get; set; }

    /// <summary>Нижний угол коробки, миллиметры.</summary>
    public PointData? BoundingBoxMin { get; set; }

    /// <summary>Верхний угол коробки, миллиметры.</summary>
    public PointData? BoundingBoxMax { get; set; }
}

/// <summary>
/// Точка в миллиметрах.
/// </summary>
public sealed class PointData
{
    /// <summary>X, миллиметры.</summary>
    public double X { get; set; }

    /// <summary>Y, миллиметры.</summary>
    public double Y { get; set; }

    /// <summary>Z, миллиметры.</summary>
    public double Z { get; set; }
}
