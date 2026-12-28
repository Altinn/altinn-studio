using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

internal static class XmlAppFile
{
    internal static bool TryRead<T>(
        ReadOnlySpan<byte> utf8,
        bool ignoreDocumentType,
        Func<TextContent, XmlSource, T> create,
        [NotNullWhen(true)] out T? document,
        [NotNullWhen(false)] out AppFileError? error
    )
        where T : class
    {
        if (!TextContent.TryDecode(utf8, out var content))
        {
            document = null;
            error = new AppFileError.NotUtf8();
            return false;
        }
        if (XmlSource.TryRead(content.Value, ignoreDocumentType, out var xml, out var problem))
        {
            document = create(content, xml);
            error = null;
            return true;
        }
        document = null;
        error = new AppFileError.NotXml(new TextPosition(problem.Line, problem.Column), problem.Message);
        return false;
    }
}
