using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the layout sets of a <see cref="FormsLayoutSetsDocument"/> as a v8 app reads them. A layout set either
/// parses into a valid <see cref="V8LayoutSet"/> or gives an <see cref="AppFileProblem"/>, and one that does not parse
/// does not keep the others from being parsed.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8LayoutSetsParser
{
    internal const string IdName = "id";
    internal const string DataTypeName = "dataType";
    internal const string TypeName = "type";
    internal const string TasksName = "tasks";

    private readonly FormsLayoutSetsDocument _document;

    /// <summary>A parser of the layout sets of a document.</summary>
    public V8LayoutSetsParser(FormsLayoutSetsDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one layout set, or says what is wrong with it and where.</summary>
    public bool TryParse(
        LayoutSetEntry set,
        [NotNullWhen(true)] out V8LayoutSet? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(set, nameof(set));
        if (!ReferenceEquals(set.Document, _document))
        {
            throw new ArgumentException("The layout set is not from the document this parser reads.", nameof(set));
        }

        value = null;
        if (set.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, set.Path, set.Range);
            return false;
        }

        if (
            !TryReadText(set, IdName, out string? id, out problem)
            || !TryReadText(set, DataTypeName, out string? dataType, out problem)
            || !TryReadText(set, TypeName, out string? type, out problem)
            || !TryReadTasks(set, out ValueList<string> tasks, out problem)
        )
        {
            return false;
        }

        if (id is null || id.Length == 0)
        {
            problem = new AppFileProblem(AppFileProblemKind.Missing, set.Path + "/" + IdName, set.Range);
            return false;
        }

        value = new V8LayoutSet(id, dataType, type, tasks);
        return true;
    }

    /// <summary>
    /// Parses the settings of every page of the app, or says what is wrong with them and where. They are
    /// <c>null</c> when the file has none.
    /// </summary>
    public bool TryParseUiSettings(out V8UiSettings? value, [NotNullWhen(false)] out AppFileProblem? problem)
    {
        value = null;
        problem = null;
        string path = "/" + FormsLayoutSetsDocument.UiSettingsName;
        int count = AppFileJson.Find(
            _document.Root,
            FormsLayoutSetsDocument.UiSettingsName,
            out NanoJsonProperty written,
            exactCase: true
        );
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path, _document.Range(written.Value));
            return false;
        }

        if (count == 0 || written.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (written.Value.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(written.Value));
            return false;
        }

        if (written.Value.Count > 0)
        {
            value = new V8UiSettings(_document, written.Value);
        }

        return true;
    }

    private bool TryReadText(
        LayoutSetEntry set,
        string name,
        out string? text,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        if (
            !AppFileJson.TryReadString(
                set.Node,
                name,
                out text,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: true
            )
        )
        {
            problem = new AppFileProblem(wrong, set.Path + "/" + name, _document.Range(at));
            return false;
        }

        problem = null;
        return true;
    }

    private bool TryReadTasks(
        LayoutSetEntry set,
        out ValueList<string> tasks,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        tasks = [];
        problem = null;
        string path = set.Path + "/" + TasksName;
        int count = AppFileJson.Find(set.Node, TasksName, out NanoJsonProperty written, exactCase: true);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path, _document.Range(written.Value));
            return false;
        }

        if (count == 0 || written.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (written.Value.Type != NanoJsonType.Array)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(written.Value));
            return false;
        }

        var read = new string[written.Value.Count];
        int index = 0;
        foreach (NanoJsonValue task in written.Value.EnumerateArray())
        {
            if (!task.TryGetString(out string taskId))
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, path + "/" + index, _document.Range(task));
                return false;
            }

            read[index++] = taskId;
        }

        tasks = new ValueList<string>(read);
        return true;
    }
}

/// <summary>
/// The settings of every page of a v8 app, as <see cref="V8LayoutSetsParser"/> gave them from <c>uiSettings</c> of the
/// layout sets: such as whether the close button is hidden. v9 reads the same settings from <c>App/ui/Settings.json</c>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8UiSettings
{
    private readonly FormsLayoutSetsDocument _document;
    private readonly NanoJsonValue _value;

    internal V8UiSettings(FormsLayoutSetsDocument document, NanoJsonValue value)
    {
        _document = document;
        _value = value;
        Content = TextContent.From(value.ToString() + "\n");
    }

    /// <summary>The settings as a file of their own, written as they are written in the layout sets.</summary>
    public TextContent Content { get; }

    /// <summary>Whether a settings file says the same, however it is written.</summary>
    public bool SameAs(FormsUiSettingsDocument file)
    {
        SerializationCompat.ThrowIfNull(file, nameof(file));
        return AppFileJson.SameValue(_value, file.Root);
    }

    /// <summary>
    /// Parses <c>uiSettings.validationOnNavigation</c> from legacy <c>layout-sets.json</c>. Returns <c>null</c> when
    /// absent, or an <see cref="AppFileProblem"/> when invalid.
    /// </summary>
    public bool TryParseValidationOnNavigation(
        out V9NavigationValidation? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    ) =>
        V9NavigationValidation.TryRead(
            _value,
            "/" + FormsLayoutSetsDocument.UiSettingsName + "/" + V9NavigationValidation.ValidationOnNavigationName,
            _document.Range,
            out value,
            out problem
        );
}

/// <summary>
/// A declaration in the v8 UI mapping. IDs are case-sensitive. The same task can occur more than once,
/// even in the same set. A declaration alone does not establish that its folder or data type exists.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8LayoutSet(string Id, string? DataType, string? Type, ValueList<string> Tasks);
