using System;
using System.Collections.Generic;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes external browser assets into an <see cref="AppFileEdit"/> of a <see cref="FormsBrowserAssetsDocument"/>.
/// Everything it does not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9BrowserAssetsWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V9BrowserAssetsWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    private FormsBrowserAssetsDocument Document =>
        _edit.Document as FormsBrowserAssetsDocument
        ?? throw new InvalidOperationException("The changes are not to a browser assets file.");

    /// <summary>Writes the stylesheets and scripts lists v9 reads from <c>App/config/assets.json</c>.</summary>
    public void SetAssets(V9BrowserAssets assets)
    {
        SerializationCompat.ThrowIfNull(assets, nameof(assets));
        SetProperty(V9BrowserAssetsParser.StylesheetsName, FormatStylesheets(assets.Stylesheets));
        SetProperty(V9BrowserAssetsParser.ScriptsName, FormatScripts(assets.Scripts));
    }

    internal static string Format(V9BrowserAssets assets) =>
        $$"""{"stylesheets":{{FormatStylesheets(assets.Stylesheets)}},"scripts":{{FormatScripts(assets.Scripts)}}}""";

    private void SetProperty(string name, string json)
    {
        NanoJsonValue root = Document.Root;
        switch (AppFileJson.Find(root, name, out NanoJsonProperty written, exactCase: false))
        {
            case 0:
                _edit.Json.Add(root, name, json);
                break;
            case 1:
                _edit.Json.Replace(written.Value, json);
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }

    private static string FormatStylesheets(ValueList<V9BrowserStylesheet> stylesheets)
    {
        if (stylesheets.Count == 0)
        {
            return "[]";
        }

        var sb = new StringBuilder("[\n");
        for (int i = 0; i < stylesheets.Count; i++)
        {
            V9BrowserStylesheet item = stylesheets[i];
            var props = new List<(string Name, string Value)>(4)
            {
                (V9BrowserAssetsParser.UrlName, NanoJsonEdit.Quote(item.Url)),
            };
            if (item.Crossorigin)
            {
                props.Add((V9BrowserAssetsParser.CrossoriginName, "true"));
            }

            if (item.Integrity is not null)
            {
                props.Add((V9BrowserAssetsParser.IntegrityName, NanoJsonEdit.Quote(item.Integrity)));
            }

            if (item.Media is not null)
            {
                props.Add((V9BrowserAssetsParser.MediaName, NanoJsonEdit.Quote(item.Media)));
            }

            AppendObject(sb, props, i + 1 < stylesheets.Count);
        }

        return sb.Append(']').ToString();
    }

    private static string FormatScripts(ValueList<V9BrowserScript> scripts)
    {
        if (scripts.Count == 0)
        {
            return "[]";
        }

        var sb = new StringBuilder("[\n");
        for (int i = 0; i < scripts.Count; i++)
        {
            V9BrowserScript item = scripts[i];
            var props = new List<(string Name, string Value)>(7)
            {
                (V9BrowserAssetsParser.UrlName, NanoJsonEdit.Quote(item.Url)),
            };
            if (item.Type == V9BrowserScriptType.Module)
            {
                props.Add((V9BrowserAssetsParser.TypeName, NanoJsonEdit.Quote(V9BrowserAssetsParser.ModuleTypeValue)));
            }

            if (item.Async)
            {
                props.Add((V9BrowserAssetsParser.AsyncName, "true"));
            }

            if (item.Defer)
            {
                props.Add((V9BrowserAssetsParser.DeferName, "true"));
            }

            if (item.Nomodule)
            {
                props.Add((V9BrowserAssetsParser.NomoduleName, "true"));
            }

            if (item.Crossorigin)
            {
                props.Add((V9BrowserAssetsParser.CrossoriginName, "true"));
            }

            if (item.Integrity is not null)
            {
                props.Add((V9BrowserAssetsParser.IntegrityName, NanoJsonEdit.Quote(item.Integrity)));
            }

            AppendObject(sb, props, i + 1 < scripts.Count);
        }

        return sb.Append(']').ToString();
    }

    private static void AppendObject(StringBuilder sb, List<(string Name, string Value)> props, bool hasNext)
    {
        sb.Append("  {\n");
        for (int p = 0; p < props.Count; p++)
        {
            sb.Append("    ")
                .Append(NanoJsonEdit.Quote(props[p].Name))
                .Append(": ")
                .Append(props[p].Value)
                .Append(p + 1 < props.Count ? ",\n" : "\n");
        }

        sb.Append(hasNext ? "  },\n" : "  }\n");
    }
}
