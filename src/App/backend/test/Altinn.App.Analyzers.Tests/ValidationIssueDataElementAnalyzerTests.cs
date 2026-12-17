using Altinn.App.Analyzers.Tests.Fixtures;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Altinn.App.Analyzers.Tests;

public class ValidationIssueDataElementAnalyzerTests
{
    private const string Usings = """
        using System.Collections.Generic;
        using Altinn.App.Core.Models.Validation;

        """;

    [Fact]
    public async Task Reports_Field_Without_DataElementId_And_Allows_A_Component_Without()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Validator
                {
                    public List<ValidationIssue> Validate() =>
                        [
                            new ValidationIssue { Severity = ValidationIssueSeverity.Error, Field = "name" },
                            new ValidationIssue { Severity = ValidationIssueSeverity.Error, ComponentId = "name" },
                            new ValidationIssue
                            {
                                Severity = ValidationIssueSeverity.Error,
                                ComponentId = "name",
                                RowIndexes = [0],
                            },
                            new() { Severity = ValidationIssueSeverity.Error, Field = "name", ComponentId = "name" },
                        ];
                }
                """
        );

        // A component, with or without rows, is in the layout of the task when there is no data element
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal(Diagnostics.Validation.IncompleteIssueLocation.Id, d.Id));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.All(
            diagnostics,
            d => Assert.StartsWith("This ValidationIssue sets Field but not DataElementId.", d.GetMessage())
        );
        await Verify(diagnostics);
    }

    [Fact]
    public async Task Reports_RowIndexes_Without_ComponentId()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Validator
                {
                    public List<ValidationIssue> Validate(string dataElementId)
                    {
                        var later = new ValidationIssue
                        {
                            Severity = ValidationIssueSeverity.Error,
                            DataElementId = dataElementId,
                            RowIndexes = [0],
                        };
                        later.ComponentId = "name";
                        return
                        [
                            later,
                            new ValidationIssue
                            {
                                Severity = ValidationIssueSeverity.Error,
                                DataElementId = dataElementId,
                                RowIndexes = [0],
                            },
                            new ValidationIssue { Severity = ValidationIssueSeverity.Error, RowIndexes = [0] },
                        ];
                    }
                }
                """
        );

        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal(Diagnostics.Validation.IncompleteIssueLocation.Id, d.Id));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.All(
            diagnostics,
            d => Assert.StartsWith("This ValidationIssue sets RowIndexes but not ComponentId.", d.GetMessage())
        );
    }

    [Fact]
    public async Task Allows_Issues_With_DataElementId_Or_Without_A_Location()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Validator
                {
                    public List<ValidationIssue> Validate(string dataElementId) =>
                        [
                            new ValidationIssue
                            {
                                Severity = ValidationIssueSeverity.Error,
                                DataElementId = dataElementId,
                                Field = "name",
                                ComponentId = "name",
                                RowIndexes = [0],
                            },
                            new ValidationIssue
                            {
                                Severity = ValidationIssueSeverity.Error,
                                Code = "code",
                                Description = "description",
                            },
                            new ValidationIssue { Severity = ValidationIssueSeverity.Error, Field = null },
                        ];
                }
                """
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Allows_DataElementId_Assigned_On_The_Local_Afterwards()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Validator
                {
                    public ValidationIssue Validate(string dataElementId)
                    {
                        var issue = new ValidationIssue { Severity = ValidationIssueSeverity.Error, Field = "name" };
                        issue.DataElementId = dataElementId;
                        return issue;
                    }
                }
                """
        );

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("IFormDataValidator")]
    [InlineData("IDataElementValidator")]
    public async Task Allows_Field_Without_DataElementId_In_A_File_With_A_Data_Element_Validator(string validator)
    {
        // Validation sets DataElementId on the issues of these validators, also for issues made by helpers in the file
        var diagnostics = await Analyze(
            Usings
                + $$"""
                using Altinn.App.Core.Features;

                // An interface keeps the snippet short, and is a type in the file that implements the validator
                public interface IValidator : {{validator}};

                public sealed class Validator
                {
                    public ValidationIssue Validate() =>
                        new ValidationIssue { Severity = ValidationIssueSeverity.Error, Field = "name" };

                    public ValidationIssue ValidateRows() =>
                        new ValidationIssue { Severity = ValidationIssueSeverity.Error, Field = "name", RowIndexes = [0] };
                }

                public static class Helper
                {
                    public static ValidationIssue Create() =>
                        new ValidationIssue { Severity = ValidationIssueSeverity.Error, Field = "name" };
                }
                """
        );

        // RowIndexes still need a ComponentId, which validation does not set
        var diagnostic = Assert.Single(diagnostics);
        Assert.StartsWith("This ValidationIssue sets RowIndexes but not ComponentId.", diagnostic.GetMessage());
    }

    [Fact]
    public async Task Projects_That_Are_Not_Apps_Are_Not_Analyzed()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Validator
                {
                    public ValidationIssue Validate() =>
                        new ValidationIssue { Severity = ValidationIssueSeverity.Error, Field = "name" };
                }
                """,
            isAltinnApp: false
        );

        Assert.Empty(diagnostics);
    }

    private static async Task<IReadOnlyList<Diagnostic>> Analyze(string source, bool isAltinnApp = true)
    {
        // Load the assembly the snippets use, so it is among the references.
        _ = typeof(Altinn.App.Core.Models.Validation.ValidationIssue).Assembly;
        _ = typeof(Altinn.Platform.Storage.Interface.Models.Instance).Assembly;

        var references = AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrWhiteSpace(assembly.Location))
            .Select(assembly => MetadataReference.CreateFromFile(assembly.Location));

        var compilation = CSharpCompilation.Create(
            "App",
            [CSharpSyntaxTree.ParseText(source, path: "/repo/App/Validator.cs")],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable
            )
        );
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        var options = new AnalyzerOptions([], new AltinnAppOptionsProvider(isAltinnApp));
        var diagnostics = await compilation
            .WithAnalyzers([new ValidationIssueDataElementAnalyzer()], options)
            .GetAnalyzerDiagnosticsAsync(CancellationToken.None);

        // The analyzer runs concurrently, so it reports in no fixed order.
        return diagnostics.OrderBy(d => d.Location.GetLineSpan().StartLinePosition).ToList();
    }
}
