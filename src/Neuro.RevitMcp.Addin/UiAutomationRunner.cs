// [ai-assisted]
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Выполняет мутирующие UI Automation команды на выделенном потоке вне UI-потока Revit.
    /// InvokePattern/Select с потока Revit дедлокатся: UIA маршалит вызов на поток владельца контрола,
    /// а это тот же самый поток, который ждёт завершения. С рабочего потока маршалинг уходит
    /// на свободный UI-поток Revit и завершается нормально.
    /// </summary>
    internal static class UiAutomationRunner
    {
        private static readonly BlockingCollection<Pending> Queue = new BlockingCollection<Pending>();
        private static readonly object Sync = new object();
        private static Thread _thread;

        public static string ExecuteLine(string line, TimeSpan timeout)
        {
            EnsureThread();
            var pending = new Pending(line);
            Queue.Add(pending);
            if (!pending.Completed.Task.Wait(timeout))
            {
                throw new TimeoutException("UI Automation поток не ответил за " + timeout.TotalMinutes + " мин.");
            }

            return pending.Completed.Task.Result;
        }

        private static void EnsureThread()
        {
            lock (Sync)
            {
                if (_thread is { IsAlive: true })
                {
                    return;
                }

                _thread = new Thread(Loop)
                {
                    IsBackground = true,
                    Name = "Neuro.RevitMcp.UiAutomation"
                };
                _thread.Start();
            }
        }

        private static void Loop()
        {
            foreach (var pending in Queue.GetConsumingEnumerable())
            {
                try
                {
                    pending.Completed.TrySetResult(ToolDispatcher.RunUiAutomation(pending.Line));
                }
                catch (Exception exception)
                {
                    FileLog.Write("ui-runner " + exception);
                    pending.Completed.TrySetResult(Replies.Fail(string.Empty, exception.Message));
                }
            }
        }

        private sealed class Pending
        {
            public Pending(string line)
            {
                Line = line;
            }

            public string Line { get; }

            public TaskCompletionSource<string> Completed { get; } =
                new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
