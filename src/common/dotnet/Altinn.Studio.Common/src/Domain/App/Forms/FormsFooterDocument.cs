using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>The footer shown below the app's pages.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsFooterDocument : IAppDocument
{
    private readonly JsonObjectFile _file;

    private FormsFooterDocument(JsonObjectFile file)
    {
        _file = file;
        int count = AppFileJson.Find(file.Root, "footer", out var footer, exactCase: true);
        if (count > 1)
            Problems = [new AppFileProblem(AppFileProblemKind.Repeated, "/footer", file.Range(footer.Value))];
        else if (footer.Value.Type == NanoJsonType.Array)
            Items = footer.Value;
    }

    internal NanoJsonValue Items { get; }

    /// <inheritdoc />
    public TextContent Content => _file.Content;

    /// <inheritdoc />
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>Reads the footer as a JSON object.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsFooterDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out var file, out error) ? new FormsFooterDocument(file) : null;
        return document is not null;
    }

    /// <inheritdoc />
    public AppFileEdit Edit() => new(this, Content);

    internal TextRange Range(NanoJsonValue value) => _file.Range(value);

    internal NanoJsonValue Root => _file.Root;
}
