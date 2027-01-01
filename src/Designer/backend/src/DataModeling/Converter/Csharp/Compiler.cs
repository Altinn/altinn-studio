using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.Studio.DataModeling.Converter.Csharp;

public static class Compiler
{
    // The assemblies of the runtime Designer runs on, so that MVC's version matches the runtime's. .NET Standard 2.0
    // reference assemblies lack DateOnly, which generated models use for xs:date.
    private static readonly Lazy<MetadataReference[]> s_references = new(() =>
    {
        string[] runtimeAssemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty).Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries
        );
        string[] prefixes = ["System.", "Microsoft.AspNetCore.", "Microsoft.Extensions.", "netstandard", "mscorlib"];
        return runtimeAssemblies
            .Where(path => prefixes.Any(prefix => Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal)))
            .Append(typeof(object).Assembly.Location)
            .Append(typeof(Microsoft.AspNetCore.Mvc.ModelBinding.BindNeverAttribute).Assembly.Location)
            .Append(typeof(Newtonsoft.Json.JsonPropertyAttribute).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
    });

    /// <summary>
    /// Try to compile csharp class from generated csharp code as string
    /// </summary>
    /// <param name="csharpCode">Csharp code as string</param>
    /// <remarks>Throws a custom compiler exception with corresponding diagnostics if compilation fails</remarks>
    /// <returns>The corresponding assembly</returns>
    public static Assembly CompileToAssembly(string csharpCode)
    {
        var syntaxTree = SyntaxFactory.ParseSyntaxTree(SourceText.From(csharpCode));

        var compilation = CSharpCompilation
            .Create(Guid.NewGuid().ToString())
            .WithOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddReferences(s_references.Value)
            .AddSyntaxTrees(syntaxTree);

        Assembly assembly;
        using (var ms = new MemoryStream())
        {
            EmitResult result = compilation.Emit(ms);

            var ignoredDiagnostics = new[]
            {
                "CS8019", // CS8019: Unnecessary using directive.
            };
            var diagnostics = result.Diagnostics.Where(d => !ignoredDiagnostics.Contains(d.Descriptor.Id)).ToArray();
            if (diagnostics.Any())
            {
                List<string> customErrorMessages = new();
                foreach (Diagnostic diagnostic in diagnostics)
                {
                    int contextStart = Math.Max(0, diagnostic.Location.SourceSpan.Start - 10);
                    int contextEnd = Math.Min(csharpCode.Length, diagnostic.Location.SourceSpan.End + 10);
                    customErrorMessages.Add(
                        diagnostic.Id + diagnostic.GetMessage() + csharpCode[contextStart..contextEnd]
                    );
                }

                throw new CsharpCompilationException("Csharp compilation failed.", customErrorMessages);
            }
            ms.Seek(0, SeekOrigin.Begin);
            assembly = Assembly.Load(ms.ToArray());
        }

        return assembly;
    }
}
