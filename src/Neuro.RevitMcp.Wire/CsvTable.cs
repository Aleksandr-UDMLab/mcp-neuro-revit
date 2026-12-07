// [ai-assisted]
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Neuro.RevitMcp.Wire
{
    /// <summary>
    /// Разобранная CSV-таблица с заголовками.
    /// </summary>
    public sealed class CsvTable
    {
        private CsvTable(List<string> headers, List<Dictionary<string, string>> rows)
        {
            Headers = headers;
            Rows = rows.Select(row => (IReadOnlyDictionary<string, string>)row).ToList();
        }

        /// <summary>
        /// Имена колонок из первой строки.
        /// </summary>
        public IReadOnlyList<string> Headers { get; }

        /// <summary>
        /// Строки таблицы. Ключи приведены к нижнему регистру.
        /// </summary>
        public IReadOnlyList<IReadOnlyDictionary<string, string>> Rows { get; }

        /// <summary>
        /// Разбирает CSV с запятой, точкой с запятой или табуляцией. Поддерживаются кавычки и удвоенные кавычки.
        /// </summary>
        public static CsvTable Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new FormatException("CSV пустой.");
            }

            var records = ReadRecords(text);
            if (records.Count == 0)
            {
                throw new FormatException("CSV пустой.");
            }

            var headers = records[0].Select(header => header.Trim()).ToList();
            if (headers.Count == 0 || headers.All(string.IsNullOrWhiteSpace))
            {
                throw new FormatException("В первой строке CSV должны быть заголовки.");
            }

            var rows = new List<Dictionary<string, string>>();
            for (var recordIndex = 1; recordIndex < records.Count; recordIndex++)
            {
                var record = records[recordIndex];
                if (record.All(string.IsNullOrWhiteSpace))
                {
                    continue;
                }

                if (record.Count != headers.Count)
                {
                    throw new FormatException(
                        "Строка CSV " + (recordIndex + 1) + " содержит " + record.Count + " колонок вместо " + headers.Count + ".");
                }

                var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (var columnIndex = 0; columnIndex < headers.Count; columnIndex++)
                {
                    row[headers[columnIndex]] = record[columnIndex].Trim();
                }

                rows.Add(row);
            }

            return new CsvTable(headers, rows);
        }

        /// <summary>
        /// Возвращает первое непустое значение по нескольким возможным именам колонки.
        /// </summary>
        public static string Value(IReadOnlyDictionary<string, string> row, params string[] names)
        {
            foreach (var name in names)
            {
                if (row.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }

            return string.Empty;
        }

        private static List<List<string>> ReadRecords(string text)
        {
            var records = new List<List<string>>();
            var record = new List<string>();
            var field = new StringBuilder();
            var quoted = false;
            var index = 0;
            var delimiter = DetectDelimiter(text);
            while (index < text.Length)
            {
                var current = text[index];
                if (quoted)
                {
                    if (current == '"')
                    {
                        if (index + 1 < text.Length && text[index + 1] == '"')
                        {
                            field.Append('"');
                            index += 2;
                            continue;
                        }

                        quoted = false;
                        index++;
                        continue;
                    }

                    field.Append(current);
                    index++;
                    continue;
                }

                if (current == '"')
                {
                    quoted = true;
                    index++;
                    continue;
                }

                if (current == delimiter)
                {
                    record.Add(field.ToString());
                    field.Clear();
                    index++;
                    continue;
                }

                if (current == '\r' || current == '\n')
                {
                    record.Add(field.ToString());
                    field.Clear();
                    records.Add(record);
                    record = new List<string>();
                    if (current == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                    {
                        index += 2;
                    }
                    else
                    {
                        index++;
                    }

                    continue;
                }

                field.Append(current);
                index++;
            }

            if (quoted)
            {
                throw new FormatException("В CSV не закрыты кавычки.");
            }

            if (field.Length > 0 || record.Count > 0)
            {
                record.Add(field.ToString());
                records.Add(record);
            }

            return records;
        }

        private static char DetectDelimiter(string text)
        {
            var firstLine = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
            var semicolons = firstLine.Count(character => character == ';');
            var commas = firstLine.Count(character => character == ',');
            var tabs = firstLine.Count(character => character == '\t');
            if (tabs >= semicolons && tabs >= commas && tabs > 0)
            {
                return '\t';
            }

            return semicolons >= commas && semicolons > 0 ? ';' : ',';
        }
    }
}
