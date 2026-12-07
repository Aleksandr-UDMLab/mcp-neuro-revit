// [ai-assisted]
using System;
using System.IO;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Временная папка и имена файлов для снимков Revit и интерфейса.
    /// </summary>
    internal static class ScreenshotFiles
    {
        public static string NormalizePngPath(string filePath, string prefix)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                var directory = Path.Combine(Path.GetTempPath(), "NeuroRevitMcp", "screenshots");
                Directory.CreateDirectory(directory);
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                return Path.Combine(directory, prefix + "-" + stamp + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
            }

            var fullPath = Path.GetFullPath(filePath);
            if (string.IsNullOrWhiteSpace(Path.GetExtension(fullPath)))
            {
                fullPath += ".png";
            }

            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            return fullPath;
        }
    }
}
