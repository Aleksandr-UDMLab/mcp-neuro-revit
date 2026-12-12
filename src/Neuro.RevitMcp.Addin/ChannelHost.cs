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
    /// Каждый запрос обязан нести токен этой копии — иначе любой локальный процесс
    /// мог бы исполнять код внутри модели.
    /// </summary>
    internal sealed class ChannelHost
    {
        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(3);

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

                        writer.WriteLine(Execute(line));
                    }
                }
                catch (Exception exception)
                {
                    FileLog.Write("Сокет: " + exception.Message);
                }
            }
        }

        // [ai-assisted] Разбор запроса один раз: токен, маршрутизация, бюджет ожидания
        private string Execute(string line)
        {
            JsonValue request;
            try
            {
                request = JsonValue.Parse(line);
            }
            catch (FormatException exception)
            {
                return Replies.Fail(string.Empty, exception.Message);
            }

            var token = request.GetString("token");
            if (!string.Equals(token, ChannelToken.Value, StringComparison.Ordinal))
            {
                return Replies.Fail(
                    request.GetString("id") ?? string.Empty,
                    "Запрос без действительного токена канала. Обновите MCP-сервер до версии 1.3+ — токен берётся из файла инстанса.");
            }

            var tool = request.GetString("tool") ?? string.Empty;
            var arguments = request.Get("arguments") ?? JsonValue.Object();

            // Статус операции отвечаем прямо с этого потока: журнал в памяти, очередь на UI-поток
            // во время долгой операции занята — через неё статус было бы не узнать
            if (tool == "get_operation_status")
            {
                return OperationJournal.Answer(arguments);
            }

            // Бюджет ожидания: сервер передаёт timeoutSeconds вызова; ждём чуть дольше него,
            // чтобы квитанцию таймаута формировал сервер, а не обрыв канала с этой стороны
            var timeoutSeconds = request.GetDouble("timeoutSeconds");
            var timeout = timeoutSeconds is null
                ? DefaultTimeout
                : TimeSpan.FromSeconds(Math.Min(Math.Max(timeoutSeconds.Value, 1), 900)) + TimeSpan.FromSeconds(30);

            // Мутирующие ui_* на выделенный поток: с UI-потока Revit
            // InvokePattern дедлокится сам на себя; чтение остаётся на UI-потоке — оно быстрое
            return IsRoutedToUiThread(tool)
                ? UiAutomationRunner.ExecuteLine(line, timeout)
                : _queue.ExecuteLine(line, timeout);
        }

        private static bool IsRoutedToUiThread(string tool)
        {
            return tool is "ui_click" or "ui_toggle" or "ui_select" or "ui_set_value" or
                "ui_scroll" or "ui_bring_into_view" or "ui_batch";
        }
    }
}
