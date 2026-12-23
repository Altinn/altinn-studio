using Altinn.App.Analyzers;
using Microsoft.CodeAnalysis;

namespace Altinn.App.SourceGenerator.Tests;

/// <summary>
/// An exception in the generator for one model is reported as ALTINNAPP0004 instead of dropping all its output
/// </summary>
public class GeneratorFailureTests
{
    private static readonly ModelPathNode _node = new("", "", "global::Test.Skjema", false, []);

    [Fact]
    public void ReadingTheModelThrows_ReportsALTINNAPP0004AndGeneratesNothing()
    {
        var wrapper = GeneratedWrapper.Create(
            "Test.Skjema",
            Location.None,
            () => throw new InvalidOperationException("reading failed"),
            _ => "unused"
        );

        AssertFailed(wrapper, "InvalidOperationException: reading failed");
    }

    [Fact]
    public void GeneratingTheSourceThrows_ReportsALTINNAPP0004AndGeneratesNothing()
    {
        var wrapper = GeneratedWrapper.Create(
            "Test.Skjema",
            Location.None,
            () => _node,
            _ => throw new ArgumentException("generating failed")
        );

        AssertFailed(wrapper, "ArgumentException: generating failed");
    }

    [Fact]
    public void Cancellation_IsNotReported()
    {
        Assert.Throws<OperationCanceledException>(() =>
            GeneratedWrapper.Create("Test.Skjema", Location.None, () => throw new OperationCanceledException(), _ => "")
        );
    }

    [Fact]
    public void NoFailure_GivesTheSourceAndNoDiagnostic()
    {
        var wrapper = GeneratedWrapper.Create("Test.Skjema", Location.None, () => _node, _ => "source");

        Assert.Null(wrapper.Diagnostic);
        Assert.Equal("source", wrapper.SourceText);
        Assert.NotNull(wrapper.HintName);
    }

    private static void AssertFailed(GeneratedWrapper wrapper, string expectedError)
    {
        Assert.Null(wrapper.SourceText);
        Assert.Null(wrapper.HintName);
        var diagnostic = Assert.IsType<Diagnostic>(wrapper.Diagnostic, exactMatch: false);
        Assert.Equal("ALTINNAPP0004", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        var message = diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("Test.Skjema", message);
        Assert.Contains(expectedError, message);
    }
}
