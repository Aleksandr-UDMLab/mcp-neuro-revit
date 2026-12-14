// [ai-assisted]
using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Нативные read-only инструменты инспекции модели. Все live вызовы требуют явный PID и не меняют sticky/pin.
/// </summary>
[McpServerToolType]
public sealed class ModelInspectionTools
{
    private readonly RevitGateway _gateway;

    /// <summary>Создаёт инструменты инспекции поверх локального канала Revit.</summary>
    public ModelInspectionTools(RevitGateway gateway)
    {
        _gateway = gateway;
    }

    /// <summary>Инспектирует один элемент нативным чтением Revit API.</summary>
    [McpServerTool(ReadOnly = true, Name = "inspect_element")]
    [Description("Read-only card for one element by numeric id: class, category, family, level, relationships, and instance/type parameters with id, type, raw/formatted value, and best-effort units. Requires an explicit positive processId; does not use send_code and does not change the model/default/pin.")]
    public Task<JsonElement> InspectElement(
        [Description("Required positive PID of the specific Revit process.")] int processId,
        [Description("Positive numeric id of the Revit element.")] string elementId,
        [Description("Parameter page size, 1–500; default 200.")] int parameterLimit = 200,
        [Description("Parameter page offset.")] int parameterOffset = 0,
        [Description("true — also return a page of type parameters.")] bool includeTypeParameters = true,
        [Description("Call budget, 1–900 seconds.")] int timeoutSeconds = 180,
        CancellationToken cancellationToken = default)
    {
        return LiveCall("inspect_element", new Dictionary<string, object?>
        {
            ["elementId"] = elementId,
            ["parameterLimit"] = parameterLimit,
            ["parameterOffset"] = parameterOffset,
            ["includeTypeParameters"] = includeTypeParameters,
            ["timeoutSeconds"] = timeoutSeconds
        }, processId, cancellationToken);
    }

    /// <summary>Ищет элементы по компактному фильтру области модели.</summary>
    [McpServerTool(ReadOnly = true, Name = "query_elements")]
    [Description("Read-only paginated element query with filters for category/BuiltInCategory, className, name substring, level, type, view, selection, and includeTypes. Stable numericId+uniqueId ordering; total is calculated before limit/offset. Requires an explicit processId; changes nothing.")]
    public Task<JsonElement> QueryElements(
        [Description("Required positive PID of the specific Revit process.")] int processId,
        [Description("Category: BuiltInCategory name (for example OST_Walls or Walls), display name, or numeric id.")] string? category = null,
        [Description("Exact simple/full .NET class name of the element, for example Wall or Autodesk.Revit.DB.Wall.")] string? className = null,
        [Description("Case-insensitive element name substring.")] string? name = null,
        [Description("Level name or numeric levelId.")] string? level = null,
        [Description("Type or family name.")] string? typeName = null,
        [Description("Numeric type id.")] string? typeId = null,
        [Description("View name or numeric id; limits the selection to elements in the view.")] string? view = null,
        [Description("true — use only the current selection.")] bool selection = false,
        [Description("false — instances only; true — instances and ElementType.")] bool includeTypes = false,
        [Description("Page size, 1–500; default 100.")] int limit = 100,
        [Description("Page offset in stable order.")] int offset = 0,
        [Description("Call budget, 1–900 seconds.")] int timeoutSeconds = 180,
        CancellationToken cancellationToken = default)
    {
        return LiveCall("query_elements", new Dictionary<string, object?>
        {
            ["category"] = category,
            ["className"] = className,
            ["name"] = name,
            ["level"] = level,
            ["typeName"] = typeName,
            ["typeId"] = typeId,
            ["view"] = view,
            ["selection"] = selection,
            ["includeTypes"] = includeTypes,
            ["limit"] = limit,
            ["offset"] = offset,
            ["timeoutSeconds"] = timeoutSeconds
        }, processId, cancellationToken);
    }

    /// <summary>Снимает ограниченный fingerprint-снимок области модели только в память Revit.</summary>
    [McpServerTool(ReadOnly = true, Name = "model_snapshot")]
    [Description("Read-only snapshot of the selected scope for a later model_diff. Returns only metadata: snapshotId, count, aggregate fingerprint, TTL, and filter; the full snapshot is not sent to the LLM and is not written to disk. The level scope accepts a level name or numeric levelId. If maxElements is exceeded, the call explicitly fails, so there are no false removals. Requires an explicit processId.")]
    public Task<JsonElement> ModelSnapshot(
        [Description("Required positive PID of the specific Revit process.")] int processId,
        [Description("Category: BuiltInCategory name, display name, or numeric id.")] string? category = null,
        [Description("Exact simple/full .NET class name of the element.")] string? className = null,
        [Description("Case-insensitive element name substring.")] string? name = null,
        [Description("Level name or numeric levelId.")] string? level = null,
        [Description("Type or family name.")] string? typeName = null,
        [Description("Numeric type id.")] string? typeId = null,
        [Description("View name or numeric id.")] string? view = null,
        [Description("true — capture the current selection as part of the scope.")] bool selection = false,
        [Description("false — instances only; true — instances and ElementType.")] bool includeTypes = false,
        [Description("Maximum elements in the scope, 1–5000; default 2000. Exceeding it is an explicit failure.")] int maxElements = 2000,
        [Description("Call budget, 1–900 seconds.")] int timeoutSeconds = 180,
        CancellationToken cancellationToken = default)
    {
        return LiveCall("model_snapshot", new Dictionary<string, object?>
        {
            ["category"] = category,
            ["className"] = className,
            ["name"] = name,
            ["level"] = level,
            ["typeName"] = typeName,
            ["typeId"] = typeId,
            ["view"] = view,
            ["selection"] = selection,
            ["includeTypes"] = includeTypes,
            ["maxElements"] = maxElements,
            ["timeoutSeconds"] = timeoutSeconds
        }, processId, cancellationToken);
    }

