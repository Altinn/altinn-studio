using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The launch settings of an app's project (<c>Properties/launchSettings.json</c>) as they are written. <c>dotnet run</c>
/// and the IDEs read them to start the app on a developer's machine. The document knows where the launch profiles are
/// written and nothing of what they mean: <see cref="LaunchSettingsParser"/> gives what a profile says, and
/// <see cref="LaunchSettingsWriter"/> changes the file through <see cref="Edit"/>.
/// </summary>
/// <remarks>
/// <c>dotnet run</c> matches the names of settings as they are spelled, and takes the last of two with the same name.
/// It finds a profile by its name ignoring case.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class LaunchSettingsDocument : IAppDocument
{
    internal const string ProfilesName = "profiles";

    private readonly JsonObjectFile _file;

    private LaunchSettingsDocument(JsonObjectFile file)
    {
        _file = file;
        var problems = new List<AppFileProblem>();
        var entries = new List<LaunchProfileEntry>();
        int count = Find(file.Root, ProfilesName, out NanoJsonProperty written);
        if (count > 1)
        {
            problems.Add(new AppFileProblem(AppFileProblemKind.Repeated, "/" + ProfilesName, Range(written.Value)));
        }
        else if (count == 1 && written.Value.Type == NanoJsonType.Object)
        {
            ProfilesValue = written.Value;
            using var lines = new TextLines(Content.Value);
            foreach (NanoJsonProperty profile in written.Value.EnumerateObject())
            {
                var range = lines.Range(profile.Key.Start, profile.Value.End);
                entries.Add(new LaunchProfileEntry(this, profile, range));
            }
        }
        else if (count == 1 && written.Value.Type == NanoJsonType.Null)
        {
            ProfilesValue = written.Value;
        }
        else if (count == 1)
        {
            problems.Add(new AppFileProblem(AppFileProblemKind.WrongType, "/" + ProfilesName, Range(written.Value)));
        }

        Profiles = [.. entries];
        Problems = [.. problems];
    }

    /// <summary>The text of a file with no settings, to create one from.</summary>
    public static TextContent Empty { get; } = TextContent.From("{}\n");

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>
    /// The launch profiles, in the order they are written, each a place to read from and to write to. Empty when the
    /// file has none, and when <see cref="Problems"/> says why they could not be found.
    /// </summary>
    public ValueList<LaunchProfileEntry> Profiles { get; }

    /// <summary>
    /// What kept the document from finding its parts: <c>profiles</c> written twice, or not written as an object.
    /// </summary>
    public ValueList<AppFileProblem> Problems { get; }

    // The file as an object, for settings that apply to the whole file.
    internal NanoJsonValue Root => _file.Root;

    // What profiles is written as: an object, null, or nothing when it is not written.
    internal NanoJsonValue ProfilesValue { get; }

    /// <summary>
    /// The profiles that <c>dotnet run --launch-profile</c> finds by a name. It refuses to choose when it finds more
    /// than one.
    /// </summary>
    public ValueList<LaunchProfileEntry> Named(string name)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        var named = new List<LaunchProfileEntry>();
        foreach (LaunchProfileEntry profile in Profiles)
        {
            if (string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                named.Add(profile);
            }
        }

        return [.. named];
    }

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out LaunchSettingsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new LaunchSettingsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out LaunchSettingsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new LaunchSettingsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    // Where a value is written. The parser asks when it has a problem to report.
    internal TextRange Range(NanoJsonValue value) => _file.Range(value);

    // How many properties of an object have a name as it is spelled, and the last of them, which dotnet run reads.
    internal static int Find(NanoJsonValue container, string name, out NanoJsonProperty last)
    {
        last = default;
        if (container.Type != NanoJsonType.Object)
        {
            return 0;
        }

        int count = 0;
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            if (property.IsPropertyName(name.AsSpan()))
            {
                last = property;
                count++;
            }
        }

        return count;
    }
}

/// <summary>
/// One launch profile in a launch settings file: its name, and a place to read from and to write to. What the profile
/// says is for <see cref="LaunchSettingsParser"/> to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class LaunchProfileEntry
{
    internal LaunchProfileEntry(LaunchSettingsDocument document, NanoJsonProperty property, TextRange range)
    {
        Document = document;
        Property = property;
        Range = range;
        Name = property.Name;
    }

    /// <summary>The name the profile is written under, which an IDE shows and <c>--launch-profile</c> takes.</summary>
    public string Name { get; }

    /// <summary>Where the profile is written, from its name.</summary>
    public TextRange Range { get; }

    internal LaunchSettingsDocument Document { get; }

    internal NanoJsonProperty Property { get; }

    internal NanoJsonValue Node => Property.Value;
}
