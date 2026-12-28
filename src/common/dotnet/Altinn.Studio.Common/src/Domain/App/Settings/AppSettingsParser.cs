using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the settings of an <see cref="AppSettingsDocument"/> as an app reads them, which is as .NET configuration
/// binds them: a value written as text, a number or <c>true</c> and <c>false</c> is a text that is then read as the
/// type of the setting. A setting either parses into a valid value or gives an <see cref="AppFileProblem"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AppSettingsParser
{
    private readonly AppSettingsDocument _document;

    /// <summary>A parser of the settings of a document.</summary>
    public AppSettingsParser(AppSettingsDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>
    /// Whether the file writes the setting, nested or flattened and ignoring case, whatever value it gives it
    /// (including <c>null</c>).
    /// </summary>
    public bool IsConfigured<T>(AppSetting<T> setting)
    {
        SerializationCompat.ThrowIfNull(setting, nameof(setting));
        return _document.TryFind(setting.Key, out _);
    }

    /// <summary>
    /// Every key the file gives a value that is not an object or a list, as it is written, nested or flattened, in the
    /// order it is written. Settings that no version of the app library declares are among them, such as those of a
    /// library the app uses.
    /// </summary>
    public ValueList<string> Keys() => [.. _document.Keys];

    /// <summary>
    /// Reads a flag written as a boolean under its named sections, with the exact spelling of each name.
    /// Unlike configuration binding this distinguishes a boolean from a string such as "true".
    /// </summary>
    public bool TryParseBooleanLiteral(
        AppSetting<bool> setting,
        out bool? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(setting, nameof(setting));
        value = null;
        problem = null;
        NanoJsonValue node = _document.Root;
        foreach (string name in setting.Key.Split(':'))
        {
            if (node.Type != NanoJsonType.Object)
                return true;
            int count = AppFileJson.Find(node, name, out var property, exactCase: true);
            if (count == 0)
                return true;
            node = property.Value;
            if (count > 1)
            {
                problem = new AppFileProblem(AppFileProblemKind.Repeated, setting.Key, _document.Range(node));
                return false;
            }
        }
        if (node.Type is NanoJsonType.Null or NanoJsonType.Object or NanoJsonType.Array)
            return true;
        if (!node.TryGetBool(out bool flag))
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, setting.Key, _document.Range(node));
            return false;
        }
        value = flag;
        return true;
    }

    /// <summary>
    /// Parses one setting. The value is <c>null</c> when the file does not give the setting one, which includes giving
    /// it <c>null</c>. A value that cannot be read as the type of the setting is a problem.
    /// </summary>
    public bool TryParse<T>(
        AppSetting<T> setting,
        out AppSettingValue<T>? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(setting, nameof(setting));
        value = null;
        problem = null;
        if (
            !_document.TryFind(setting.Key, out AppSettingsDocument.Place place)
            || place.Property.Value.Type == NanoJsonType.Null
        )
        {
            return true;
        }

        NanoJsonValue written = place.Property.Value;
        TextRange range = _document.Range(written);
        // Configuration has a text for every value: a number and true and false as they are written.
        string text = written.TryGetString(out string quoted)
            ? quoted
            : _document.Content.Value.Substring(written.Start, written.End - written.Start);
        if (setting.TryBind(text, out T bound))
        {
            value = new AppSettingValue<T>(bound, range);
            return true;
        }

        problem = new AppFileProblem(AppFileProblemKind.WrongType, setting.Key, range);
        return false;
    }

    /// <summary>
    /// Finds the object section at a configuration <paramref name="path"/>, ignoring case and matching flattened
    /// <c>:</c>-delimited keys as .NET configuration does. Gives <c>false</c> when the path is absent or not an
    /// object.
    /// </summary>
    public bool TryFindSection(string path, [NotNullWhen(true)] out AppSettingsSection? section)
    {
        SerializationCompat.ThrowIfNull(path, nameof(path));
        section = null;
        if (path.Length == 0)
        {
            return false;
        }

        NanoJsonValue current = _document.Root;
        string actualPath = string.Empty;
        string[] segments = path.Split(':');
        int consumed = 0;

        while (consumed < segments.Length)
        {
            if (current.Type != NanoJsonType.Object)
            {
                return false;
            }

            bool found = false;
            for (int take = segments.Length - consumed; take >= 1; take--)
            {
                string candidate = string.Join(":", segments, consumed, take);
                if (TryGetDirectProperty(current, candidate, out NanoJsonProperty property))
                {
                    current = property.Value;
                    actualPath = actualPath.Length == 0 ? property.Name : actualPath + ":" + property.Name;
                    consumed += take;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        if (current.Type != NanoJsonType.Object)
        {
            return false;
        }

        section = CreateSection(current, actualPath);
        return true;
    }

    /// <summary>
    /// Every object section written in the document, in pre-order, with its written <c>:</c>-delimited path. Objects
    /// inside arrays are not sections.
    /// </summary>
    public ValueList<AppSettingsSection> Sections()
    {
        var sections = new List<AppSettingsSection>();
        CollectSections(_document.Root, null, sections);
        return [.. sections];
    }

    /// <summary>
    /// Parses a direct property of <paramref name="section"/> whose value is written either as a single string or as a
    /// JSON array of strings, ignoring case in <paramref name="key"/>. Gives <c>null</c> when absent or <c>null</c>.
    /// </summary>
    public bool TryParseStrings(
        AppSettingsSection section,
        string key,
        out ValueList<string>? values,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(section, nameof(section));
        SerializationCompat.ThrowIfNull(key, nameof(key));
        if (!ReferenceEquals(section.Document, _document))
        {
            throw new ArgumentException("The section is not from the document this parser reads.", nameof(section));
        }

        values = null;
        problem = null;
        string fullPath = section.Path + ":" + key;
        int count = AppFileJson.Find(section.Node, key, out NanoJsonProperty property, exactCase: false);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, fullPath, _document.Range(property.Value));
            return false;
        }

        if (count == 0 || property.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (property.Value.TryGetString(out string single))
        {
            values = [single];
            return true;
        }

        if (property.Value.Type != NanoJsonType.Array)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, fullPath, _document.Range(property.Value));
            return false;
        }

        var items = new string[property.Value.Count];
        int index = 0;
        foreach (NanoJsonValue item in property.Value.EnumerateArray())
        {
            if (!item.TryGetString(out string text))
            {
                problem = new AppFileProblem(
                    AppFileProblemKind.WrongType,
                    fullPath + ":" + index,
                    _document.Range(item)
                );
                return false;
            }

            items[index++] = text;
        }

        values = new ValueList<string>(items);
        return true;
    }

    private void CollectSections(NanoJsonValue container, string? parentPath, List<AppSettingsSection> sections)
    {
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            if (property.Value.Type != NanoJsonType.Object)
            {
                continue;
            }

            string path = parentPath is null ? property.Name : parentPath + ":" + property.Name;
            sections.Add(CreateSection(property.Value, path));
            CollectSections(property.Value, path, sections);
        }
    }

    private AppSettingsSection CreateSection(NanoJsonValue node, string path)
    {
        var keys = new List<string>();
        foreach (NanoJsonProperty property in node.EnumerateObject())
        {
            keys.Add(property.Name);
        }

        return new AppSettingsSection(_document, node, path, _document.Range(node), [.. keys]);
    }

    private static bool TryGetDirectProperty(NanoJsonValue container, string name, out NanoJsonProperty found)
    {
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                found = property;
                return true;
            }
        }

        found = default;
        return false;
    }
}
