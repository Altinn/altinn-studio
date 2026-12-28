using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The changes being made to one file of an app. A document gives it, writers put changes into it, and it gives the
/// file's new text. Several writers can share one, which is how a file moves from what one version of the app library
/// reads to what the next one reads. Everything the writers do not change stays as it is written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AppFileEdit
{
    private readonly TextContent _content;
    private readonly NanoJsonEdit? _json;
    private readonly XmlSourceEdit? _xml;
    private readonly TextSourceEdit? _text;
    private readonly bool _ignoresDocumentType;

    // The changes to a JSON file.
    internal AppFileEdit(object document, TextContent content)
    {
        Document = document;
        _content = content;
        _json = new NanoJsonEdit(content.Value);
    }

    // The changes to an XML file.
    internal AppFileEdit(object document, TextContent content, XmlSource xml)
    {
        Document = document;
        _content = content;
        _xml = new XmlSourceEdit(xml);
        _ignoresDocumentType = xml.IgnoresDocumentType;
    }

    // The changes to a plain text file.
    internal AppFileEdit(object document, TextContent content, TextSourceEdit text)
    {
        Document = document;
        _content = content;
        _text = text;
    }

    // The document the changes are made to, so that a writer can refuse a place in another document.
    internal object Document { get; }

    internal NanoJsonEdit Json => _json ?? throw new InvalidOperationException("The file is not JSON.");

    internal XmlSourceEdit Xml => _xml ?? throw new InvalidOperationException("The file is not XML.");

    internal TextSourceEdit Text => _text ?? throw new InvalidOperationException("The file is not plain text.");

    /// <summary>The file's text with the changes made. The text it had, when no writer changed anything.</summary>
    public TextContent ToContent()
    {
        if (_text is not null)
        {
            return _text.IsEmpty ? _content : _content.WithText(_text.Apply());
        }

        if (_xml is not null)
        {
            if (_xml.IsEmpty)
            {
                return _content;
            }

            string changed = _xml.Apply();
            return XmlSource.TryRead(changed, _ignoresDocumentType, out _, out XmlReadError problem)
                ? _content.WithText(changed)
                : throw new InvalidOperationException($"The changes did not leave XML: {problem.Message}");
        }

        if (Json.IsEmpty)
        {
            return _content;
        }

        string updated = Json.Apply();
        using NanoJsonReader reader = AppFileJson.CreateReader();
        return reader.TryRead(updated, out _, out NanoReadError error)
            ? _content.WithText(updated)
            : throw new InvalidOperationException($"The changes did not leave JSON: {error.Message}");
    }
}
