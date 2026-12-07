// [ai-assisted]
using System;
using System.Diagnostics;
using Autodesk.Revit.UI;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Поднимает локальный канал вместе с Revit. Отдельная кнопка на ленте не нужна.
    /// </summary>
    public sealed class RevitMcpApplication : IExternalApplication
    {
        private RequestQueue _queue;
        private ChannelHost _host;
        private string _instancePath;

        /// <summary>
        /// Открывает канал на 127.0.0.1 и записывает файл с портом этой копии.
        /// </summary>
        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                DependencyResolve.Install();
                SaveOnClose.Attach(application);
                _queue = new RequestQueue();
                _queue.Open();
                _host = new ChannelHost(_queue);
                var port = _host.Start();
                _instancePath = InstanceFile.Write(Process.GetCurrentProcess().Id, RevitYear.Value, port);
                FileLog.Write("Канал открыт, год " + RevitYear.Value + ", порт " + port);
                return Result.Succeeded;
            }
            catch (Exception exception)
            {
                FileLog.Write(exception.ToString());
                TaskDialog.Show("Neuro MCP", "Канал MCP не запущен. " + exception.Message);
                return Result.Succeeded;
            }
        }

        /// <summary>
        /// Закрывает канал. Файл модели при этом не сохраняется отдельной командой плагина.
        /// </summary>
        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                _host?.Stop();
                InstanceFile.Delete(_instancePath);
            }
            catch (Exception exception)
            {
                FileLog.Write(exception.ToString());
            }

            return Result.Succeeded;
        }
    }
}
