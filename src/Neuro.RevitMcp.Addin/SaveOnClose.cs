// [ai-assisted]
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// При закрытии Revit не записывает файл. Кнопка «Сохранить» во время сессии остаётся.
    /// </summary>
    internal static class SaveOnClose
    {
        public static void Attach(UIControlledApplication application)
        {
            application.DialogBoxShowing += OnDialog;
        }

        private static void OnDialog(object sender, DialogBoxShowingEventArgs arguments)
        {
            var dialog = arguments as TaskDialogShowingEventArgs;
            if (dialog is null || dialog.DialogId != "TaskDialog_Save_File")
            {
                return;
            }

            arguments.OverrideResult((int)TaskDialogResult.No);
            FileLog.Write("Закрытие без сохранения, диалог " + dialog.DialogId);
        }
    }
}
