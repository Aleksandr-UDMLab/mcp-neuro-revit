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

    /// <summary>
    /// Выполняет команду и возвращает ответ Revit как JSON.
    /// </summary>
    public async Task<JsonElement> CallAsync(
        string tool,
        Dictionary<string, object?> arguments,
        int? year,
        int? processId,
        CancellationToken cancellationToken)
    {
        var selection = EndpointSelector.Select(RevitCatalog.Alive(), year, processId);
        if (selection.Endpoint is null)
        {
            return Error(selection.Error ?? "Revit не выбран.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, selection.Endpoint.Port, timeout.Token);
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
            return Error("Revit закрыл канал без ответа.");
        }

        using var document = JsonDocument.Parse(SanitizeNonFiniteNumbers(response));
        return document.RootElement.Clone();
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
