using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the settings of a folder of pages of a <see cref="FormsUiSettingsDocument"/> as a v9 app reads them: what
/// the folder is for. It either parses into a valid <see cref="V9UiSettings"/> or gives an
/// <see cref="AppFileProblem"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9UiSettingsParser
{
    internal const string DefaultDataTypeName = "defaultDataType";
    internal const string TypeName = "type";

    private readonly FormsUiSettingsDocument _document;

    /// <summary>A parser of the settings of a document.</summary>
    public V9UiSettingsParser(FormsUiSettingsDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses what the folder is for, or says what is wrong with it and where.</summary>
    public bool TryParse([NotNullWhen(true)] out V9UiSettings? value, [NotNullWhen(false)] out AppFileProblem? problem)
    {
        value = null;
        if (
            !TryReadText(DefaultDataTypeName, out string? dataType, out problem)
            || !TryReadText(TypeName, out string? type, out problem)
        )
        {
            return false;
        }

        value = new V9UiSettings(dataType, type);
        return true;
    }

    private bool TryReadText(string name, out string? text, [NotNullWhen(false)] out AppFileProblem? problem)
    {
        if (
            !AppFileJson.TryReadString(
                _document.Root,
                name,
                out text,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: false
            )
        )
        {
            problem = new AppFileProblem(wrong, "/" + name, _document.Range(at));
            return false;
        }

        problem = null;
        return true;
    }
}

/// <summary>
/// What a folder of pages of a v9 app is for, as <see cref="V9UiSettingsParser"/> gave it from its
/// <c>Settings.json</c>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9UiSettings
{
    internal V9UiSettings(string? defaultDataType, string? type)
    {
        DefaultDataType = defaultDataType;
        Type = type;
    }

    /// <summary>The data type the pages fill in, or <c>null</c> when none is written.</summary>
    public string? DefaultDataType { get; }

    /// <summary>
    /// What kind of pages the folder has, such as <c>subform</c>, or <c>null</c> when none is written: the pages of
    /// the task the folder is named for.
    /// </summary>
    public string? Type { get; }
}
