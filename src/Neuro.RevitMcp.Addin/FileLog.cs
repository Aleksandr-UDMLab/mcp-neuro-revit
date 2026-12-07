// [ai-assisted]
using System;
using System.IO;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Журнал плагина. Ошибки не показываются пользователю стеком.
    /// </summary>
    internal static class FileLog
    {
        private static readonly object Gate = new object();

        public static void Write(string message)
        {
            try
            {
                var folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Neuro",
                    "RevitMcp",
                    "logs");
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, "addin.log");
                var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine;
                lock (Gate)
                {
                    File.AppendAllText(path, line);
                }
            }
            catch (IOException)
            {
                // Журнал не должен ронять Revit, если файл занят.
            }
        }
    }
}
