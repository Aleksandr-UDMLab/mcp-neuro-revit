// [ai-assisted]
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Команды чтения модели. Координаты в ответе — миллиметры.
    /// </summary>
    internal static class ReadTools
    {
        public static JsonValue BridgeInfo(UIApplication application = null)
        {
            var capabilities = JsonValue.Array();
            var capabilityList = new List<string>
            {
                "model.read",
                "model.warnings",
                "model.inspect",
                "model.query",
                "model.snapshot-diff",
                "addins.inspect",
                "model.batch-set-parameters",
                "model.batch-create-sheets",
                "model.batch-execute",
                "model.export-view-image",
                "model.export-dwg",
                "ui.automation",
                "code.execute"
            };
#if REVIT2022_OR_GREATER
            // [ai-assisted] PDF export exists in the Revit API only since 2022, the list must match the real build
            capabilityList.Add("model.export-pdf");
#endif
            foreach (var capability in capabilityList)
            {
                capabilities.Add(JsonValue.String(capability));
            }

            var body = JsonValue.Object();
            body.Set("name", JsonValue.String("Neuro.RevitMcp"));
            body.Set("addinVersion", JsonValue.String(typeof(ReadTools).Assembly.GetName().Version?.ToString() ?? "0.0.0.0"));
            body.Set("revitYear", JsonValue.FromNumber(RevitYear.Value));
            body.Set("processId", JsonValue.FromNumber(System.Diagnostics.Process.GetCurrentProcess().Id));
            body.Set("capabilities", capabilities);
            if (application is not null)
            {
                body.Set("isViewerMode", JsonValue.FromBoolean(application.IsViewerModeActive));
            }

            return body;
        }

        public static JsonValue CurrentView(UIApplication application)
        {
            var uiDocument = RequireUiDocument(application);
            var view = uiDocument.ActiveView;
            var body = JsonValue.Object();
            body.Set("documentTitle", JsonValue.String(uiDocument.Document.Title ?? string.Empty));
            body.Set("documentPath", JsonValue.String(uiDocument.Document.PathName ?? string.Empty));
            body.Set("id", JsonValue.String(ElementIds.ToNumber(view.Id).ToString()));
            body.Set("name", JsonValue.String(view.Name ?? string.Empty));
            body.Set("viewType", JsonValue.String(view.ViewType.ToString()));
            body.Set("scale", JsonValue.FromNumber(view.Scale));
            body.Set("year", JsonValue.FromNumber(RevitYear.Value));
            if (int.TryParse(application.Application.VersionNumber, out var runtimeYear))
            {
                body.Set("runtimeYear", JsonValue.FromNumber(runtimeYear));
            }

            body.Set("processId", JsonValue.FromNumber(System.Diagnostics.Process.GetCurrentProcess().Id));
            return body;
        }

        public static JsonValue Selected(UIApplication application)
        {
            var uiDocument = RequireUiDocument(application);
            var document = uiDocument.Document;
            var elements = uiDocument.Selection.GetElementIds()
                .Select(document.GetElement)
                .Where(element => element is not null);
            return ElementSummary.DescribeMany(document, elements, 200);
        }

        public static JsonValue ViewElements(UIApplication application, JsonValue arguments)
        {
            var uiDocument = RequireUiDocument(application);
            var document = uiDocument.Document;
            var limit = arguments.GetInt32("limit") ?? 100;
            var collector = new FilteredElementCollector(document, uiDocument.ActiveView.Id)
                .WhereElementIsNotElementType();
            return ElementSummary.DescribeMany(document, collector.ToElements(), Math.Min(limit, 500));
        }

        public static JsonValue Filter(UIApplication application, JsonValue arguments)
        {
            var document = RequireUiDocument(application).Document;
            var data = arguments.Get("data") ?? arguments;
            var includeInstances = data.GetBoolean("includeInstances") ?? true;
            var includeTypes = data.GetBoolean("includeTypes") ?? false;
            var limit = Math.Min(data.GetInt32("maxElements") ?? 100, 500);
            var visibleInView = data.GetBoolean("filterVisibleInCurrentView") == true;
            FilteredElementCollector collector;
            if (visibleInView)
            {
                var view = application.ActiveUIDocument?.ActiveView;
                if (view is null)
                {
                    throw new InvalidOperationException("Нет активного вида для фильтра видимости.");
                }

                collector = new FilteredElementCollector(document, view.Id);
            }
            else
            {
                collector = new FilteredElementCollector(document);
            }

            var filters = new List<ElementFilter>();
            var categoryName = data.GetString("filterCategory");
            if (!string.IsNullOrWhiteSpace(categoryName))
            {
                if (!Enum.TryParse(categoryName, true, out BuiltInCategory builtIn))
                {
                    throw new InvalidOperationException("Неизвестная категория " + categoryName + ".");
                }

                filters.Add(new ElementCategoryFilter(builtIn));
            }

            var minimum = data.Get("boundingBoxMin");
            var maximum = data.Get("boundingBoxMax");
            if (minimum is not null || maximum is not null)
            {
                if (minimum is null || maximum is null)
                {
                    throw new InvalidOperationException("Коробка задаётся двумя точками: boundingBoxMin и boundingBoxMax, в миллиметрах.");
                }

                filters.Add(new BoundingBoxIntersectsFilter(new Outline(Lengths.ToPoint(minimum), Lengths.ToPoint(maximum))));
            }

            if (filters.Count == 1)
            {
                collector.WherePasses(filters[0]);
            }
            else if (filters.Count > 1)
            {
                collector.WherePasses(new LogicalAndFilter(filters));
            }

            if (includeInstances && !includeTypes)
            {
                collector.WhereElementIsNotElementType();
            }
            else if (includeTypes && !includeInstances)
            {
                collector.WhereElementIsElementType();
            }

            return ElementSummary.DescribeMany(document, collector.ToElements(), limit);
        }

        public static JsonValue Statistics(UIApplication application)
        {
            var document = RequireUiDocument(application).Document;
            var counts = new Dictionary<string, int>();
            foreach (var element in new FilteredElementCollector(document).WhereElementIsNotElementType())
            {
                if (element.Category is null)
                {
                    continue;
                }

                var name = ElementIds.BuiltInName(element.Category);
                counts.TryGetValue(name, out var count);
                counts[name] = count + 1;
            }

            var categories = JsonValue.Array();
            foreach (var pair in counts.OrderByDescending(pair => pair.Value))
            {
                var item = JsonValue.Object();
                item.Set("category", JsonValue.String(pair.Key));
                item.Set("count", JsonValue.FromNumber(pair.Value));
                categories.Add(item);
            }

            var levels = JsonValue.Array();
            foreach (var element in new FilteredElementCollector(document).OfClass(typeof(Level)))
            {
                var level = (Level)element;
                var item = JsonValue.Object();
                item.Set("id", JsonValue.String(ElementIds.ToNumber(level.Id).ToString()));
                item.Set("name", JsonValue.String(level.Name ?? string.Empty));
                item.Set("elevationMillimeters", JsonValue.FromNumber(Lengths.ToMillimeters(level.Elevation)));
                levels.Add(item);
            }

            var body = JsonValue.Object();
            body.Set("documentTitle", JsonValue.String(document.Title ?? string.Empty));
            body.Set("categories", categories);
            body.Set("levels", levels);
            return body;
        }

        public static JsonValue Warnings(UIApplication application, JsonValue arguments)
        {
            var document = RequireUiDocument(application).Document;
            var limit = Math.Max(1, Math.Min(arguments.GetInt32("limit") ?? 100, 500));
            var warnings = document.GetWarnings();
            var array = JsonValue.Array();
            foreach (var warning in warnings.Take(limit))
            {
                var item = JsonValue.Object();
                item.Set("severity", JsonValue.String(warning.GetSeverity().ToString()));
                item.Set("description", JsonValue.String(warning.GetDescriptionText() ?? string.Empty));
                var elements = JsonValue.Array();
                foreach (var elementId in warning.GetFailingElements().Take(50))
                {
                    elements.Add(JsonValue.String(ElementIds.ToNumber(elementId).ToString()));
                }

                item.Set("elementIds", elements);
                array.Add(item);
            }

            var body = JsonValue.Object();
            body.Set("documentTitle", JsonValue.String(document.Title ?? string.Empty));
            body.Set("totalCount", JsonValue.FromNumber(warnings.Count));
            body.Set("returnedCount", JsonValue.FromNumber(array.Items?.Count ?? 0));
            body.Set("warnings", array);
            return body;
        }

        public static JsonValue StoredData(UIApplication application, JsonValue arguments)
        {
            var document = RequireUiDocument(application).Document;
            Element host = null;
            var elementIdText = arguments.GetString("elementId");
            if (!string.IsNullOrWhiteSpace(elementIdText))
            {
                if (!long.TryParse(elementIdText, out var elementNumber))
                {
                    throw new InvalidOperationException("elementId должен быть номером элемента.");
                }

                host = document.GetElement(ElementIds.FromNumber(elementNumber));
                if (host is null)
                {
                    throw new InvalidOperationException("Элемент " + elementIdText + " не найден.");
                }
            }

            var hosts = new List<Element>();
            if (host is not null)
            {
                hosts.Add(host);
            }
            else
            {
                if (document.ProjectInformation is not null)
                {
                    hosts.Add(document.ProjectInformation);
                }

                foreach (var storage in new FilteredElementCollector(document).OfClass(typeof(DataStorage)))
                {
                    hosts.Add(storage);
                }
            }

            var schemas = JsonValue.Array();
            var stored = 0;
            foreach (var schema in Schema.ListSchemas())
            {
                Entity entity = null;
                try
                {
                    foreach (var candidate in hosts)
                    {
                        var current = candidate.GetEntity(schema);
                        if (current.IsValid())
                        {
                            entity = current;
                            break;
                        }
                    }
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException)
                {
                    // Чужая схема закрыта для этого плагина. Её пропускаем, остальные читаем.
                    continue;
                }

                if (entity is null || !entity.IsValid())
                {
                    continue;
                }

                var fields = JsonValue.Array();
                foreach (var field in schema.ListFields())
                {
                    var text = FieldText(entity, field);
                    if (text is null)
                    {
                        continue;
                    }

                    var item = JsonValue.Object();
                    item.Set("name", JsonValue.String(field.FieldName));
                    item.Set("value", JsonValue.String(text));
                    fields.Add(item);
                }

                var schemaBody = JsonValue.Object();
                schemaBody.Set("schema", JsonValue.String(schema.SchemaName ?? string.Empty));
                schemaBody.Set("vendorId", JsonValue.String(schema.VendorId ?? string.Empty));
                schemaBody.Set("fields", fields);
                schemas.Add(schemaBody);
                stored++;
                if (stored >= 50)
                {
                    break;
                }
            }

            var body = JsonValue.Object();
            body.Set("schemas", schemas);
            return body;
        }

        public static JsonValue ExportViewImage(UIApplication application, JsonValue arguments)
        {
            if (application.IsViewerModeActive)
            {
                throw new InvalidOperationException("Revit запущен в режиме Viewer: экспорт вида запрещён. Используйте ui_screenshot или полноценный Revit с лицензией.");
            }

            var uiDocument = RequireUiDocument(application);
            var document = uiDocument.Document;
            View view = null;
            var viewIdText = arguments.GetString("viewId") ?? arguments.GetString("view");
            if (!string.IsNullOrWhiteSpace(viewIdText))
            {
                long viewId;
                if (!long.TryParse(viewIdText, out viewId))
                {
                    var byName = new FilteredElementCollector(document)
                        .OfClass(typeof(View))
                        .Cast<View>()
                        .FirstOrDefault(candidate => string.Equals(candidate.Name, viewIdText, StringComparison.OrdinalIgnoreCase));
                    if (byName is null)
                    {
                        throw new InvalidOperationException("Вид '" + viewIdText + "' не найден.");
                    }

                    view = byName;
                }
                else
                {
                    view = document.GetElement(ElementIds.FromNumber(viewId)) as View;
                }
            }
            else
            {
                view = uiDocument.ActiveView;
            }

            if (view is null)
            {
                throw new InvalidOperationException("Вид для экспорта не найден.");
            }

            var filePath = ScreenshotFiles.NormalizePngPath(arguments.GetString("filePath"), "revit-view");
            var overwrite = arguments.GetBoolean("overwrite") != false;
            var pixelSize = arguments.GetInt32("pixelSize") ?? 1600;
            pixelSize = Math.Max(256, Math.Min(pixelSize, 8000));
            var options = new ImageExportOptions
            {
                ExportRange = ExportRange.SetOfViews,
                FilePath = filePath,
                FitDirection = FitDirectionType.Horizontal,
                HLRandWFViewsFileType = ImageFileType.PNG,
                ShadowViewsFileType = ImageFileType.PNG,
                ImageResolution = ImageResolution.DPI_150,
                PixelSize = pixelSize,
                ShouldCreateWebSite = false,
                ZoomType = ZoomFitType.FitToPage
            };
            options.SetViewsAndSheets(new List<ElementId> { view.Id });
            var extension = Path.GetExtension(filePath);
            var stem = Path.Combine(Path.GetDirectoryName(filePath) ?? string.Empty, Path.GetFileNameWithoutExtension(filePath));
            var suffix = ImageExportOptions.GetFileName(document, view.Id) ?? string.Empty;
            var producedPath = stem + suffix + extension;
            foreach (var existingPath in new[] { filePath, producedPath }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(existingPath))
                {
                    continue;
                }

                if (!overwrite)
                {
                    throw new InvalidOperationException("Файл уже существует: " + existingPath);
                }

                File.Delete(existingPath);
            }

            document.ExportImage(options);
            if (!File.Exists(producedPath) && File.Exists(filePath))
            {
                producedPath = filePath;
            }

            if (!string.Equals(producedPath, filePath, StringComparison.OrdinalIgnoreCase) && File.Exists(producedPath))
            {
                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                }

                File.Move(producedPath, filePath);
            }

            if (!File.Exists(filePath))
            {
                throw new InvalidOperationException("Revit не создал PNG рядом с запрошенным путём: " + filePath);
            }

            var body = JsonValue.Object();
            body.Set("filePath", JsonValue.String(filePath));
            body.Set("viewId", JsonValue.String(ElementIds.ToNumber(view.Id).ToString()));
            body.Set("viewName", JsonValue.String(view.Name ?? string.Empty));
            body.Set("viewType", JsonValue.String(view.ViewType.ToString()));
            body.Set("pixelSize", JsonValue.FromNumber(pixelSize));
            body.Set("documentTitle", JsonValue.String(document.Title ?? string.Empty));
            return body;
        }

        private static UIDocument RequireUiDocument(UIApplication application)
        {
            var uiDocument = application.ActiveUIDocument;
            if (uiDocument?.Document is null)
            {
                throw new InvalidOperationException("В Revit нет открытого проекта.");
            }

            return uiDocument;
        }

        private static string FieldText(Entity entity, Field field)
        {
            if (field.ValueType == typeof(string))
            {
                return entity.Get<string>(field);
            }

            if (field.ValueType == typeof(int))
            {
                return entity.Get<int>(field).ToString();
            }

            if (field.ValueType == typeof(bool))
            {
                return entity.Get<bool>(field) ? "true" : "false";
            }

            if (field.ValueType == typeof(double))
            {
                return entity.Get<double>(field).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (field.ValueType == typeof(ElementId))
            {
                return ElementIds.ToNumber(entity.Get<ElementId>(field)).ToString();
            }

            if (field.ValueType == typeof(Guid))
            {
                return entity.Get<Guid>(field).ToString();
            }

            return null;
        }
    }
}
