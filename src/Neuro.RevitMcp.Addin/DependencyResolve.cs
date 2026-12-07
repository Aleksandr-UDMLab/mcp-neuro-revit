// [ai-assisted]
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Подгружает сборки компилятора из папки плагина, а не из каталога Revit.
    /// </summary>
    internal static class DependencyResolve
    {
        private static readonly HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft.CodeAnalysis",
            "Microsoft.CodeAnalysis.CSharp",
            "System.Collections.Immutable",
            "System.Reflection.Metadata",
            "System.Runtime.CompilerServices.Unsafe",
            "System.Memory",
            "System.Buffers",
            "System.Numerics.Vectors",
            "System.Threading.Tasks.Extensions",
            "System.Text.Encoding.CodePages",
            "Microsoft.Bcl.AsyncInterfaces"
        };

        public static void Install()
        {
            var folder = Path.GetDirectoryName(typeof(DependencyResolve).Assembly.Location);
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }

#if NETFRAMEWORK
            AppDomain.CurrentDomain.AssemblyResolve += (_, arguments) => Load(folder, arguments.Name);
#else
            System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (_, name) => Load(folder, name.FullName);
#endif
        }

        private static Assembly? Load(string folder, string fullName)
        {
            var name = new AssemblyName(fullName).Name;
            if (name is null || !Names.Contains(name))
            {
                return null;
            }

            var path = Path.Combine(folder, name + ".dll");
            if (!File.Exists(path))
            {
                return null;
            }

            return Assembly.LoadFrom(path);
        }
    }
}
