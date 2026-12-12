// [ai-assisted]
using System;
using System.Collections.Concurrent;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Журнал последних операций: сервер по квитанции таймаута спрашивает финальный статус
    /// после того, как ответ в сокет уже не вернуть. Ответы на lookup идут прямо с потока
    /// сокета, минуя очередь на UI-поток, — иначе во время долгой операции статус было бы не узнать.
    /// </summary>
    internal static class OperationJournal
    {
        private const int MAX_ENTRIES = 200;

        private static readonly ConcurrentDictionary<string, Entry> s_entries = new ConcurrentDictionary<string, Entry>();
        private static readonly ConcurrentQueue<string> s_order = new ConcurrentQueue<string>();

        public static void MarkRunning(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return;
            }

            s_entries[id] = new Entry { Running = true };
            s_order.Enqueue(id);
            while (s_order.Count > MAX_ENTRIES && s_order.TryDequeue(out var stale))
            {
                s_entries.TryRemove(stale, out _);
            }
        }

        public static void Complete(string id, string response)
        {
            if (string.IsNullOrEmpty(id))
            {
                return;
            }

            s_entries[id] = new Entry { Running = false, Response = response };
        }

        public static string Answer(JsonValue arguments)
        {
            var operationId = arguments.GetString("operationId");
            if (string.IsNullOrEmpty(operationId))
            {
                return Replies.Fail(string.Empty, "Нужен operationId из квитанции таймаута.");
            }

            if (!s_entries.TryGetValue(operationId, out var entry))
            {
                var body = JsonValue.Object();
                body.Set("ok", JsonValue.FromBoolean(true));
                var result = JsonValue.Object();
                result.Set("status", JsonValue.String("unknown"));
                result.Set("hint", JsonValue.String(
                    "Операция с таким id не найдена: либо она не дошла до Revit, либо журнал уже вытеснен (хранится 200 последних)."));
                body.Set("result", result);
                body.Set("changes", Replies.EmptyChanges());
                return body.ToJson();
            }

            if (entry.Running)
            {
                var body = JsonValue.Object();
                body.Set("ok", JsonValue.FromBoolean(true));
                var result = JsonValue.Object();
                result.Set("status", JsonValue.String("running"));
                result.Set("hint", JsonValue.String("Операция ещё выполняется в Revit. Не повторяй мутацию — спроси статус позже."));
                body.Set("result", result);
                body.Set("changes", Replies.EmptyChanges());
                return body.ToJson();
            }

            // Завершённая операция: отдаём сохранённый исходный ответ как есть — в нём result/error и changes
            return entry.Response;
        }

        private sealed class Entry
        {
            public bool Running { get; set; }

            public string Response { get; set; }
        }
    }
}
