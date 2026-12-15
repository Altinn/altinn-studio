using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the launch profiles of a <see cref="LaunchSettingsDocument"/> as <c>dotnet run</c> reads them. A profile either
/// parses into a valid <see cref="LaunchProfile"/> or gives an <see cref="AppFileProblem"/>, and one that does not parse
/// does not keep the others from being parsed.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class LaunchSettingsParser
{
    internal const string CommandNameName = "commandName";
    internal const string DotNetRunMessagesName = "dotnetRunMessages";

    private readonly LaunchSettingsDocument _document;

    /// <summary>A parser of the launch profiles of a document.</summary>
    public LaunchSettingsParser(LaunchSettingsDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one launch profile, or says what is wrong with it and where.</summary>
    public bool TryParse(
        LaunchProfileEntry profile,
        [NotNullWhen(true)] out LaunchProfile? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(profile, nameof(profile));
        if (!ReferenceEquals(profile.Document, _document))
        {
            throw new ArgumentException("The profile is not from the document this parser reads.", nameof(profile));
        }

        value = null;
        string path = "/" + LaunchSettingsDocument.ProfilesName + "/" + Escape(profile.Name);
        if (profile.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, profile.Range);
            return false;
        }

        if (TryRead(profile, CommandNameName, NanoJsonType.String, path, out NanoJsonValue command) is { } wrongCommand)
        {
            problem = wrongCommand;
            return false;
        }

        if (
            TryRead(profile, DotNetRunMessagesName, NanoJsonType.Boolean, path, out NanoJsonValue messages) is
            { } wrongMessages
        )
        {
            problem = wrongMessages;
            return false;
        }

        value = new LaunchProfile(
            command.TryGetString(out string? commandName) ? commandName : null,
            messages.Type == NanoJsonType.Boolean ? messages.GetBool() : null
        );
        problem = null;
        return true;
    }

    // A setting of a profile: nothing when it is not written, a string that is null, or a value of its type. dotnet run
    // fails to read a profile with a setting of another type, and gives a boolean no null. The problem when it is not.
    private AppFileProblem? TryRead(
        LaunchProfileEntry profile,
        string name,
        NanoJsonType type,
        string path,
        out NanoJsonValue value
    )
    {
        int count = LaunchSettingsDocument.Find(profile.Node, name, out NanoJsonProperty written);
        value = written.Value;
        if (count > 1)
        {
            return new AppFileProblem(AppFileProblemKind.Repeated, path + "/" + name, _document.Range(value));
        }

        if (count == 0 || value.Type == type || (value.Type == NanoJsonType.Null && type == NanoJsonType.String))
        {
            return null;
        }

        return new AppFileProblem(AppFileProblemKind.WrongType, path + "/" + name, _document.Range(value));
    }

    // A name as a step of a JSON pointer.
    private static string Escape(string name) =>
        new StringBuilder(name).Replace("~", "~0").Replace("/", "~1").ToString();
}

/// <summary>
/// A launch profile as <c>dotnet run</c> reads it: what of it decides how the app is started. Only the parser creates
/// one.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record LaunchProfile
{
    internal LaunchProfile(string? commandName, bool? dotNetRunMessages)
    {
        CommandName = commandName;
        DotNetRunMessages = dotNetRunMessages;
    }

    /// <summary>
    /// How the profile starts the app, such as <c>Project</c>, which <c>dotnet run</c> runs, or <c>IISExpress</c>, which
    /// only Visual Studio does. <c>null</c> when it is not written.
    /// </summary>
    public string? CommandName { get; }

    /// <summary>
    /// Whether <c>dotnet run</c> says what it is doing while it builds, or <c>null</c> when it is not written, which is
    /// as false.
    /// </summary>
    public bool? DotNetRunMessages { get; }
}
