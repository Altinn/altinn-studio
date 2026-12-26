namespace Altinn.App.SourceGenerator.Integration.Tests.Models;

/// <summary>Only has numbers, of types that C# converts to each other</summary>
public class Measurement
{
    public long? Count { get; set; }

    public double? Share { get; set; }
}
