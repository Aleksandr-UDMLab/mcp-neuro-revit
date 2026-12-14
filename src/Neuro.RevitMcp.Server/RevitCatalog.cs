// [ai-assisted]
using System.Diagnostics;
using System.Text.Json;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Читает файлы каналов, которые плагин пишет при старте Revit.
/// </summary>
public static class RevitCatalog
{
    /// <summary>
    /// Возвращает копии Revit, чей процесс ещё жив.
    /// </summary>
    public static IReadOnlyList<RevitEndpoint> Alive()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Neuro",
            "RevitMcp",
            "instances");
        if (!Directory.Exists(folder))
        {
            return Array.Empty<RevitEndpoint>();
        }

        var endpoints = new List<RevitEndpoint>();
        foreach (var file in Directory.GetFiles(folder, "*.json"))
        {
            RevitEndpoint? endpoint;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                var root = document.RootElement;
                endpoint = new RevitEndpoint
                {
                    ProcessId = root.GetProperty("processId").GetInt32(),
                    Year = root.GetProperty("year").GetInt32(),
                    Port = root.GetProperty("port").GetInt32(),
                    Token = root.TryGetProperty("token", out var token) ? token.GetString() : null
                };
            }
            catch (Exception exception) when (exception is JsonException or IOException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                continue;
            }

            if (!IsRevitProcess(endpoint.ProcessId))
            {
                TryDelete(file);
                continue;
            }

            endpoints.Add(endpoint);
        }

        return endpoints;
    }

    private static bool IsRevitProcess(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited && process.ProcessName.Equals("Revit", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (IOException)
        {
            // Чужой процесс может ещё держать файл объявления.
        }
    }
}
