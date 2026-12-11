// [ai-assisted]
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

    /// <summary>
    /// Процесс Revit, который выбирается по умолчанию, когда год и номер процесса не заданы.
    /// </summary>
    public static int StickyProcessId => _stickyProcessId;

    /// <summary>
    /// Выполняет команду и возвращает ответ Revit как JSON.
    /// Любой сбой возвращается как ok:false с диагностикой — исключения наружу не уходят,
    /// чтобы клиент MCP не показывал пустое "An error occurred invoking".
    /// </summary>
    public async Task<JsonElement> CallAsync(
        string tool,
        Dictionary<string, object?> arguments,
        int? year,
        int? processId,
        CancellationToken cancellationToken)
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
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, endpoint.Port, timeout.Token);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true);
            writer.NewLine = "\n";
            writer.AutoFlush = true;
            var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["id"] = Guid.NewGuid().ToString("N"),
                ["tool"] = tool,
                ["arguments"] = arguments
            }, JsonOptions);
            await writer.WriteLineAsync(payload.AsMemory(), timeout.Token);
            var response = await reader.ReadLineAsync(timeout.Token);
            if (string.IsNullOrWhiteSpace(response))
            {
                return Error("Revit закрыл канал без ответа. " + ChannelDiagnostics.Describe(endpoint));
            }

            using var document = JsonDocument.Parse(SanitizeNonFiniteNumbers(response));
            if (response.Contains("\"ok\":true"))
            {
                _stickyProcessId = endpoint.ProcessId;
            }

            return document.RootElement.Clone();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Error("Revit не ответил за 3 минуты. " + ChannelDiagnostics.Describe(endpoint));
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
}
