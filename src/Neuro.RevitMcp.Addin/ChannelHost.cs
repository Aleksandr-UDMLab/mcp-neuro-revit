// [ai-assisted]
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Слушает только 127.0.0.1. Одна строка JSON на запрос, одна строка на ответ.
    /// </summary>
    internal sealed class ChannelHost
    {
        private readonly RequestQueue _queue;
        private TcpListener _listener;

        public ChannelHost(RequestQueue queue)
        {
            _queue = queue;
        }

        public int Start()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Task.Run((Action)AcceptLoop);
            return port;
        }

        public void Stop()
        {
            _listener?.Stop();
        }

        private void AcceptLoop()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                Task.Run(() => Serve(client));
            }
        }

        // [ai-assisted]
        private static bool IsRoutedToUiThread(string line)
        {
            try
            {
                var request = JsonValue.Parse(line);
                var tool = request.GetString("tool") ?? string.Empty;
                return tool is "ui_click" or "ui_toggle" or "ui_select" or "ui_set_value" or
                    "ui_scroll" or "ui_bring_into_view" or "ui_batch";
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 30000;
                    client.SendTimeout = 30000;
                    using (var stream = client.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true))
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, true))
                    {
                        writer.NewLine = "\n";
                        writer.AutoFlush = true;
                        var line = reader.ReadLine();
                        if (string.IsNullOrWhiteSpace(line))
                        {
                            writer.WriteLine(Replies.Fail(string.Empty, "Пустой запрос."));
                            return;
                        }

                        if (line.Length > 2_000_000)
                        {
                            writer.WriteLine(Replies.Fail(string.Empty, "Запрос длиннее 2 МБ."));
                            return;
                        }

                        // [ai-assisted] Мутирующие ui_* на выделенный поток: с UI-потока Revit
                        // InvokePattern дедлокится сам на себя; чтение остаётся на UI-потоке — оно быстрое
                        var response = IsRoutedToUiThread(line)
                            ? UiAutomationRunner.ExecuteLine(line, TimeSpan.FromMinutes(3))
                            : _queue.ExecuteLine(line, TimeSpan.FromMinutes(3));
                        writer.WriteLine(response);
                    }
                }
                catch (Exception exception)
                {
                    FileLog.Write("Сокет: " + exception.Message);
                }
            }
        }
    }
}
