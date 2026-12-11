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
            Document document = null;
            try
            {
                document = application.ActiveUIDocument?.Document;
                using (var changes = document is null ? null : new ChangeCapture(application, document))
                {
                    var result = Dispatch(application, document, tool, arguments);
                    return Replies.Ok(id, result, changes is null ? Replies.EmptyChanges() : changes.ToJson());
                }
            }
            catch (Exception exception)
            {
                FileLog.Write(tool + " " + exception);
                return Replies.Fail(id, exception.Message);
            }
        }

        // [ai-assisted begin] Точка входа для UiAutomationRunner: те же ui_* команды,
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
            try
            {
                var result = Dispatch(null, null, tool, arguments);
                return Replies.Ok(id, result, Replies.EmptyChanges());
            }
            catch (Exception exception)
            {
                FileLog.Write(tool + " " + exception);
                return Replies.Fail(id, exception.Message);
            }
        }

        // [ai-assisted end]

        private static JsonValue Dispatch(UIApplication application, Document document, string tool, JsonValue arguments)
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
                case "export_view_image":
                    return ReadTools.ExportViewImage(application, arguments);
                case "batch_set_parameters":
                    return BatchTools.SetParameters(application, arguments);
                case "batch_create_sheets":
                    return BatchTools.CreateSheets(application, arguments);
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
