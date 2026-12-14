// [ai-assisted]
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Типовые массовые операции с моделью. По умолчанию они работают как dry-run.
    /// </summary>
    internal static class BatchTools
    {
        private const int MaxParameterRows = 1000;
        private const int MaxSheetRows = 500;

        public static JsonValue SetParameters(UIApplication application, JsonValue arguments)
        {
            var document = RequireDocument(application);
            var dryRun = arguments.GetBoolean("dryRun") ?? true;
            if (!dryRun)
            {
                WriteTools.EnsureWritable();
            }

            var rows = ReadParameterRows(arguments);
            if (rows.Count > MaxParameterRows)
            {
                throw new InvalidOperationException("Слишком много строк. Максимум для batch_set_parameters: " + MaxParameterRows + ".");
            }

            var results = JsonValue.Array();
            var okCount = 0;
            var errorCount = 0;
            if (dryRun)
            {
                foreach (var row in rows)
                {
                    var result = ValidateParameterRow(document, row);
                    CountResult(result, ref okCount, ref errorCount);
                    results.Add(result);
                }
            }
            else
            {
                using (var transaction = new Transaction(document, "MCP batch set parameters"))
                {
                    transaction.Start();
                    try
                    {
                        foreach (var row in rows)
                        {
                            var result = ApplyParameterRow(document, row);
                            CountResult(result, ref okCount, ref errorCount);
                            results.Add(result);
                        }

                        transaction.Commit();
                    }
                    catch
                    {
                        if (transaction.HasStarted() && !transaction.HasEnded())
                        {
                            transaction.RollBack();
                        }

                        throw;
                    }
                }
            }

            var body = JsonValue.Object();
            body.Set("dryRun", JsonValue.FromBoolean(dryRun));
            body.Set("rowCount", JsonValue.FromNumber(rows.Count));
            body.Set("okCount", JsonValue.FromNumber(okCount));
            body.Set("errorCount", JsonValue.FromNumber(errorCount));
            body.Set("results", results);
            return body;
        }

        public static JsonValue CreateSheets(UIApplication application, JsonValue arguments)
        {
            var document = RequireDocument(application);
            var dryRun = arguments.GetBoolean("dryRun") ?? true;
            if (!dryRun)
            {
                WriteTools.EnsureWritable();
            }

            var rows = ReadSheetRows(arguments);
            if (rows.Count > MaxSheetRows)
            {
                throw new InvalidOperationException("Слишком много строк. Максимум для batch_create_sheets: " + MaxSheetRows + ".");
            }

            var existingNumbers = ExistingSheetNumbers(document);
            var titleBlocks = TitleBlocks(document).ToList();
            var inputNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = JsonValue.Array();
            var okCount = 0;
            var errorCount = 0;

            if (dryRun)
            {
                foreach (var row in rows)
                {
                    var result = ValidateSheetRow(row, existingNumbers, inputNumbers, titleBlocks);
                    CountResult(result, ref okCount, ref errorCount);
                    results.Add(result);
                }
            }
            else
            {
                using (var transaction = new Transaction(document, "MCP batch create sheets"))
                {
                    transaction.Start();
                    try
                    {
                        foreach (var row in rows)
                        {
                            var result = CreateSheetRow(document, row, existingNumbers, inputNumbers, titleBlocks);
                            CountResult(result, ref okCount, ref errorCount);
                            results.Add(result);
                        }

                        transaction.Commit();
                    }
                    catch
                    {
                        if (transaction.HasStarted() && !transaction.HasEnded())
                        {
                            transaction.RollBack();
                        }

                        throw;
                    }
                }
            }

            var body = JsonValue.Object();
            body.Set("dryRun", JsonValue.FromBoolean(dryRun));
            body.Set("rowCount", JsonValue.FromNumber(rows.Count));
            body.Set("okCount", JsonValue.FromNumber(okCount));
            body.Set("errorCount", JsonValue.FromNumber(errorCount));
            body.Set("results", results);
            return body;
        }

        private static JsonValue ValidateParameterRow(Document document, ParameterRow row)
        {
            Element element;
            Parameter parameter;
            string error;
            if (!TryFindParameterTarget(document, row, out element, out parameter, out error))
            {
                return ParameterResult(row, "error", error, null, null);
            }

            return ParameterResult(row, "dry-run", "Параметр найден и доступен для записи.", element, parameter);
        }

        private static JsonValue ApplyParameterRow(Document document, ParameterRow row)
        {
            Element element;
            Parameter parameter;
            string error;
            if (!TryFindParameterTarget(document, row, out element, out parameter, out error))
            {
                return ParameterResult(row, "error", error, null, null);
            }

            var oldValue = ParameterText(parameter);
            try
            {
                bool written;
                if (row.UseValueString && parameter.StorageType != StorageType.String)
                {
                    // [ai-assisted] SetValueString only parses measurable values; for String storage it always returns false
                    written = parameter.SetValueString(row.Value);
                }
                else
                {
                    written = SetTypedParameter(parameter, row.Value);
                }

                if (!written)
                {
                    return ParameterResult(row, "error", "Revit не принял значение.", element, parameter, oldValue);
                }

                return ParameterResult(row, "written", "Значение записано.", element, parameter, oldValue);
            }
            catch (Exception exception)
            {
                return ParameterResult(row, "error", exception.Message, element, parameter, oldValue);
            }
        }

        private static bool TryFindParameterTarget(
            Document document,
            ParameterRow row,
            out Element element,
            out Parameter parameter,
            out string error)
        {
            element = null;
            parameter = null;
            error = null;
            element = document.GetElement(ElementIds.FromNumber(row.ElementId));
            if (element is null)
            {
                error = "Элемент " + row.ElementId + " не найден.";
                return false;
            }

            if (!string.Equals(row.Target, "type", StringComparison.OrdinalIgnoreCase) &&
                element.GroupId is not null &&
                element.GroupId != ElementId.InvalidElementId)
            {
                error = "Элемент входит в группу. Сначала разгруппируйте его; MCP массово группы не разбирает.";
                return false;
            }

            var target = element;
            if (string.Equals(row.Target, "type", StringComparison.OrdinalIgnoreCase))
            {
                target = document.GetElement(element.GetTypeId());
                if (target is null)
                {
                    error = "У элемента нет типа для записи параметра.";
                    return false;
                }
            }

            parameter = FindParameter(target, row.ParameterName);
            if (parameter is null)
            {
                error = "Параметр '" + row.ParameterName + "' не найден.";
                return false;
            }

            if (parameter.IsReadOnly)
            {
                error = "Параметр '" + row.ParameterName + "' только для чтения.";
                return false;
            }

            return true;
        }

        private static Parameter FindParameter(Element element, string nameOrGuid)
        {
            var parameter = element.LookupParameter(nameOrGuid);
            if (parameter is not null)
            {
                return parameter;
            }

            foreach (Parameter candidate in element.Parameters)
            {
                if (string.Equals(candidate.Definition?.Name, nameOrGuid, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }

                Guid guid;
                if (candidate.IsShared && Guid.TryParse(nameOrGuid, out guid) && candidate.GUID == guid)
                {
                    return candidate;
                }
            }

            return null;
        }

        private static bool SetTypedParameter(Parameter parameter, string value)
        {
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    return parameter.Set(value);
                case StorageType.Integer:
                    if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
                    {
                        return parameter.Set(1);
                    }

                    if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
                    {
                        return parameter.Set(0);
                    }

                    return parameter.Set(int.Parse(value, CultureInfo.InvariantCulture));
                case StorageType.Double:
                    return parameter.Set(double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture));
                case StorageType.ElementId:
                    return parameter.Set(ElementIds.FromNumber(long.Parse(value, CultureInfo.InvariantCulture)));
                default:
                    throw new InvalidOperationException("Неизвестный StorageType параметра.");
            }
        }

        private static JsonValue ParameterResult(
            ParameterRow row,
            string status,
            string message,
            Element element,
            Parameter parameter,
            string oldValue = null)
        {
            var body = JsonValue.Object();
            body.Set("row", JsonValue.FromNumber(row.RowNumber));
            body.Set("elementId", JsonValue.String(row.ElementId.ToString(CultureInfo.InvariantCulture)));
            body.Set("parameter", JsonValue.String(row.ParameterName));
            body.Set("target", JsonValue.String(row.Target));
            body.Set("status", JsonValue.String(status));
            body.Set("message", JsonValue.String(message ?? string.Empty));
            if (element is not null)
            {
                body.Set("elementName", JsonValue.String(element.Name ?? string.Empty));
            }

            if (parameter is not null)
            {
                body.Set("storageType", JsonValue.String(parameter.StorageType.ToString()));
                body.Set("currentValue", JsonValue.String(ParameterText(parameter)));
            }

            if (oldValue is not null)
            {
                body.Set("oldValue", JsonValue.String(oldValue));
            }

            return body;
        }

        private static string ParameterText(Parameter parameter)
        {
            try
            {
                var value = parameter.AsValueString();
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }

                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        return parameter.AsString() ?? string.Empty;
                    case StorageType.Integer:
                        return parameter.AsInteger().ToString(CultureInfo.InvariantCulture);
                    case StorageType.Double:
                        return parameter.AsDouble().ToString("G17", CultureInfo.InvariantCulture);
                    case StorageType.ElementId:
                        return ElementIds.ToNumber(parameter.AsElementId()).ToString(CultureInfo.InvariantCulture);
                    default:
                        return string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static List<ParameterRow> ReadParameterRows(JsonValue arguments)
        {
            var rows = new List<ParameterRow>();
            var updates = arguments.Get("updates");
            if (updates?.Items is not null)
            {
                var rowNumber = 0;
                foreach (var item in updates.Items)
                {
                    rowNumber++;
                    rows.Add(new ParameterRow
                    {
                        RowNumber = rowNumber,
                        ElementId = ReadRequiredInt64(item, "elementId"),
                        ParameterName = ReadRequiredString(item, "parameter", "parameterName", "name"),
                        Value = ReadRequiredValue(item, "value"),
                        Target = item.GetString("target") ?? "instance",
                        UseValueString = item.GetBoolean("useValueString") ?? true
                    });
                }
            }

            var csv = arguments.GetString("csv");
            if (!string.IsNullOrWhiteSpace(csv))
            {
                var table = CsvTable.Parse(csv);
                var rowNumber = rows.Count;
                foreach (var csvRow in table.Rows)
                {
                    rowNumber++;
                    var elementId = CsvTable.Value(csvRow, "elementid", "id", "element");
                    var parameter = CsvTable.Value(csvRow, "parameter", "parametername", "name");
                    var value = CsvTable.Value(csvRow, "value", "значение");
                    if (string.IsNullOrWhiteSpace(elementId) || string.IsNullOrWhiteSpace(parameter))
                    {
                        throw new InvalidOperationException("CSV batch_set_parameters требует колонки elementId, parameter, value.");
                    }

                    rows.Add(new ParameterRow
                    {
                        RowNumber = rowNumber,
                        ElementId = ParseInt64(elementId, "elementId"),
                        ParameterName = parameter,
                        Value = value,
                        Target = CsvTable.Value(csvRow, "target") is var target && !string.IsNullOrWhiteSpace(target) ? target : "instance",
                        UseValueString = !string.Equals(CsvTable.Value(csvRow, "usevaluestring"), "false", StringComparison.OrdinalIgnoreCase)
                    });
                }
            }

            if (rows.Count == 0)
            {
                throw new InvalidOperationException("Нужен массив updates или CSV с колонками elementId, parameter, value.");
            }

            return rows;
        }

        private static JsonValue ValidateSheetRow(
            SheetRow row,
            HashSet<string> existingNumbers,
            HashSet<string> inputNumbers,
            List<FamilySymbol> titleBlocks)
        {
            string error;
            FamilySymbol titleBlock;
            return ValidateSheetInput(row, existingNumbers, inputNumbers, titleBlocks, out titleBlock, out error)
                ? SheetResult(row, "dry-run", "Строка готова к созданию листа.", null)
                : SheetResult(row, "error", error, null);
        }

        private static JsonValue CreateSheetRow(
            Document document,
            SheetRow row,
            HashSet<string> existingNumbers,
            HashSet<string> inputNumbers,
            List<FamilySymbol> titleBlocks)
        {
            string error;
            FamilySymbol titleBlock;
            if (!ValidateSheetInput(row, existingNumbers, inputNumbers, titleBlocks, out titleBlock, out error))
            {
                return SheetResult(row, "error", error, null);
            }

            ViewSheet sheet = null;
            try
            {
                if (titleBlock is not null && !titleBlock.IsActive)
                {
                    titleBlock.Activate();
                }

                sheet = ViewSheet.Create(document, titleBlock?.Id ?? ElementId.InvalidElementId);
                sheet.SheetNumber = row.Number;
                sheet.Name = row.Name;
                existingNumbers.Add(row.Number);
                return SheetResult(row, "created", "Лист создан.", sheet);
            }
            catch (Exception exception)
            {
                try
                {
                    if (sheet is not null)
                    {
                        document.Delete(sheet.Id);
                    }
                }
                catch
                {
                    // Ошибка создания важнее ошибки очистки частично созданного листа.
                }

                return SheetResult(row, "error", exception.Message, null);
            }
        }

        private static bool ValidateSheetInput(
            SheetRow row,
            HashSet<string> existingNumbers,
            HashSet<string> inputNumbers,
            List<FamilySymbol> titleBlocks,
            out FamilySymbol titleBlock,
            out string error)
        {
            titleBlock = null;
            error = null;
            if (string.IsNullOrWhiteSpace(row.Number))
            {
                error = "Номер листа пустой.";
                return false;
            }

            if (existingNumbers.Contains(row.Number))
            {
                error = "Лист с номером '" + row.Number + "' уже есть в модели.";
                return false;
            }

            if (!inputNumbers.Add(row.Number))
            {
                error = "Номер '" + row.Number + "' повторяется внутри CSV.";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(row.TitleBlock))
            {
                titleBlock = FindTitleBlock(titleBlocks, row.TitleBlock);
                if (titleBlock is null)
                {
                    error = "Основная надпись '" + row.TitleBlock + "' не найдена.";
                    return false;
                }
            }

            return true;
        }

        private static FamilySymbol FindTitleBlock(List<FamilySymbol> titleBlocks, string text)
        {
            return titleBlocks.FirstOrDefault(symbol =>
                string.Equals(symbol.Name, text, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(symbol.Family?.Name, text, StringComparison.OrdinalIgnoreCase) ||
                string.Equals((symbol.Family?.Name ?? string.Empty) + ": " + symbol.Name, text, StringComparison.OrdinalIgnoreCase) ||
                string.Equals((symbol.Family?.Name ?? string.Empty) + " - " + symbol.Name, text, StringComparison.OrdinalIgnoreCase));
        }

        private static HashSet<string> ExistingSheetNumbers(Document document)
        {
            return new HashSet<string>(
                new FilteredElementCollector(document)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .Select(sheet => sheet.SheetNumber)
                    .Where(number => !string.IsNullOrWhiteSpace(number)),
                StringComparer.OrdinalIgnoreCase);
        }

        private static IEnumerable<FamilySymbol> TitleBlocks(Document document)
        {
            return new FilteredElementCollector(document)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .Cast<FamilySymbol>();
        }

        private static JsonValue SheetResult(SheetRow row, string status, string message, ViewSheet sheet)
        {
            var body = JsonValue.Object();
            body.Set("row", JsonValue.FromNumber(row.RowNumber));
            body.Set("sheetNumber", JsonValue.String(row.Number ?? string.Empty));
            body.Set("sheetName", JsonValue.String(row.Name ?? string.Empty));
            body.Set("titleBlock", JsonValue.String(row.TitleBlock ?? string.Empty));
            body.Set("status", JsonValue.String(status));
            body.Set("message", JsonValue.String(message ?? string.Empty));
            if (sheet is not null)
            {
                body.Set("sheetId", JsonValue.String(ElementIds.ToNumber(sheet.Id).ToString(CultureInfo.InvariantCulture)));
            }

            return body;
        }

        private static List<SheetRow> ReadSheetRows(JsonValue arguments)
        {
            var rows = new List<SheetRow>();
            var sheets = arguments.Get("sheets");
            if (sheets?.Items is not null)
            {
                var rowNumber = 0;
                foreach (var item in sheets.Items)
                {
                    rowNumber++;
                    rows.Add(new SheetRow
                    {
                        RowNumber = rowNumber,
                        Number = ReadRequiredString(item, "sheetNumber", "number"),
                        Name = item.GetString("sheetName") ?? item.GetString("name") ?? string.Empty,
                        TitleBlock = item.GetString("titleBlock") ?? item.GetString("titleBlockName") ?? string.Empty
                    });
                }
            }

            var csv = arguments.GetString("csv");
            if (!string.IsNullOrWhiteSpace(csv))
            {
                var table = CsvTable.Parse(csv);
                var rowNumber = rows.Count;
                foreach (var csvRow in table.Rows)
                {
                    rowNumber++;
                    rows.Add(new SheetRow
                    {
                        RowNumber = rowNumber,
                        Number = CsvTable.Value(csvRow, "sheetnumber", "number", "номер"),
                        Name = CsvTable.Value(csvRow, "sheetname", "name", "имя"),
                        TitleBlock = CsvTable.Value(csvRow, "titleblock", "titleblockname", "основнаянадпись")
                    });
                }
            }

            if (rows.Count == 0)
            {
                throw new InvalidOperationException("Нужен массив sheets или CSV с колонками sheetNumber, sheetName, titleBlock.");
            }

            return rows;
        }

        private static void CountResult(JsonValue result, ref int okCount, ref int errorCount)
        {
            var status = result.GetString("status") ?? string.Empty;
            if (status == "error")
            {
                errorCount++;
            }
            else
            {
                okCount++;
            }
        }

        private static string ReadRequiredString(JsonValue item, params string[] names)
        {
            foreach (var name in names)
            {
                var value = item.Get(name);
                if (value is null)
                {
                    continue;
                }

                if (value.Kind == JsonKind.String && !string.IsNullOrWhiteSpace(value.Text))
                {
                    return value.Text;
                }

                if (value.Kind == JsonKind.Number)
                {
                    return value.Number.ToString(CultureInfo.InvariantCulture);
                }

                if (value.Kind == JsonKind.Boolean)
                {
                    return value.Flag ? "true" : "false";
                }
            }

            throw new InvalidOperationException("Нужно поле " + names[0] + ".");
        }

        private static string ReadRequiredValue(JsonValue item, params string[] names)
        {
            foreach (var name in names)
            {
                var value = item.Get(name);
                if (value is null)
                {
                    continue;
                }

                if (value.Kind == JsonKind.String)
                {
                    return value.Text ?? string.Empty;
                }

                if (value.Kind == JsonKind.Number)
                {
                    return value.Number.ToString(CultureInfo.InvariantCulture);
                }

                if (value.Kind == JsonKind.Boolean)
                {
                    return value.Flag ? "true" : "false";
                }
            }

            throw new InvalidOperationException("Нужно поле " + names[0] + ".");
        }

        private static long ReadRequiredInt64(JsonValue item, string name)
        {
            var value = ReadRequiredString(item, name);
            return ParseInt64(value, name);
        }

        private static long ParseInt64(string value, string name)
        {
            long number;
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            {
                throw new InvalidOperationException("Поле " + name + " должно быть целым числом.");
            }

            return number;
        }

        private static Document RequireDocument(UIApplication application)
        {
            var document = application.ActiveUIDocument?.Document;
            if (document is null)
            {
                throw new InvalidOperationException("В Revit нет открытого проекта.");
            }

            return document;
        }

        private sealed class ParameterRow
        {
            public int RowNumber { get; set; }

            public long ElementId { get; set; }

            public string ParameterName { get; set; }

            public string Value { get; set; }

            public string Target { get; set; }

            public bool UseValueString { get; set; }
        }

        private sealed class SheetRow
        {
            public int RowNumber { get; set; }

            public string Number { get; set; }

            public string Name { get; set; }

            public string TitleBlock { get; set; }
        }
    }
}
