// [ai-assisted]
using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Autodesk.Revit.UI;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Очередь команд с потока сокета на внешнее событие Revit.
    /// Событие создаётся в OnStartup, вызов API с другого потока запрещён.
    /// </summary>
    internal sealed class RequestQueue : IExternalEventHandler
    {
        private readonly ConcurrentQueue<Pending> _pending = new ConcurrentQueue<Pending>();
        private ExternalEvent _event;

        public void Open()
        {
            _event = ExternalEvent.Create(this);
        }

        public string ExecuteLine(string line, TimeSpan timeout)
        {
            string directResponse;
            if (ToolDispatcher.TryRunWithoutRevitContext(line, out directResponse))
            {
                return directResponse;
            }

            var pending = new Pending(line);
            _pending.Enqueue(pending);
            var raised = _event.Raise();
            if (raised == ExternalEventRequest.Denied)
            {
                pending.Completed.TrySetResult(Replies.Fail(string.Empty, "Revit не принимает команды."));
            }

            if (!pending.Completed.Task.Wait(timeout))
            {
                throw new TimeoutException("Revit не ответил. Если открыто модальное окно, закройте его.");
            }

            return pending.Completed.Task.Result;
        }

        public void Execute(UIApplication application)
        {
            while (_pending.TryDequeue(out var pending))
            {
                if (pending.Completed.Task.IsCompleted)
                {
                    continue;
                }

                try
                {
                    pending.Completed.TrySetResult(ToolDispatcher.Run(application, pending.Line));
                }
                catch (Exception exception)
                {
                    pending.Completed.TrySetResult(Replies.Fail(string.Empty, exception.Message));
                }
            }

            if (!_pending.IsEmpty)
            {
                _event.Raise();
            }
        }

        public string GetName()
        {
            return "Neuro Revit MCP";
        }

        private sealed class Pending
        {
            public Pending(string line)
            {
                Line = line;
            }

            public string Line { get; }

            public TaskCompletionSource<string> Completed { get; } = new TaskCompletionSource<string>();
        }
    }
}
