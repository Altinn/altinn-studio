using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the text resources of a <see cref="FormsTextResourcesDocument"/> as the app library reads them, which it
/// does the same way in every version. A text resource either parses into a valid <see cref="TextResource"/> or gives
/// an <see cref="AppFileProblem"/>, and one that does not parse does not keep the others from being parsed.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsTextResourcesParser
{
    internal const string IdName = "id";
    internal const string ValueName = "value";

    private readonly FormsTextResourcesDocument _document;
    private Dictionary<string, List<TextResourceEntry>>? _byId;

    /// <summary>A parser of the text resources of a document.</summary>
    public FormsTextResourcesParser(FormsTextResourcesDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>
    /// The text resources that have an id, in the order they are written. A language should have one, and the file
    /// can have more. A text resource that does not parse has no id to be found by.
    /// </summary>
    public ValueList<TextResourceEntry> WithId(string id)
    {
        SerializationCompat.ThrowIfNull(id, nameof(id));
        if (_byId is null)
        {
            var byId = new Dictionary<string, List<TextResourceEntry>>(StringComparer.Ordinal);
            foreach (TextResourceEntry resource in _document.Resources)
            {
                if (!TryParse(resource, out TextResource? parsed, out _))
                {
                    continue;
                }

                if (!byId.TryGetValue(parsed.Id, out List<TextResourceEntry>? found))
                {
                    found = [];
                    byId.Add(parsed.Id, found);
                }

                found.Add(resource);
            }

            _byId = byId;
        }

        return _byId.TryGetValue(id, out List<TextResourceEntry>? resources) ? [.. resources] : [];
    }

    /// <summary>Reads variable data sources independently of the resource id and translated value.</summary>
    public bool TryParseDataSources(out ValueList<string> sources, [NotNullWhen(false)] out AppFileProblem? problem)
    {
        var list = _document.Root.GetProperty(FormsTextResourcesDocument.ResourcesName);
        if (list.Type != NanoJsonType.Array)
        {
            sources = [];
            bool missing = list.Type == NanoJsonType.Undefined;
            problem = new AppFileProblem(
                missing ? AppFileProblemKind.Missing : AppFileProblemKind.WrongType,
                "/resources",
                _document.Range(missing ? _document.Root : list)
            );
            return false;
        }
        var found = new List<string>();
        foreach (var resource in _document.Resources)
        {
            if (resource.Node.Type != NanoJsonType.Object)
                continue;
            var variables = resource.Node.GetProperty("variables");
            if (variables.Type != NanoJsonType.Array)
                continue;
            foreach (var variable in variables.EnumerateArray())
                if (
                    variable.Type == NanoJsonType.Object
                    && variable.GetProperty("dataSource").TryGetString(out var source)
                )
                    found.Add(source);
        }
        sources = [.. found];
        problem = null;
        return true;
    }

    /// <summary>Parses one text resource, or says what is wrong with it and where.</summary>
    public bool TryParse(
        TextResourceEntry resource,
        [NotNullWhen(true)] out TextResource? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(resource, nameof(resource));
        if (!ReferenceEquals(resource.Document, _document))
        {
            throw new ArgumentException(
                "The text resource is not from the document this parser reads.",
                nameof(resource)
            );
        }

        value = null;
        string path = "/" + FormsTextResourcesDocument.ResourcesName + "/" + resource.Index;
        if (resource.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, resource.Range);
            return false;
        }

        if (
            !AppFileJson.TryReadString(
                resource.Node,
                IdName,
                out string? id,
                out AppFileProblemKind wrong,
                out NanoJsonValue at
            )
        )
        {
            problem = new AppFileProblem(wrong, path + "/" + IdName, _document.Range(at));
            return false;
        }

        if (id is null)
        {
            problem = new AppFileProblem(AppFileProblemKind.Missing, path + "/" + IdName, resource.Range);
            return false;
        }

        if (!AppFileJson.TryReadString(resource.Node, ValueName, out string? text, out wrong, out at))
        {
            problem = new AppFileProblem(wrong, path + "/" + ValueName, _document.Range(at));
            return false;
        }

        value = new TextResource(id, text);
        problem = null;
        return true;
    }
}

/// <summary>A text of an app in one language, as the app library reads it. Only the parser creates one.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record TextResource
{
    internal TextResource(string id, string? value)
    {
        Id = id;
        Value = value;
    }

    /// <summary>The id the text is looked up by.</summary>
    public string Id { get; }

    /// <summary>The text, or <c>null</c> when the resource has none.</summary>
    public string? Value { get; }
}
