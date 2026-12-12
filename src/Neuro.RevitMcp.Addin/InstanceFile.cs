// [ai-assisted]
using System;
using System.IO;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Файл, по которому сервер MCP находит порт этой копии Revit.
    /// </summary>
    internal static class InstanceFile
    {
        public static string Write(int processId, int year, int port)
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Neuro",
                "RevitMcp",
                "instances");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, processId + ".json");
            var body = JsonValue.Object();
            body.Set("processId", JsonValue.FromNumber(processId));
            body.Set("year", JsonValue.FromNumber(year));
            body.Set("port", JsonValue.FromNumber(port));
            body.Set("token", JsonValue.String(ChannelToken.Value));
            File.WriteAllText(path, body.ToJson());
            return path;
        }

        public static void Delete(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }

            File.Delete(path);
        }
    }
}
