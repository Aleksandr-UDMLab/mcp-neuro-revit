// [ai-assisted]
using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Собирает идентификаторы, которые изменились за один вызов команды. Документ в обработчике только читается.
    /// </summary>
    internal sealed class ChangeCapture : IDisposable
    {
        private readonly Document _document;
        private readonly UIApplication _application;
        private readonly List<long> _created = new List<long>();
        private readonly List<long> _modified = new List<long>();
        private readonly List<long> _deleted = new List<long>();

        public ChangeCapture(UIApplication application, Document document)
        {
            _application = application;
            _document = document;
            _application.Application.DocumentChanged += OnChanged;
        }

        public JsonValue ToJson()
        {
            var changes = JsonValue.Object();
            changes.Set("created", Numbers(_created));
            changes.Set("modified", Numbers(_modified));
            changes.Set("deleted", Numbers(_deleted));
            return changes;
        }

        public void Dispose()
        {
            _application.Application.DocumentChanged -= OnChanged;
        }

        private void OnChanged(object sender, Autodesk.Revit.DB.Events.DocumentChangedEventArgs arguments)
        {
            var changed = arguments.GetDocument();
            if (!SameDocument(changed, _document))
            {
                return;
            }

            Copy(arguments.GetAddedElementIds(), _created);
            Copy(arguments.GetModifiedElementIds(), _modified);
            Copy(arguments.GetDeletedElementIds(), _deleted);
        }

        private static bool SameDocument(Document left, Document right)
        {
            if (ReferenceEquals(left, right))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(left.PathName) && left.PathName == right.PathName)
            {
                return true;
            }

            return left.Title == right.Title;
        }

        private static void Copy(IEnumerable<ElementId> source, List<long> target)
        {
            foreach (var elementId in source)
            {
                target.Add(ElementIds.ToNumber(elementId));
            }
        }

        private static JsonValue Numbers(List<long> values)
        {
            var array = JsonValue.Array();
            foreach (var value in values)
            {
                array.Add(JsonValue.String(value.ToString()));
            }

            return array;
        }
    }
}
