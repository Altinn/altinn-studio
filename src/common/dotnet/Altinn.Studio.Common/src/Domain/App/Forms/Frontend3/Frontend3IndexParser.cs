using System;
using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>The frontend 3 template has one asset per line, sometimes inside a Razor block.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class Frontend3IndexParser
{
    /// <summary>Finds the stylesheet, script and separate font and icon lines.</summary>
    public static IEnumerable<IndexAsset> Assets(FormsIndexDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        var text = document.Content.Value;
        int number = 0;
        for (int start = 0; start < text.Length; )
        {
            number++;
            int end = start;
            while (end < text.Length && text[end] is not ('\r' or '\n'))
                end++;
            int next = end;
            if (next < text.Length && text[next] == '\r')
                next++;
            if (next < text.Length && text[next] == '\n')
                next++;
            var line = text.Substring(start, end - start);
            if (
                Has("<!-- Third Party CSS -->")
                || Has("<!-- Fonts -->")
                || Has("https://altinncdn.no/toolkits/fortawesome")
                || Has("https://altinncdn.no/fonts")
            )
                yield return new IndexAsset(document, start, next, number, IndexAssetKind.ThirdParty);
            else
            {
                foreach (var asset in Tags("<link", ">", "altinn-app-frontend.css", IndexAssetKind.Stylesheet))
                    yield return asset;
                foreach (var asset in Tags("<script", "</script>", "altinn-app-frontend.js", IndexAssetKind.Script))
                    yield return asset;
            }
            start = next;

            bool Has(string value) => line.AsSpan().IndexOf(value.AsSpan()) >= 0;

            IEnumerable<IndexAsset> Tags(string tag, string close, string bundle, IndexAssetKind kind)
            {
                int offset = 0;
                while (offset < line.Length)
                {
                    int at = line.IndexOf(tag, offset, StringComparison.Ordinal);
                    if (at < 0)
                        yield break;
                    int finish = line.IndexOf(close, at, StringComparison.Ordinal);
                    offset = finish < 0 ? line.Length : finish + close.Length;
                    if (line.IndexOf(bundle, at, offset - at, StringComparison.Ordinal) >= 0)
                        yield return new IndexAsset(document, start + at, start + offset, number, kind);
                }
            }
        }
    }
}
