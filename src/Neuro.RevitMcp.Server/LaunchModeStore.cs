// [ai-assisted]
using System.Text;
using System.Text.Json;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Хранит режим запуска Revit, выбранный один раз при установке.
/// </summary>
public static class LaunchModeStore
{
    /// <summary>
    /// Путь к сохранённому выбору: полный Revit или Viewer.
    /// </summary>
    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Neuro",
        "RevitMcp",
        "launch.json");

    /// <summary>
    /// Возвращает true, если сохранён режим Viewer. Без файла это полный Revit.
    /// </summary>
    public static bool ReadViewer()
    {
        if (!File.Exists(FilePath))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(FilePath));
            if (document.RootElement.TryGetProperty("viewer", out var viewer) &&
                viewer.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return viewer.GetBoolean();
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return false;
    }

    /// <summary>
    /// Записывает режим следующих запусков. Уже открытый Revit не трогает.
    /// </summary>
    public static void Write(bool viewer)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = "{\n  \"viewer\": " + (viewer ? "true" : "false") + "\n}\n";
        File.WriteAllText(FilePath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
