using System;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes the settings of a settings file into an <see cref="AppFileEdit"/>. Everything it does not change stays as
/// written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AppSettingsWriter
{
    private readonly AppFileEdit _edit;
    private readonly AppSettingsDocument _document;

    /// <summary>A writer into the changes of a document.</summary>
    public AppSettingsWriter(AppSettingsDocument document, AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        if (!ReferenceEquals(edit.Document, document))
        {
            throw new ArgumentException("The changes are not to that document.", nameof(edit));
        }

        _document = document;
        _edit = edit;
    }

    /// <summary>
    /// Removes a setting, whatever it is given. Returns whether the file gave it a value, which includes <c>null</c>.
    /// </summary>
    public bool Remove<T>(AppSetting<T> setting)
    {
        SerializationCompat.ThrowIfNull(setting, nameof(setting));
        if (!_document.TryFind(setting.Key, out AppSettingsDocument.Place place))
        {
            return false;
        }

        _edit.Json.Remove(place.Container, place.Property);
        return true;
    }

    /// <summary>
    /// Removes a key with whatever the file gives it, such as a whole section, and every key under it, however they
    /// are written, nested or flattened. Returns whether the file gave the key or a key under it anything.
    /// </summary>
    /// <param name="key">The configuration key, with <c>:</c> between a section and what is in it.</param>
    public bool RemoveAll(string key)
    {
        SerializationCompat.ThrowIfNull(key, nameof(key));
        return RemoveAll(_document.Root, null, key);
    }

    private bool RemoveAll(NanoJsonValue container, string? prefix, string key)
    {
        bool removed = false;
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            string written = prefix is null ? property.Name : prefix + ":" + property.Name;
            if (
                string.Equals(written, key, StringComparison.OrdinalIgnoreCase)
                || written.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase)
            )
            {
                _edit.Json.Remove(container, property);
                removed = true;
            }
            else if (
                property.Value.Type == NanoJsonType.Object
                && key.StartsWith(written + ":", StringComparison.OrdinalIgnoreCase)
            )
            {
                removed |= RemoveAll(property.Value, written, key);
            }
        }

        return removed;
    }

    /// <summary>
    /// Sets a flag setting in place when already written, or adds it to its section (creating missing sections as
    /// nested objects). Returns <c>false</c> without changing the edit when an ancestor section is repeated or is not a
    /// JSON object.
    /// </summary>
    public bool TrySet(AppSetting<bool> setting, bool value)
    {
        SerializationCompat.ThrowIfNull(setting, nameof(setting));
        string json = value ? "true" : "false";
        if (_document.TryFind(setting.Key, out AppSettingsDocument.Place existing))
        {
            _edit.Json.Replace(existing.Property.Value, json);
            return true;
        }

        string[] segments = setting.Key.Split(':');
        NanoJsonValue container = _document.Root;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            int count = AppFileJson.Find(container, segments[i], out NanoJsonProperty section, exactCase: false);
            if (count > 1)
            {
                return false;
            }

            if (count == 1)
            {
                if (section.Value.Type != NanoJsonType.Object)
                {
                    return false;
                }

                container = section.Value;
                continue;
            }

            _edit.Json.Add(container, segments[i], NestedObject(segments, i + 1, json));
            return true;
        }

        _edit.Json.Add(container, segments[segments.Length - 1], json);
        return true;
    }

    private static string NestedObject(string[] segments, int from, string valueJson)
    {
        var sb = new StringBuilder();
        int depth = 0;
        for (int i = from; i < segments.Length - 1; i++)
        {
            sb.Append("{\n");
            depth++;
            AppendIndent(sb, depth);
            sb.Append(NanoJsonEdit.Quote(segments[i])).Append(": ");
        }

        sb.Append("{\n");
        depth++;
        AppendIndent(sb, depth);
        sb.Append(NanoJsonEdit.Quote(segments[segments.Length - 1])).Append(": ").Append(valueJson).Append('\n');
        while (depth > 0)
        {
            depth--;
            AppendIndent(sb, depth);
            sb.Append('}');
            if (depth > 0)
            {
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    private static void AppendIndent(StringBuilder sb, int depth)
    {
        for (int i = 0; i < depth; i++)
        {
            sb.Append("  ");
        }
    }
}
