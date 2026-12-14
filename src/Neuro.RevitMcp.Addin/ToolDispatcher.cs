// [ai-assisted]
using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Разбирает одну строку JSON и вызывает команду на потоке Revit.
    /// </summary>
    internal static class ToolDispatcher
    {
        public static string Run(UIApplication application, string line)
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

            var id = request.GetString("id") ?? string.Empty;
            var tool = request.GetString("tool");
            var arguments = request.Get("arguments") ?? JsonValue.Object();
            OperationJournal.MarkRunning(id);
            string reply;
            Document document = null;
            try
            {
                document = application.ActiveUIDocument?.Document;
                EnsureExpectedDocument(document, arguments);
                using (var changes = document is null ? null : new ChangeCapture(application, document))
                {
                    var result = DispatchCommand(application, document, tool, arguments);
                    reply = Replies.Ok(id, result, changes is null ? Replies.EmptyChanges() : changes.ToJson(), DocumentInfo(document));
                }
            }
            catch (Exception exception)
            {
                FileLog.Write(tool + " " + exception);
                reply = Replies.Fail(id, exception.Message);
            }

            OperationJournal.Complete(id, reply);
            return reply;
        }

        // Точка входа для UiAutomationRunner: те же ui_* команды,
        // но без контекста Revit — application/document для них не нужны
        public static string RunUiAutomation(string line)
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

            var id = request.GetString("id") ?? string.Empty;
            var tool = request.GetString("tool");
            var arguments = request.Get("arguments") ?? JsonValue.Object();
            OperationJournal.MarkRunning(id);
            string reply;
            try
            {
                var result = DispatchCommand(null, null, tool, arguments);
                reply = Replies.Ok(id, result, Replies.EmptyChanges());
            }
            catch (Exception exception)
            {
                FileLog.Write(tool + " " + exception);
                reply = Replies.Fail(id, exception.Message);
            }

            OperationJournal.Complete(id, reply);
            return reply;
        }

        // [ai-assisted] Проверка привязки к документу: сервер подставляет expectedDocumentHash
        // в мутирующие команды; пользователь переключил активный документ — запись не должна уйти не туда
        private static void EnsureExpectedDocument(Document document, JsonValue arguments)
        {
            var expected = arguments.GetDouble("expectedDocumentHash");
            if (expected is null)
            {
                return;
            }

            if (document is null)
            {
                throw new InvalidOperationException("В Revit нет открытого проекта, а команда ожидает привязанный документ.");
            }

            if (document.GetHashCode() != (int)expected.Value)
            {
                throw new InvalidOperationException(
                    "Активный документ сменился: команда привязана к другому документу, запись отклонена. " +
                    "Сейчас активен '" + document.Title + "'. Если переключение намеренное — вызови reset_document_pin на сервере и повтори.");
            }
        }

        private static JsonValue DocumentInfo(Document document)
        {
            if (document is null)
            {
                return null;
            }

            var info = JsonValue.Object();
            info.Set("title", JsonValue.String(document.Title ?? string.Empty));
            info.Set("hash", JsonValue.FromNumber(document.GetHashCode()));
            return info;
        }

        public static JsonValue DispatchCommand(UIApplication application, Document document, string tool, JsonValue arguments)
        {
            switch (tool)
            {
                case "get_bridge_info":
                    return ReadTools.BridgeInfo(application);
                case "get_current_view_info":
                    return ReadTools.CurrentView(application);
                case "get_selected_elements":
                    return ReadTools.Selected(application);
                case "get_current_view_elements":
                    return ReadTools.ViewElements(application, arguments);
                case "ai_element_filter":
                    return ReadTools.Filter(application, arguments);
                case "analyze_model_statistics":
                    return ReadTools.Statistics(application);
                case "query_stored_data":
                    return ReadTools.StoredData(application, arguments);
                case "get_model_warnings":
                    return ReadTools.Warnings(application, arguments);
                case "inspect_element":
                    return ModelInspectionTools.InspectElement(application, arguments);
                case "query_elements":
                    return ModelInspectionTools.QueryElements(application, arguments);
                case "model_snapshot":
                    return ModelSnapshots.Capture(application, arguments);
                case "model_diff":
                    return ModelSnapshots.Diff(application, arguments);
                case "get_loaded_addins":
                    return ModelInspectionTools.LoadedAddins(application, arguments);
                case "export_view_image":
                    return ReadTools.ExportViewImage(application, arguments);
                case "export_pdf":
                    return ExportTools.ExportPdf(application, arguments);
                case "export_dwg":
                    return ExportTools.ExportDwg(application, arguments);
                case "batch_export_sheets":
                    return ExportTools.ExportSheets(application, arguments);
                case "batch_set_parameters":
                    return BatchTools.SetParameters(application, arguments);
                case "batch_create_sheets":
                    return BatchTools.CreateSheets(application, arguments);
                case "batch_execute":
                    return BatchExecute.Run(application, arguments);
                case "ui_list_windows":
                    return UiAutomationTools.ListWindows();
                case "ui_get_tree":
                    return UiAutomationTools.GetTree(arguments);
                case "ui_get_state":
                    return UiAutomationTools.GetState(arguments);
                case "ui_map":
                    return UiAutomationTools.Map(arguments);
                case "ui_find":
                    return UiAutomationTools.Find(arguments);
                case "ui_batch":
                    if (UiAutomationTools.BatchRequiresWrite(arguments))
                    {
                        WriteTools.EnsureWritable();
                    }

                    return UiAutomationTools.RunBatch(arguments);
                case "ui_click":
                    WriteTools.EnsureWritable();
                    return UiAutomationTools.Click(arguments);
                case "ui_toggle":
                    WriteTools.EnsureWritable();
                    return UiAutomationTools.Toggle(arguments);
                case "ui_select":
                    WriteTools.EnsureWritable();
                    return UiAutomationTools.Select(arguments);
                case "ui_set_value":
                    WriteTools.EnsureWritable();
                    return UiAutomationTools.SetValue(arguments);
                case "ui_scroll":
                    return UiAutomationTools.Scroll(arguments);
                case "ui_bring_into_view":
                    return UiAutomationTools.BringIntoView(arguments);
                case "ui_screenshot":
                    return UiAutomationTools.Screenshot(arguments);
                case "delete_element":
                    return WriteTools.Delete(application, arguments);
                case "set_read_only":
                    return WriteTools.SetReadOnly(arguments);
                case "send_code_to_revit":
                    if (document is null)
                    {
                        throw new InvalidOperationException("В Revit нет открытого проекта.");
                    }

                    return WriteTools.RunCode(application, arguments, document);
                default:
                    throw new InvalidOperationException("Неизвестная команда " + tool + ".");
            }
        }
    }
}
