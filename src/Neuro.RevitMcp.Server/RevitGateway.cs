// [ai-assisted]
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Отправляет одну команду в выбранную копию Revit по локальному порту.
/// </summary>
public sealed class RevitGateway
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // [ai-assisted] Последняя копия Revit, с которой команда выполнилась успешно
    private static int _stickyProcessId;

    // [ai-assisted] Привязка мутаций к документу: pid -> хеш активного документа первой записи
    private static readonly ConcurrentDictionary<int, DocumentPin> s_documentPins = new();

    // Мутирующие команды, которым сервер подставляет expectedDocumentHash
    private static readonly HashSet<string> s_mutatingTools = new(StringComparer.Ordinal)
    {
        "delete_element",
        "batch_set_parameters",
        "batch_create_sheets",
        "batch_execute",
        "send_code_to_revit"
    };

    /// <summary>
    /// Процесс Revit, который выбирается по умолчанию, когда год и номер процесса не заданы.
    /// </summary>
    public static int StickyProcessId => _stickyProcessId;

    /// <summary>
    /// Снимает привязку к документу: следующая мутация привяжется к тому документу, что активен в момент исполнения.
    /// </summary>
    public static string ResetDocumentPin(int? processId)
    {
        if (processId is null)
        {
            var count = s_documentPins.Count;
            s_documentPins.Clear();
            return count == 0
                ? "Привязки к документам не было — ничего сбрасывать не нужно."
                : "Привязка к документу сброшена для всех копий Revit. Следующая мутирующая команда привяжется к активному документу заново.";
        }

        return s_documentPins.TryRemove(processId.Value, out _)
            ? "Привязка к документу сброшена для процесса " + processId + ". Следующая мутирующая команда привяжется к активному документу заново."
            : "У процесса " + processId + " не было привязки к документу.";
    }

    /// <summary>
    /// Выполняет команду и возвращает ответ Revit как JSON.
    /// Любой сбой возвращается как ok:false с диагностикой — исключения наружу не уходят,
    /// чтобы клиент MCP не показывал пустое "An error occurred invoking".
    /// </summary>
    public Task<JsonElement> CallAsync(
        string tool,
        Dictionary<string, object?> arguments,
        int? year,
        int? processId,
        CancellationToken cancellationToken)
    {
        return CallCoreAsync(tool, arguments, year, processId, cancellationToken, updateRoutingState: true);
    }

    /// <summary>
    /// Выполняет read-only команду без изменения sticky process и привязок к документам.
    /// </summary>
    public Task<JsonElement> CallReadOnlyAsync(
        string tool,
        Dictionary<string, object?> arguments,
        int? year,
        int? processId,
        CancellationToken cancellationToken)
    {
        return CallCoreAsync(tool, arguments, year, processId, cancellationToken, updateRoutingState: false);
    }

    /// <summary>
    /// Выполняет только изолированный ui_batch без sticky process и document pin. Это не read-only режим:
    /// защита записи остаётся на стороне add-in, а вызывающий инструмент обязан заранее проверить контекст.
    /// </summary>
    public Task<JsonElement> CallIsolatedUiBatchAsync(
        Dictionary<string, object?> arguments,
        int processId,
        CancellationToken cancellationToken)
    {
        if (processId <= 0)
        {
            return Task.FromResult(Error("processId обязателен и должен быть положительным номером конкретного процесса Revit."));
        }

        return CallCoreAsync("ui_batch", arguments, year: null, processId: processId, cancellationToken: cancellationToken, updateRoutingState: false);
    }

    private async Task<JsonElement> CallCoreAsync(
        string tool,
        Dictionary<string, object?> arguments,
        int? year,
        int? processId,
        CancellationToken cancellationToken,
        bool updateRoutingState)
    {
        using var activity = ServerActivity.Track();
        var endpoints = RevitCatalog.Alive();
        if (year is null && processId is null && endpoints.Count > 1 && _stickyProcessId != 0)
        {
            var sticky = endpoints.FirstOrDefault(endpoint => endpoint.ProcessId == _stickyProcessId);
            if (sticky is not null)
            {
                processId = sticky.ProcessId;
            }
        }

        var selection = EndpointSelector.Select(endpoints, year, processId);
        if (selection.Endpoint is null)
        {
            return Error(selection.Error ?? "Revit не выбран.");
        }

        var endpoint = selection.Endpoint;

        // [ai-assisted] Бюджет вызова: timeoutSeconds в аргументах (1–900 с), по умолчанию 3 минуты
        var timeoutSeconds = ReadTimeoutSeconds(arguments);
        var requestId = Guid.NewGuid().ToString("N");
        try
        {
            if (updateRoutingState)
            {
                InjectDocumentPin(tool, arguments, endpoint.ProcessId);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, endpoint.Port, timeout.Token);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true);
            writer.NewLine = "\n";
            writer.AutoFlush = true;
            var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["id"] = requestId,
                ["tool"] = tool,
                ["arguments"] = arguments,
                ["token"] = endpoint.Token,
                ["timeoutSeconds"] = timeoutSeconds
            }, JsonOptions);
            await writer.WriteLineAsync(payload.AsMemory(), timeout.Token);
            var response = await reader.ReadLineAsync(timeout.Token);
            if (string.IsNullOrWhiteSpace(response))
            {
                return Error("Revit закрыл канал без ответа. " + ChannelDiagnostics.Describe(endpoint));
            }

            using var document = JsonDocument.Parse(SanitizeNonFiniteNumbers(response));
            if (response.Contains("\"ok\":true") && updateRoutingState)
            {
                _stickyProcessId = endpoint.ProcessId;
                LearnDocumentPin(tool, document.RootElement, endpoint.ProcessId);
            }

            return document.RootElement.Clone();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // [ai-assisted] Квитанция таймаута: операция в Revit могла продолжить исполнение.
            // Статус сверяется через get_operation_status — повторная мутация вслепую может примениться дважды
            return TimeoutReceipt(requestId, timeoutSeconds, endpoint);
        }
        catch (System.Net.Sockets.SocketException exception)
        {
            return Error("Канал Revit недоступен: " + exception.Message + ". " + ChannelDiagnostics.Describe(endpoint));
        }
        catch (IOException exception)
        {
            return Error("Канал Revit оборвался: " + exception.Message + ". " + ChannelDiagnostics.Describe(endpoint));
        }
        catch (JsonException exception)
        {
            return Error("Ответ Revit не разобран как JSON: " + exception.Message);
        }
        catch (Exception exception)
        {
            return Error(tool + " завершился сбоем " + exception.GetType().Name + ": " + exception.Message);
        }
    }

    private static int ReadTimeoutSeconds(Dictionary<string, object?> arguments)
    {
        const int fallback = 180;
        if (!arguments.TryGetValue("timeoutSeconds", out var raw) || raw is null)
        {
            return fallback;
        }

        double value;
        try
        {
            value = Convert.ToDouble(raw);
        }
        catch (Exception)
        {
            return fallback;
        }

        return (int)Math.Min(Math.Max(value, 1), 900);
    }

    private static JsonElement TimeoutReceipt(string requestId, int timeoutSeconds, RevitEndpoint endpoint)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["ok"] = false,
            ["timedOut"] = true,
            ["operationId"] = requestId,
            ["error"] = "Revit не ответил за " + timeoutSeconds + " с. " + ChannelDiagnostics.Describe(endpoint),
            ["hint"] = "Операция могла продолжить выполняться в Revit после обрыва ожидания. " +
                       "НЕ повторяй мутацию вслепую — она может примениться дважды. " +
                       "Сверь финальный статус через get_operation_status с этим operationId."
        }));
        return document.RootElement.Clone();
    }

    private static void InjectDocumentPin(string tool, Dictionary<string, object?> arguments, int processId)
    {
        if (!s_mutatingTools.Contains(tool))
        {
            return;
        }

        if (s_documentPins.TryGetValue(processId, out var pin))
        {
            arguments["expectedDocumentHash"] = pin.Hash;
        }
    }

    private static void LearnDocumentPin(string tool, JsonElement response, int processId)
    {
        if (!s_mutatingTools.Contains(tool) || s_documentPins.ContainsKey(processId))
        {
            return;
        }

        if (response.ValueKind == JsonValueKind.Object &&
            response.TryGetProperty("document", out var info) &&
            info.ValueKind == JsonValueKind.Object &&
            info.TryGetProperty("hash", out var hash) &&
            hash.ValueKind == JsonValueKind.Number)
        {
            s_documentPins[processId] = new DocumentPin
            {
                Hash = hash.GetInt32(),
                Title = info.TryGetProperty("title", out var title) ? title.GetString() : null
            };
        }
    }

    private static string SanitizeNonFiniteNumbers(string json)
    {
        var builder = new StringBuilder(json.Length);
        var inString = false;
        var escaped = false;
        for (var index = 0; index < json.Length; index++)
        {
            var character = json[index];
            if (inString)
            {
                builder.Append(character);
                if (escaped)
                {
                    escaped = false;
                }
                else if (character == '\\')
                {
                    escaped = true;
                }
                else if (character == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (character == '"')
            {
                inString = true;
                builder.Append(character);
                continue;
            }

            var tokenLength = NonFiniteTokenLength(json, index);
            if (tokenLength > 0 && IsValueStart(builder) && IsTokenEnd(json, index + tokenLength))
            {
                builder.Append("null");
                index += tokenLength - 1;
                continue;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private static int NonFiniteTokenLength(string json, int index)
    {
        foreach (var token in new[] { "-Infinity", "Infinity", "NaN" })
        {
            if (index + token.Length <= json.Length &&
                string.CompareOrdinal(json, index, token, 0, token.Length) == 0)
            {
                return token.Length;
            }
        }

        return 0;
    }

    private static bool IsValueStart(StringBuilder builder)
    {
        for (var index = builder.Length - 1; index >= 0; index--)
        {
            var character = builder[index];
            if (char.IsWhiteSpace(character))
            {
                continue;
            }

            return character is ':' or '[' or ',';
        }

        return false;
    }

    private static bool IsTokenEnd(string json, int index)
    {
        return index >= json.Length || char.IsWhiteSpace(json[index]) || json[index] is ',' or ']' or '}';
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

    private sealed class DocumentPin
    {
        public int Hash { get; set; }

        public string? Title { get; set; }
    }
}
