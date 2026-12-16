using System;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes the launch settings of an app's project into an <see cref="AppFileEdit"/>. Everything it does not change stays
/// as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class LaunchSettingsWriter
{
    internal const string IisSettingsName = "iisSettings";
    internal const string ApplicationUrlName = "applicationUrl";

    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public LaunchSettingsWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    private LaunchSettingsDocument Document =>
        _edit.Document as LaunchSettingsDocument
        ?? throw new InvalidOperationException("The changes are not to launch settings.");

    /// <summary>
    /// Removes the settings of IIS Express, which only Visual Studio reads, and only for a profile that runs the app in
    /// IIS Express, every time they are written. Returns whether they were.
    /// </summary>
    public bool RemoveIisSettings() => RemoveAll(Document.Root, IisSettingsName);

    /// <summary>Removes a launch profile from the file.</summary>
    public void Remove(LaunchProfileEntry profile)
    {
        Own(profile);
        _edit.Json.Remove(profile.Document.ProfilesValue, profile.Property);
    }

    /// <summary>
    /// Gives a launch profile the name it is found by, and leaves what it says as written. No other profile should have
    /// the name, ignoring case, or <c>dotnet run --launch-profile</c> refuses to choose.
    /// </summary>
    public void SetName(LaunchProfileEntry profile, string name)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        Own(profile);
        _edit.Json.Rename(profile.Document.ProfilesValue, profile.Property, name);
    }

    /// <summary>
    /// Removes the addresses a profile has the app listen on, every time they are written. Returns whether they were.
    /// </summary>
    public bool RemoveApplicationUrl(LaunchProfileEntry profile)
    {
        Own(profile);
        return RemoveAll(profile.Node, ApplicationUrlName);
    }

    /// <summary>Sets whether <c>dotnet run</c> says what it is doing while it builds, when it starts the profile.</summary>
    /// <exception cref="InvalidOperationException">It is written more than once, so the profile did not parse.</exception>
    public void SetDotNetRunMessages(LaunchProfileEntry profile, bool value)
    {
        Own(profile);
        const string name = LaunchSettingsParser.DotNetRunMessagesName;
        string json = value ? "true" : "false";
        switch (AppFileJson.Find(profile.Node, name, out NanoJsonProperty written, exactCase: true))
        {
            case 0:
                _edit.Json.Add(profile.Node, name, json);
                break;
            case 1:
                _edit.Json.Replace(written.Value, json);
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }

    /// <summary>
    /// Adds a profile that <c>dotnet run</c> starts the project with in an ASP.NET Core environment, as the app template
    /// writes it: it says what it does while it builds, and opens no browser. No other profile should have the name,
    /// ignoring case, or <c>dotnet run --launch-profile</c> refuses to choose.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file has no place for profiles.</exception>
    public void AddProjectProfile(string name, string environment)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        SerializationCompat.ThrowIfNull(environment, nameof(environment));
        LaunchSettingsDocument document = Document;
        if (document.Problems.Count > 0)
        {
            throw new InvalidOperationException("The file has no place for profiles that dotnet run reads.");
        }

        NanoJsonValue profiles = document.ProfilesValue;
        if (profiles.Type == NanoJsonType.Object)
        {
            _edit.Json.Add(profiles, name, Profile(environment, string.Empty));
            return;
        }

        string json = "{\n  " + NanoJsonEdit.Quote(name) + ": " + Profile(environment, "  ") + "\n}";
        if (profiles.Type == NanoJsonType.Null)
        {
            _edit.Json.Replace(profiles, json);
        }
        else
        {
            _edit.Json.Add(document.Root, LaunchSettingsDocument.ProfilesName, json);
        }
    }

    // The profile as JSON text on several lines, each after the first indented as given.
    private static string Profile(string environment, string indentation) =>
        new StringBuilder()
            .Append("{\n")
            .Append(indentation)
            .Append("  \"commandName\": \"Project\",\n")
            .Append(indentation)
            .Append("  \"dotnetRunMessages\": true,\n")
            .Append(indentation)
            .Append("  \"launchBrowser\": false,\n")
            .Append(indentation)
            .Append("  \"environmentVariables\": {\n")
            .Append(indentation)
            .Append("    \"ASPNETCORE_ENVIRONMENT\": ")
            .Append(NanoJsonEdit.Quote(environment))
            .Append('\n')
            .Append(indentation)
            .Append("  }\n")
            .Append(indentation)
            .Append('}')
            .ToString();

    // dotnet run reads the last of a setting written more than once, so every one of them goes.
    private bool RemoveAll(NanoJsonValue container, string name)
    {
        bool written = false;
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            if (property.IsPropertyName(name.AsSpan()))
            {
                _edit.Json.Remove(container, property);
                written = true;
            }
        }

        return written;
    }

    private void Own(LaunchProfileEntry profile)
    {
        SerializationCompat.ThrowIfNull(profile, nameof(profile));
        if (!ReferenceEquals(profile.Document, _edit.Document))
        {
            throw new ArgumentException("The profile is not from the document being changed.", nameof(profile));
        }
    }
}
