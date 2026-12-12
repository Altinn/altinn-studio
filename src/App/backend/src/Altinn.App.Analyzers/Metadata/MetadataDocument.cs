using Altinn.Studio.Common.Serialization;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.App.Analyzers.Metadata;

/// <summary>
/// One read of applicationmetadata.json. The analyzer keeps the JSON reader alive while its checks
/// inspect the root. Locations refer to the same source text as the parsed values.
/// </summary>
internal sealed class MetadataDocument(string path, SourceText source, NanoJsonValue root, MetadataBindings bindings)
{
    internal NanoJsonValue Root { get; } = root;
    internal MetadataBindings Bindings { get; } = bindings;

    internal Location LocationOf(NanoJsonValue value) => LocationOf(value.Start, value.End);

    internal Location LocationOf(int start, int end)
    {
        var span = TextSpan.FromBounds(start, end);
        return Location.Create(path, span, source.Lines.GetLinePositionSpan(span));
    }
}
