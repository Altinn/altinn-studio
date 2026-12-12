using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>One observed file. Evidence and replacements both refer to this exact input.</summary>
internal sealed class MetadataRevision
{
    private readonly byte[] _content;
    private readonly string _file;

    internal MetadataRevision(string root, AppFilePath path, byte[] content)
    {
        if (!path.Is(AppPaths.Metadata))
            throw new ArgumentException("Expected the app metadata path.", nameof(path));

        Path = path;
        _file = System.IO.Path.Combine(root, path.Value);
        _content = content;
        Bindings = Parse(content, out var invalidEncoding);
        InvalidEncoding = invalidEncoding;
    }

    internal AppFilePath Path { get; }
    internal MetadataBindings? Bindings { get; }
    internal bool InvalidEncoding { get; }

    internal bool Matches(ReadOnlySpan<byte> content) => content.SequenceEqual(_content);

    internal DocumentEdit Replace(string text) => Utf8TextFile.ReplaceSource(_file, [.. _content], text);

    internal static MetadataBindings? Parse(ReadOnlySpan<byte> bytes) => Parse(bytes, out _);

    private static MetadataBindings? Parse(ReadOnlySpan<byte> bytes, out bool invalidEncoding)
    {
        try
        {
            invalidEncoding = false;
            return MetadataBindings.Parse(Utf8TextFile.Decode(bytes).Text);
        }
        catch (DecoderFallbackException)
        {
            invalidEncoding = true;
            return null;
        }
    }
}
