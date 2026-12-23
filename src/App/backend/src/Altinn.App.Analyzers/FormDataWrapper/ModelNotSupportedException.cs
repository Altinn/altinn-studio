namespace Altinn.App.Analyzers;

/// <summary>
/// The generated form data wrapper cannot handle a data model. <see cref="Location"/> is the property that causes it,
/// when that is in source, so the warning shows there and can be suppressed there.
/// </summary>
public sealed class ModelNotSupportedException : NotSupportedException
{
    public ModelNotSupportedException(string message, IPropertySymbol? property = null, Exception? inner = null)
        : base(message, inner)
    {
        Location = property?.Locations.FirstOrDefault(l => l.IsInSource);
    }

    public Location? Location { get; }
}
