using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A settings file of an app, such as <c>appsettings.json</c>, as it is written. It knows where each setting is
/// written and nothing of what it means: <see cref="AppSettingsParser"/> gives a setting as the app reads it, and
/// <see cref="AppSettingsWriter"/> changes the file through <see cref="Edit"/>.
/// </summary>
/// <remarks>
/// An app reads the file as .NET configuration does. A value has a key made of the names of the objects it is in and
/// its own name, with <c>:</c> between them, and a name can be written with <c>:</c> in it to the same effect. Keys
/// ignore case. A key that the file gives two values is one the app does not start with.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AppSettingsDocument : IAppDocument
{
    private readonly JsonObjectFile _file;
    private readonly Dictionary<string, Place> _places = new(StringComparer.OrdinalIgnoreCase);

    private AppSettingsDocument(JsonObjectFile file)
    {
        _file = file;
        var problems = new List<AppFileProblem>();
        Find(file.Root, null, problems);
        Problems = [.. problems];
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>What kept the document from finding its settings: a key that is given a value more than once.</summary>
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out AppSettingsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new AppSettingsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out AppSettingsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new AppSettingsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    internal NanoJsonValue Root => _file.Root;

    // Where the value of a key is written, when the file gives it one.
    internal bool TryFind(string key, out Place place) => _places.TryGetValue(key, out place);

    internal TextRange Range(NanoJsonValue value) => _file.Range(value);

    // The values written in an object, and in the objects in it. A list is read as values of its own with their
    // position as name, which no setting declared so far is, so lists are left out.
    private void Find(NanoJsonValue container, string? prefix, List<AppFileProblem> problems)
    {
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            string key = prefix is null ? property.Name : prefix + ":" + property.Name;
            if (property.Value.Type == NanoJsonType.Object)
            {
                Find(property.Value, key, problems);
            }
            else if (property.Value.Type != NanoJsonType.Array)
            {
                if (_places.ContainsKey(key))
                {
                    problems.Add(new AppFileProblem(AppFileProblemKind.Repeated, key, Range(property.Value)));
                }
                else
                {
                    _places.Add(key, new Place(container, property));
                }
            }
        }
    }

    // A value with the object it is written in.
    internal readonly struct Place
    {
        public Place(NanoJsonValue container, NanoJsonProperty property)
        {
            Container = container;
            Property = property;
        }

        public NanoJsonValue Container { get; }
        public NanoJsonProperty Property { get; }
    }
}
