namespace Altinn.App.SourceGenerator.Integration.Tests.Models;

/// <summary>
/// The generator cannot read arrays, so this model has no generated wrapper (ALTINNAPP0003), and the others still do
/// </summary>
public class WithArrays
{
    public string? Note { get; set; }

    public string[]? Tags { get; set; }
}
