using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>
/// Files of an app that a migration takes as they are, by where they are: it moves, deletes and copies them, and
/// does not look into them. Everything in a UI folder that moves to another folder is such a set. A file whose
/// content means something to a migration has a document in the domain model, and is declared as that.
/// </summary>
internal sealed class RawFiles(string pattern) : AppFileKind(new FilePattern(pattern))
{
    private static readonly object _nothingToOpen = new();

    // A raw file has no document. Every file can be read as one.
    internal override object Open(ReadOnlySpan<byte> utf8) => _nothingToOpen;
}

/// <summary>Reaches the raw files a migration declared to read.</summary>
internal sealed class RawInput
{
    internal RawInput(Declared<RawFiles> declared, bool fromSource) => (Declared, FromSource) = (declared, fromSource);

    internal Declared<RawFiles> Declared { get; }
    internal bool FromSource { get; }
}

/// <summary>Reaches the raw files a migration declared to edit.</summary>
internal sealed class RawEdit
{
    internal RawEdit(Declared<RawFiles> declared) => Declared = declared;

    internal Declared<RawFiles> Declared { get; }
}

/// <summary>A raw file a migration reads: the path the app has it at, and its bytes.</summary>
internal sealed record RawSource(AppPath Path, ReadOnlyMemory<byte> Bytes);

/// <summary>
/// A raw file a migration edits: the path the app has it at, and its bytes, which the migration replaces with the
/// bytes it wants the file to have.
/// </summary>
internal sealed class RawFile : IOpenFile
{
    private readonly ReadOnlyMemory<byte> _opened;

    internal RawFile(AppPath path, ReadOnlyMemory<byte> bytes)
    {
        Path = path;
        _opened = bytes;
        Bytes = bytes;
    }

    public AppPath Path { get; }

    /// <summary>The bytes as the run has left them so far.</summary>
    public ReadOnlyMemory<byte> Bytes { get; private set; }

    /// <summary>Gives the file other bytes.</summary>
    public void Replace(ReadOnlyMemory<byte> bytes) => Bytes = bytes;

    AppFileContent? IOpenFile.Changed()
    {
        if (Bytes.Span.SequenceEqual(_opened.Span))
            return null;
        var bytes = Bytes.ToArray();
        return new AppFileContent(() => bytes);
    }
}
