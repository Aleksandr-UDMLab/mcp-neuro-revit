// [ai-assisted]
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Выполняет переданный C# как тело метода. Транзакцию открывает сам код, не мост.
    /// В коде доступны document, uiApplication и uiDocument. Метод обязан вернуть значение.
    /// </summary>
    internal static class CodeRunner
    {
        public static JsonValue Run(UIApplication application, Document document, string code)
        {
            var source = Prefix + code + Suffix;
            var references = References().ToList();
            var compilation = CSharpCompilation.Create(
                "NeuroMcpScript" + Guid.NewGuid().ToString("N"),
                new[] { CSharpSyntaxTree.ParseText(source) },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            using (var stream = new MemoryStream())
            {
                var emit = compilation.Emit(stream);
                if (!emit.Success)
                {
                    var errors = emit.Diagnostics
                        .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                        .Select(diagnostic => diagnostic.ToString());
                    throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
                }

                var assembly = Assembly.Load(stream.ToArray());
                var method = assembly.GetType("NeuroMcpScript")?.GetMethod("Execute");
                if (method is null)
                {
                    throw new InvalidOperationException("Скомпилированный код не содержит метод Execute.");
                }

                try
                {
                    var result = method.Invoke(null, new object[] { document, application, application.ActiveUIDocument });
                    return Box(result);
                }
                catch (TargetInvocationException exception)
                {
                    throw new InvalidOperationException(exception.InnerException?.Message ?? exception.Message);
                }
            }
        }

        private static JsonValue Box(object result)
        {
            var body = JsonValue.Object();
            if (result is null)
            {
                body.Set("value", JsonValue.Null());
                return body;
            }

            if (result is string text)
            {
                body.Set("value", JsonValue.String(text));
                return body;
            }

            if (result is bool flag)
            {
                body.Set("value", JsonValue.FromBoolean(flag));
                return body;
            }

            if (result is byte || result is short || result is int || result is long || result is float || result is double || result is decimal)
            {
                body.Set("value", JsonValue.FromNumber(Convert.ToDouble(result)));
                return body;
            }

            if (result is ElementId elementId)
            {
                body.Set("value", JsonValue.String(ElementIds.ToNumber(elementId).ToString()));
                return body;
            }

            if (result is Element element)
            {
                body.Set("value", JsonValue.String(ElementIds.ToNumber(element.Id).ToString()));
                return body;
            }

            body.Set("value", JsonValue.String(result.ToString()));
            return body;
        }

        private static IEnumerable<MetadataReference> References()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic || string.IsNullOrEmpty(assembly.Location) || !File.Exists(assembly.Location))
                {
                    continue;
                }

                if (!seen.Add(assembly.Location))
                {
                    continue;
                }

                yield return MetadataReference.CreateFromFile(assembly.Location);
            }
        }

        private const string Prefix = """
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

public static class NeuroMcpScript
{
    public static object Execute(Document document, UIApplication uiApplication, UIDocument uiDocument)
    {

""";

        private const string Suffix = """

    }
}
""";
    }
}
