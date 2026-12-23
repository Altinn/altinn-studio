namespace Altinn.App.SourceGenerator.Integration.Tests.Models;

/// <summary>
/// The generator cannot read arrays, so this model has no generated wrapper (ALTINNAPP0003), and the others still do
/// </summary>
public class WithArrays
{
    public string? Note { get; set; }

    // This model has no generated wrapper on purpose
#pragma warning disable ALTINNAPP0003
    public string[]? Tags { get; set; }
#pragma warning restore ALTINNAPP0003
}
