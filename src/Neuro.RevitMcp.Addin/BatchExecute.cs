// [ai-assisted]
using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// batch_execute: пачка мутаций модели одной командой. Всё заворачивается в TransactionGroup:
    /// при ошибке — полный откат, модель не остаётся полуразобранной; при успехе — один шаг undo.
    /// Предел 20 подкоманд, как в эталонной реализации: большему пакету место в send_code.
    /// </summary>
    internal static class BatchExecute
    {
        private const int MAX_COMMANDS = 20;

        public static JsonValue Run(UIApplication application, JsonValue arguments)
        {
            WriteTools.EnsureWritable();
            var document = application.ActiveUIDocument?.Document;
            if (document is null)
            {
                throw new InvalidOperationException("В Revit нет открытого проекта.");
            }

            var commands = arguments.Get("commands");
            if (commands?.Items is null || commands.Items.Count == 0)
            {
                throw new InvalidOperationException(
                    "Нужен непустой массив commands: [{\"tool\":\"batch_set_parameters\",\"arguments\":{...}}, ...].");
            }

            if (commands.Items.Count > MAX_COMMANDS)
            {
                throw new InvalidOperationException(
                    "В batch_execute не больше " + MAX_COMMANDS + " подкоманд, прислано " + commands.Items.Count + ".");
            }

            var continueOnError = arguments.GetBoolean("continueOnError") == true;
            var results = JsonValue.Array();
            var succeeded = 0;
            var failed = 0;
            var rolledBack = false;

            using (var group = new TransactionGroup(document, "batch_execute"))
            {
                group.Start();
                var index = 0;
                foreach (var entry in commands.Items)
                {
                    var tool = entry.GetString("tool");
                    var subArguments = entry.Get("arguments") ?? JsonValue.Object();
                    var row = JsonValue.Object();
                    row.Set("index", JsonValue.FromNumber(index));
                    row.Set("tool", JsonValue.String(tool ?? string.Empty));
                    try
                    {
                        if (string.IsNullOrWhiteSpace(tool))
                        {
                            throw new InvalidOperationException("У подкоманды нет поля tool.");
                        }

                        if (tool == "batch_execute")
                        {
                            throw new InvalidOperationException("Вложенный batch_execute запрещён.");
                        }

                        if (tool.StartsWith("ui_", StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException(
                                "ui_* в batch_execute запрещены: UI Automation с UI-потока дедлокится. Для интерфейсных пакетов есть ui_batch.");
                        }

                        // Пробрасываем проверку документа в подкоманды
                        var expected = arguments.Get("expectedDocumentHash");
                        if (expected is not null)
                        {
                            subArguments.Set("expectedDocumentHash", expected);
                        }

                        var result = ToolDispatcher.DispatchCommand(application, document, tool, subArguments);
                        row.Set("result", result);

                        // [ai-assisted] row errors inside a batch tool count as command failure: partial writes must roll back
                        var innerErrors = result?.GetDouble("errorCount");
                        if (innerErrors is > 0)
                        {
                            row.Set("ok", JsonValue.FromBoolean(false));
                            row.Set("error", JsonValue.String(
                                "Ошибки в " + (int)innerErrors.Value + " строках внутри команды, подробности в result.results."));
                            failed++;
                            results.Add(row);
                            if (!continueOnError)
                            {
                                break;
                            }

                            index++;
                            continue;
                        }

                        row.Set("ok", JsonValue.FromBoolean(true));
                        succeeded++;
                    }
                    catch (Exception exception)
                    {
                        row.Set("ok", JsonValue.FromBoolean(false));
                        row.Set("error", JsonValue.String(exception.Message));
                        failed++;
                        results.Add(row);
                        if (!continueOnError)
                        {
                            break;
                        }

                        index++;
                        continue;
                    }

                    results.Add(row);
                    index++;
                }

                if (failed > 0 && !continueOnError)
                {
                    if (group.HasStarted() && !group.HasEnded())
                    {
                        group.RollBack();
                    }

                    rolledBack = true;
                }
                else
                {
                    group.Assimilate();
                }
            }

            var body = JsonValue.Object();
            body.Set("succeededCommands", JsonValue.FromNumber(succeeded));
            body.Set("failedCommands", JsonValue.FromNumber(failed));
            body.Set("rolledBack", JsonValue.FromBoolean(rolledBack));
            if (rolledBack)
            {
                body.Set("hint", JsonValue.String(
                    "Пакет откачен целиком: модель в состоянии до batch_execute. Исправь ошибку и повтори — частично применённых изменений нет."));
            }

            body.Set("results", results);
            return body;
        }
    }
}
