using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Reads the links of a frontend 4 footer.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class V8FooterParser
{
    /// <summary>Only Link items have a link target. Other footer components are independent.</summary>
    public static bool TryParseLinks(
        FormsFooterDocument document,
        out ValueList<V8FooterLink> links,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        links = [];
        if (document.Items.Type != NanoJsonType.Array)
        {
            var item = document.Root.GetProperty("footer");
            var missing = item.Type == NanoJsonType.Undefined;
            problem = new AppFileProblem(
                missing ? AppFileProblemKind.Missing : AppFileProblemKind.WrongType,
                "/footer",
                document.Range(missing ? document.Root : item)
            );
            return false;
        }
        var found = new List<V8FooterLink>();
        foreach (var item in document.Items.EnumerateArray())
        {
            if (
                item.Type == NanoJsonType.Object
                && item.GetProperty("type").TryGetString(out var type)
                && type == "Link"
                && item.GetProperty("target").TryGetString(out var target)
            )
                found.Add(new V8FooterLink(document, item.GetProperty("target"), target));
        }
        links = [.. found];
        problem = null;
        return true;
    }
}

/// <summary>A link in a footer, pointing at a URL or text resource.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8FooterLink
{
    internal V8FooterLink(FormsFooterDocument document, NanoJsonValue value, string target)
    {
        Document = document;
        Value = value;
        Target = target;
    }

    internal FormsFooterDocument Document { get; }
    internal NanoJsonValue Value { get; }

    /// <summary>The URL or text resource named by this link.</summary>
    public string Target { get; }
}
