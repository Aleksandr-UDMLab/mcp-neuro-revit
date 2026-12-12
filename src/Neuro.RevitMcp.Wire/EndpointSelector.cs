// [ai-assisted]
using System;
using System.Collections.Generic;
using System.Linq;

namespace Neuro.RevitMcp.Wire
{
    /// <summary>
    /// Запущенная копия Revit, которая уже открыла канал.
    /// </summary>
    public sealed class RevitEndpoint
    {
        /// <summary>
        /// Номер процесса Revit.
        /// </summary>
        public int ProcessId { get; set; }

        /// <summary>
        /// Год Revit.
        /// </summary>
        public int Year { get; set; }

        /// <summary>
        /// Порт на этом компьютере.
        /// </summary>
        public int Port { get; set; }

        /// <summary>
        /// Токен канала этой копии. Пусто у аддинов версии ниже 1.3 — они токен не проверяют.
        /// </summary>
        public string? Token { get; set; }
    }

    /// <summary>
    /// Выбор одной копии Revit из списка открытых каналов.
    /// </summary>
    public static class EndpointSelector
    {
        /// <summary>
        /// Выбирает одну копию. При нескольких копиях без года или номера процесса возвращает отказ.
        /// </summary>
        public static EndpointSelection Select(IReadOnlyList<RevitEndpoint> endpoints, int? year, int? processId)
        {
            if (endpoints is null)
            {
                throw new ArgumentNullException(nameof(endpoints));
            }

            var matches = endpoints.AsEnumerable();
            if (processId is not null)
            {
                matches = matches.Where(endpoint => endpoint.ProcessId == processId.Value);
            }

            if (year is not null)
            {
                matches = matches.Where(endpoint => endpoint.Year == year.Value);
            }

            var found = matches.ToList();
            if (found.Count == 1)
            {
                return EndpointSelection.Chosen(found[0]);
            }

            if (found.Count == 0)
            {
                return EndpointSelection.Rejected(endpoints.Count == 0
                    ? "Нет запущенного Revit с каналом MCP."
                    : "Нет Revit, который совпадает с указанным годом или процессом.");
            }

            return EndpointSelection.Rejected(
                "Открыто несколько Revit. Укажите год или номер процесса: " + Describe(found) + ".");
        }

        private static string Describe(IReadOnlyList<RevitEndpoint> endpoints)
        {
            return string.Join(", ", endpoints.Select(endpoint => endpoint.Year + " процесс " + endpoint.ProcessId));
        }
    }

    /// <summary>
    /// Результат выбора копии Revit.
    /// </summary>
    public sealed class EndpointSelection
    {
        private EndpointSelection(RevitEndpoint? endpoint, string? error)
        {
            Endpoint = endpoint;
            Error = error;
        }

        /// <summary>
        /// Выбранная копия. Пусто, если выбрать нельзя.
        /// </summary>
        public RevitEndpoint? Endpoint { get; }

        /// <summary>
        /// Текст отказа. Пусто, если копия выбрана.
        /// </summary>
        public string? Error { get; }

        /// <summary>
        /// Создаёт успешный выбор.
        /// </summary>
        public static EndpointSelection Chosen(RevitEndpoint endpoint)
        {
            if (endpoint is null)
            {
                throw new ArgumentNullException(nameof(endpoint));
            }

            return new EndpointSelection(endpoint, null);
        }

        /// <summary>
        /// Создаёт отказ.
        /// </summary>
        public static EndpointSelection Rejected(string error)
        {
            if (string.IsNullOrWhiteSpace(error))
            {
                throw new ArgumentException("Нужен текст отказа.", nameof(error));
            }

            return new EndpointSelection(null, error);
        }
    }
}
