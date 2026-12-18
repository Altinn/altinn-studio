using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Writes the CDN tags for frontend 4, which bundles the fonts and icons.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8IndexWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>Writes into one Razor page.</summary>
    public V8IndexWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Sets the template asset to its frontend 4 form. Returns whether it changed.</summary>
    public bool SetFrontend4Asset(IndexAsset asset)
    {
        SerializationCompat.ThrowIfNull(asset, nameof(asset));
        if (!ReferenceEquals(asset.Document, _edit.Document))
            throw new ArgumentException("The asset belongs to another page.", nameof(asset));
        string tag = asset.Kind switch
        {
            IndexAssetKind.Stylesheet =>
                """<link rel="stylesheet" type="text/css" href="https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.css">""",
            IndexAssetKind.Script =>
                """<script src="https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js"></script>""",
            _ => string.Empty,
        };
        if (asset.Document.Content.Value.Substring(asset.Start, asset.End - asset.Start) == tag)
            return false;
        _edit.Text.Replace(asset.Start, asset.End, tag);
        return true;
    }
}