    /// <summary>Сравнивает снимок со вторым снимком или текущим состоянием той же области.</summary>
    [McpServerTool(ReadOnly = true, Name = "model_diff")]
    [Description("Read-only diff of added/removed/modified elements by UniqueId and a stable fingerprint of name, levelId, type, and parameters. baseSnapshotId is required; compareSnapshotId may be omitted to compare with the current state of the same scope. Document session and filter must match; TTL/limit are explicit errors without false removals. Returns bounded lists, not the full snapshot.")]
    public Task<JsonElement> ModelDiff(
        [Description("Required positive PID of the specific Revit process.")] int processId,
        [Description("snapshotId of the baseline snapshot from model_snapshot.")] string baseSnapshotId,
        [Description("snapshotId of the second snapshot. Empty — ephemeral comparison with the current state of the same scope.")] string? compareSnapshotId = null,
        [Description("Maximum added/removed/modified rows per kind, 1–1000; default 200.")] int maxChanges = 200,
        [Description("Call budget, 1–900 seconds.")] int timeoutSeconds = 180,
        CancellationToken cancellationToken = default)
    {
        return LiveCall("model_diff", new Dictionary<string, object?>
        {
            ["baseSnapshotId"] = baseSnapshotId,
            ["compareSnapshotId"] = compareSnapshotId,
            ["maxChanges"] = maxChanges,
            ["timeoutSeconds"] = timeoutSeconds
        }, processId, cancellationToken);
    }

    /// <summary>Возвращает загруженные add-in сборки и фактические RevitAPI сборки процесса.</summary>
    [McpServerTool(ReadOnly = true, Name = "get_loaded_addins")]
    [Description("Read-only list of add-in applications reported by Revit through LoadedApplications, matched with actually loaded assemblies: versions, paths, identifiers, confidence, and reliability boundaries. Separately shows loaded RevitAPI/RevitAPIUI assemblies and marks MCP. Requires an explicit processId.")]
    public Task<JsonElement> GetLoadedAddins(
        [Description("Required positive PID of the specific Revit process.")] int processId,
        [Description("Filter substring matched against name, class, assembly, path, or identifier.")] string? filter = null,
        [Description("Page size, 1–500; default 200.")] int limit = 200,
        [Description("Page offset in stable order.")] int offset = 0,
        [Description("Call budget, 1–900 seconds.")] int timeoutSeconds = 180,
        CancellationToken cancellationToken = default)
    {
        return LiveCall("get_loaded_addins", new Dictionary<string, object?>
        {
            ["filter"] = filter,
            ["limit"] = limit,
            ["offset"] = offset,
            ["timeoutSeconds"] = timeoutSeconds
        }, processId, cancellationToken);
    }

    private async Task<JsonElement> LiveCall(
        string tool,
        Dictionary<string, object?> arguments,
        int processId,
        CancellationToken cancellationToken)
    {
        if (processId <= 0)
        {
            return Error("processId обязателен и должен быть положительным PID конкретного Revit. Fallback на другой PID запрещён.");
        }

        var reply = await _gateway.CallReadOnlyAsync(tool, arguments, year: null, processId: processId, cancellationToken: cancellationToken);
        if (!HasOkTrue(reply))
        {
            return reply;
        }

        if (TryReadResultProcessId(reply, out var actualProcessId) && actualProcessId == processId)
        {
            return reply;
        }

        return Error(tool + " отклонён fail-closed: ответ не подтверждён запрошенным PID " + processId + ".");
    }

    private static bool HasOkTrue(JsonElement reply)
    {
        return reply.ValueKind == JsonValueKind.Object &&
               reply.TryGetProperty("ok", out var ok) &&
               ok.ValueKind == JsonValueKind.True;
    }

    private static bool TryReadResultProcessId(JsonElement reply, out int processId)
    {
        processId = 0;
        if (reply.ValueKind != JsonValueKind.Object ||
            !reply.TryGetProperty("result", out var result) ||
            result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("processId", out var value) ||
            value.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        return value.TryGetInt32(out processId);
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
}
