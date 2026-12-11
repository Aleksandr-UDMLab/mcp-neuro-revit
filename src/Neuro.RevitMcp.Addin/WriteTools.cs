// [ai-assisted]
using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Команды, которые меняют модель. Мост свою транзакцию не открывает, кроме удаления по id.
    /// </summary>
    internal static class WriteTools
    {
        public static JsonValue Delete(UIApplication application, JsonValue arguments)
        {
            EnsureWritable();
            var document = ReadToolsDocument(application);
            var ids = new List<ElementId>();
            var array = arguments.Get("elementIds");
            if (array?.Items is null || array.Items.Count == 0)
            {
                throw new InvalidOperationException("Нужен список elementIds.");
            }

            foreach (var item in array.Items)
            {
                ids.Add(ElementIds.FromNumber(ReadId(item)));
            }

            using (var transaction = new Transaction(document, "Удаление элементов проверки"))
            {
                transaction.Start();
                try
                {
                    document.Delete(ids);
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

            var body = JsonValue.Object();
            body.Set("deleted", JsonValue.FromNumber(ids.Count));
            return body;
        }

        public static JsonValue SetReadOnly(JsonValue arguments)
        {
            var enabled = arguments.GetBoolean("enabled");
            if (enabled is null)
            {
                throw new InvalidOperationException("Нужно поле enabled: true или false.");
            }

            AccessMode.ReadOnly = enabled.Value;
            var body = JsonValue.Object();
            body.Set("readOnly", JsonValue.FromBoolean(AccessMode.ReadOnly));
            return body;
        }

        public static JsonValue RunCode(UIApplication application, JsonValue arguments, Document document)
        {
            EnsureWritable();
            var code = arguments.GetString("code");
            var codeFilePath = arguments.GetString("codeFilePath");
            // [ai-assisted] Длинный код удобнее передавать файлом — не ломается экранирование JSON
            if (!string.IsNullOrWhiteSpace(codeFilePath))
            {
                if (!System.IO.File.Exists(codeFilePath))
                {
                    throw new InvalidOperationException("Файл с кодом не найден: " + codeFilePath);
                }

                code = System.IO.File.ReadAllText(codeFilePath);
            }

            if (string.IsNullOrWhiteSpace(code))
            {
                throw new InvalidOperationException("Нужен текст code или codeFilePath.");
            }

            return CodeRunner.Run(application, document, code);
        }

        public static void EnsureWritable()
        {
            if (AccessMode.ReadOnly)
            {
                throw new InvalidOperationException("Включён режим только чтение.");
            }
        }

        private static long ReadId(JsonValue item)
        {
            if (item.Kind == JsonKind.Number)
            {
                return (long)item.Number;
            }

            if (item.Kind == JsonKind.String && long.TryParse(item.Text, out var value))
            {
                return value;
            }

            throw new InvalidOperationException("Идентификатор элемента должен быть числом.");
        }

        private static Document ReadToolsDocument(UIApplication application)
        {
            var document = application.ActiveUIDocument?.Document;
            if (document is null)
            {
                throw new InvalidOperationException("В Revit нет открытого проекта.");
            }

            return document;
        }
    }
}
