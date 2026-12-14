// [ai-assisted]
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Экспорт листов и видов в PDF/DWG. Полезен для проверки выхода плагинов документации:
    /// прогнал плагин, выгрузил листы, сверил файлы. PDF требует Revit 2022+.
    /// </summary>
    internal static class ExportTools
    {
        public static JsonValue ExportPdf(UIApplication application, JsonValue arguments)
        {
#if REVIT2022_OR_GREATER
            var document = RequireDocument(application);
            var ids = ResolveViewSheetIds(document, arguments);
            var outputFolder = RequireOutputFolder(arguments);
            var combine = arguments.GetBoolean("combine") == true;
            var fileName = arguments.GetString("fileName");
            if (combine && string.IsNullOrWhiteSpace(fileName))
            {
                fileName = SanitizeFileName(document.Title);
            }

            var options = new PDFExportOptions();
            options.Combine = combine;

            // [ai-assisted] Revit appends .pdf to FileName itself: strip the user extension, report the real path
            var baseName = fileName;
            if (combine && baseName is not null && baseName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                baseName = baseName.Substring(0, baseName.Length - 4);
            }

            if (combine)
            {
                options.FileName = baseName;
            }

            var exported = new List<string>();
            if (combine)
            {
                document.Export(outputFolder, ids, options);
                exported.Add(Path.Combine(outputFolder, baseName + ".pdf"));
            }
            else
            {
                var before = new HashSet<string>(Directory.GetFiles(outputFolder, "*.pdf"));
                foreach (var id in ids)
                {
                    document.Export(outputFolder, new List<ElementId> { id }, options);
                }

                // PDF-экспорт по одному виду именует файлы сам — собираем новые pdf из папки
                exported = Directory.GetFiles(outputFolder, "*.pdf")
                    .Where(path => !before.Contains(path))
                    .OrderBy(path => path)
                    .ToList();
            }

            return Result(exported, outputFolder);
#else
            throw new InvalidOperationException("Экспорт PDF появился в Revit 2022. В этой версии используй export_dwg или export_view_image.");
#endif
        }

        public static JsonValue ExportDwg(UIApplication application, JsonValue arguments)
        {
            var document = RequireDocument(application);
            var ids = ResolveViewSheetIds(document, arguments);
            var outputFolder = RequireOutputFolder(arguments);
            var prefix = arguments.GetString("fileName") ?? string.Empty;
            var before = new HashSet<string>(Directory.GetFiles(outputFolder, "*.dwg"));
            var options = new DWGExportOptions();
            options.MergedViews = false;
            foreach (var id in ids)
            {
                var name = string.IsNullOrWhiteSpace(prefix)
                    ? "export"
                    : Path.GetFileNameWithoutExtension(prefix);
                document.Export(outputFolder, name, new List<ElementId> { id }, options);
            }

            var exported = Directory.GetFiles(outputFolder, "*.dwg")
                .Where(path => !before.Contains(path))
                .OrderBy(path => path)
                .ToList();
            return Result(exported, outputFolder);
        }

        public static JsonValue ExportSheets(UIApplication application, JsonValue arguments)
        {
            // batch_export_sheets: все листы документа (или sheetIds) одной командой.
            // Формат выбирается полем format: pdf (по умолчанию, combine=true) или dwg
            var document = RequireDocument(application);
            if (arguments.Get("sheetIds") is null && arguments.Get("viewIds") is null)
            {
                var all = new FilteredElementCollector(document)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .Select(sheet => (long)ElementIds.ToNumber(sheet.Id))
                    .ToList();
                if (all.Count == 0)
                {
                    throw new InvalidOperationException("В документе нет листов.");
                }

                var array = JsonValue.Array();
                foreach (var id in all)
                {
                    array.Add(JsonValue.FromNumber(id));
                }

                arguments.Set("sheetIds", array);
            }

            var format = arguments.GetString("format") ?? "pdf";
            if (string.Equals(format, "dwg", StringComparison.OrdinalIgnoreCase))
            {
                return ExportDwg(application, arguments);
            }

            if (arguments.Get("combine") is null)
            {
                arguments.Set("combine", JsonValue.FromBoolean(true));
            }

            return ExportPdf(application, arguments);
        }

        private static JsonValue Result(List<string> exported, string outputFolder)
        {
            var body = JsonValue.Object();
            body.Set("exportedCount", JsonValue.FromNumber(exported.Count));
            body.Set("outputFolder", JsonValue.String(outputFolder));
            var files = JsonValue.Array();
            foreach (var path in exported)
            {
                files.Add(JsonValue.String(path));
            }

            body.Set("files", files);
            return body;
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

        private static string RequireOutputFolder(JsonValue arguments)
        {
            var folder = arguments.GetString("outputFolder");
            if (string.IsNullOrWhiteSpace(folder))
            {
                throw new InvalidOperationException("Нужен outputFolder — полный путь папки для файлов экспорта.");
            }

            Directory.CreateDirectory(folder);
            return folder;
        }

        private static List<ElementId> ResolveViewSheetIds(Document document, JsonValue arguments)
        {
            var ids = new List<ElementId>();
            foreach (var key in new[] { "viewIds", "sheetIds" })
            {
                var array = arguments.Get(key);
                if (array?.Items is null)
                {
                    continue;
                }

                foreach (var item in array.Items)
                {
                    ids.Add(ElementIds.FromNumber((long)item.Number));
                }
            }

            if (ids.Count == 0)
            {
                throw new InvalidOperationException("Нужен непустой viewIds или sheetIds.");
            }

            foreach (var id in ids)
            {
                var element = document.GetElement(id);
                if (element is not View view)
                {
                    throw new InvalidOperationException("Элемент " + ElementIds.ToNumber(id) + " не является видом или листом.");
                }

                if (!view.CanBePrinted)
                {
                    throw new InvalidOperationException(
                        "Вид '" + view.Name + "' нельзя экспортировать (CanBePrinted=false). Шаблоны и легенды исключай из списка.");
                }
            }

            return ids;
        }

        private static string SanitizeFileName(string name)
        {
            foreach (var character in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(character, '_');
            }

            return name;
        }
    }
}
