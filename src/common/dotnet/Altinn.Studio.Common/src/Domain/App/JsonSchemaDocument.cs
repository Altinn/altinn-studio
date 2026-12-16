using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Any JSON object file of an app, read for its root <c>$schema</c> URI. Everything else in the file stays as it is
/// written when <see cref="JsonSchemaWriter"/> updates <c>$schema</c> through <see cref="Edit"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class JsonSchemaDocument : IAppDocument
{
    private const string SchemaName = "$schema";
    private static readonly byte[] _schemaPathBytes = Encoding.ASCII.GetBytes("/schemas/json/");

    private readonly JsonObjectFile _file;

    private JsonSchemaDocument(JsonObjectFile file)
    {
        _file = file;
        bool found = false;
        foreach (NanoJsonProperty property in file.Root.EnumerateObject())
        {
            if (!property.IsPropertyName(SchemaName.AsSpan()))
            {
                continue;
            }

            if (found)
            {
                Problems = [new AppFileProblem(AppFileProblemKind.Repeated, "/$schema", file.Range(property.Value))];
                break;
            }
            found = true;
            if (property.Value.TryGetString(out string url))
            {
                SchemaValue = property.Value;
                Schema = url;
            }
        }
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>The root <c>$schema</c> URI, or <c>null</c> when the root object has no string <c>$schema</c>.</summary>
    public string? Schema { get; }

    /// <summary>Whether the root schema is written more than once.</summary>
    public ValueList<AppFileProblem> Problems { get; }

    internal NanoJsonValue Root => _file.Root;

    internal NanoJsonValue? SchemaValue { get; }

    /// <summary>
    /// Fast check for whether raw UTF-8 bytes mention <c>/schemas/json/</c>, used to skip unrelated JSON files without
    /// parsing them.
    /// </summary>
    public static bool MentionsSchemaPath(ReadOnlySpan<byte> utf8) => utf8.IndexOf(_schemaPathBytes) >= 0;

    /// <summary>Parses the bytes of the file, or says why it is not a JSON object.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out JsonSchemaDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new JsonSchemaDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why it is not a JSON object.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out JsonSchemaDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new JsonSchemaDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for <see cref="JsonSchemaWriter"/>.</summary>
    public AppFileEdit Edit() => new(this, Content);
}

/// <summary>Rewrites the root <c>$schema</c> URI of a <see cref="JsonSchemaDocument"/>.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class JsonSchemaWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public JsonSchemaWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Writes the schema as the first property, returning whether the file changed.</summary>
    public bool SetSchemaFirst(string schema)
    {
        SerializationCompat.ThrowIfNull(schema, nameof(schema));
        if (_edit.Document is not JsonSchemaDocument document)
            throw new InvalidOperationException("Expected a JSON schema document.");
        bool first = true;
        foreach (var property in document.Root.EnumerateObject())
        {
            if (property.IsPropertyName("$schema".AsSpan()))
            {
                if (first)
                {
                    if (document.Schema == schema)
                        return false;
                    _edit.Json.Replace(property.Value, NanoJsonEdit.Quote(schema));
                    return true;
                }
                _edit.Json.Remove(document.Root, property);
                break;
            }
            first = false;
        }
        _edit.Json.AddFirst(document.Root, "$schema", NanoJsonEdit.Quote(schema));
        return true;
    }

    /// <summary>
    /// Replaces the existing root string <c>$schema</c> value with <paramref name="schema"/>. Returns <c>false</c>
    /// when the document has no root string <c>$schema</c>.
    /// </summary>
    public bool SetSchema(string schema)
    {
        SerializationCompat.ThrowIfNull(schema, nameof(schema));
        if (_edit.Document is not JsonSchemaDocument document)
        {
            throw new InvalidOperationException("The changes are not to a JSON schema document.");
        }

        if (document.SchemaValue is not { } value)
        {
            return false;
        }

        _edit.Json.Replace(value, NanoJsonEdit.Quote(schema));
        return true;
    }
}
